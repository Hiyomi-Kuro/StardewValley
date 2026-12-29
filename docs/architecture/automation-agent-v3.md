# Stardew Valley 主机端自主 Agent v3 架构

## 1. 边界

- 控制层仍是 `Tools/mumu_control.py`（协议 `mumu-automation/2`）与 `Mod/MuMu.Automation` 2.1.0；v2 的 29 个 supported 动作、9 个 UNSUPPORTED、session 作用域、64 项持久化 id 环、16 条结果缓存与原子 IPC 全部复用，未新增第二个游戏内通信通道。
- Agent 是独立主机端 Python 包 `Tools/stardew_agent/`，运行在游戏主线程之外；游戏内改动仍只在既有 `OnTick` 回调执行。
- Agent 输入只有 capabilities 与 schema-2 真实状态/按需查询结果；没有截图、OCR、坐标点击、模拟触摸、通用反射/eval。`ActionPolicy` 在调用控制层前拒绝 UNSUPPORTED 与作弊/破坏性动作（`set_time/set_money/add_money/set_stamina/warp/load_save/exit_to_title/save_game/sleep/new_game/...`）。
- 规划决策不写进 Mod：未来可替换 `TaskPlanner`/决策模型，同时保持状态/动作契约不变。

## 2. 闭环数据流

```text
Game1 / Farmer / GameLocation (on Tick)
        │  MuMu.Automation schema2 state / capability / result
        ▼
GameObserver ──► GameSnapshot + Capabilities
        │
        ▼
WorldModel ◄── 按需 get_objects(terrain=true) / get_tile
        │  objects, terrainFeatures, crops, dry soil, candidates, failed targets
        ▼
TaskPlanner.plan_next(snapshot, world, progress, spec) ──► PlanDecision(act/defer/finish/blocked)
        │  action + typed args + goal + reason + expected evidence + target key
        ▼
ActionExecutor.execute() ── command_id + policy/capability gate + same-id transport retries
        │  action result (inline fresh state)
        ▼
GameObserver.reobserve / evidence get_tile/get_objects
        │
        ▼
StateVerifier.verify() ── real state/API checks, stateBefore/After diff
        │ success ──► update GoalProgress / re-query world / next plan
        │ failure ──► RecoveryManager.classify() ──► replan / clear_menu / defer / abort / explicit restart
        ▼
AgentReport (JSON + raw state/results + JSONL log + checkpoint data)
```

## 3. 状态模型

- `GameSnapshot` 严格拒绝非 `mumu-automation/2` / schema2 输入，对嵌套字段宽松读取，记录 `bound/coreReady/missing/featureMissing`、健康计数、`game`、`world`、`player`、背包/工具、角色/任务/菜单摘要。
- `is_world_ready` 要求 mode=3、hasLoadedGame、locationPresent、player.present；`is_playable` 额外要求无 menu/event/dialogue/saving/newDay；`blocking_reason()` 区分 `not_in_world:*`、`menu_active:*`、`event_active`、`player_using_tool/eating` 等。
- `WorldModel` 只保存当前 session/location 的查询结果。location/session 变化清空缓存；`Objects.Pairs` 分类 Litter 目标，`terrainFeatures` 分类 `HoeDirt` 的 crop/watered 状态、Tree/Grass；`tile_cache` 只缓存已验证 `get_tile`。
- 关键实战约束也被建模：
  1. Litter 仅当玩家**站在该格**时 `checkAction` 才会清除；`walk_to` 不接受占用目标格。因此 `clear_litter` 默认 0，站在目标格上时可清；否则显式 defer。
  2. 普通 `passable=true` 不等于可耕；门口/门廊地面 Hoe 可能 `ok=true` 并扣体力但不生成 HoeDirt。可指定 `--work-x/--work-y`（本存档已验证 `(70,21)`）作为任务目标；Agent 仍校验 `get_tile`、站位与实际 HoeDirt。

## 4. 规划机制

`farm_daily` 是目标计数驱动的规划器，而非录制动作序列：

1. 若在 FarmHouse：先 `walk_to` 室内门内阈值格 `(3,11)`，再 `walk_to` 门外 `(3,12)`。游戏跨门 warp 会让 `walk_to` 报 `ACTION_FAILED`，Agent 会在有界窗口（≤6s，墙钟上限内）重新观察；真实状态 `location=Farm, tile=(64,15)` 即覆盖旧错误结果。
2. 到达 Farm 后按需 `get_objects(center=玩家, radius=scan_radius, limit=100, terrain=true)`；仅当查询失效/玩家远离/目标变更后刷新，不逐 Tick 读。
3. 优先级：成熟作物 → 干土浇水（包括刚耕的地）→ 清除目标 → 新耕地。
4. 耕地：可选指定田块或扫描候选；先 `get_tile` 确认干净可耕，再从 `world.stand_tiles` 选正交相邻站位；已在站位直接 Hoe，否则 `walk_to` 站位，再 Hoe。工具出水/体力不足则 defer 而不是调用 setter 作弊。
5. 浇水：对 `HoeDirt.watered=false` 的干土站到正交相邻格使用 WateringCan；检查水壶是否存在/non-empty/体力≥2。
6. 进度 `GoalProgress` 只在对应动作通过真实验证后增加；defer 的目标保留原因，最终 `fullComplete=false` 时任务为 `PARTIAL`，不会谎报 `COMPLETED`。

## 5. 执行、验证与恢复

- **动作策略/能力门禁**：`ActionExecutor` 要求动作同时在 Agent 白名单和实时 capabilities 的 supported 中；否则返回 `POLICY_DENIED/UNSUPPORTED_CAPABILITY/UNKNOWN_CAPABILITY`，`control.action` 完全不被调用。
- **幂等/重复防护**：每个逻辑动作只生成一个 `agent-<runToken>-<seq>-<slug>` id；普通 `ControlTimeout`/连接错误最多按 `--command-retries` 重发同一 id，让 Mod 的 64-id 环/结果缓存去重。Tick stall/进程失联不重试，保持命令 uncertain 并终止（或显式 process recovery 后 INTERRUPTED）。测试断言重试序列 id 集合大小为 1。
- **真实状态验证**：`StateVerifier` 不把 `ok=true` 当成功。移动比对 location/tile；Hoe 后 `get_tile` 必须有 HoeDirt 且未浇水；WateringCan 后同一 `get_tile` 必须 `watered=true`（并尽可能检查 waterLeft 下降）；interact 必须目标物件消失且库存总量/物品增加；harvest/plant/consume 比较 crop/stack；get_tile 候选需 `inBounds+passable+!water+object==null+terrainFeature==null`。任何一步都保存 `stateBefore/stateAfter/stateDiff/verification checks`。
- **失败恢复**：`RecoveryManager` 分析错误码+真实状态+验证失败：
  - 意外菜单/对话 → `close_menu` → 重读状态继续；
  - `NO_PATH`/目标消失/`PRECONDITION_FAILED`/结果 OK 但验证失败 → 把对应 `stand:x,y`/`soil:x,y`/`litter:key` 加入失败集，增加 `replans`，重读世界后重新选站位/目标；超过 `max_replans` 停止；
  - 体力/工具/水不足/无目标 → defer 并继续其余目标；
  - Tick stall/进程失联 → 不重放，报告 `TICK_STALL`/`PROCESS_LOST`；`--allow-process-recovery` 才显式 `am force-stop`+relaunch（不读写 Saves），状态 `INTERRUPTED` 并保留进度供 `--resume`；
  - 全局 `timeout`/`max_steps`/外部 stop/KeyboardInterrupt 均可终止并落盘。
- **恢复/续跑**：`--resume report.json` 仅在同 `sessionId` 恢复进度；新进程/新 session 会重置内存态进度并在报告中记录 `accepted:false` 原因，避免沿用已经失效的游戏内状态。

## 6. 主机 Tick 保护

`Tools/mumu_control.py` 新增：

- `TickMonitor`：同 session 内把严格递增的 tick 视为心跳，`stalled_seconds` 用单调钟；session 变化（进程重启）重置。
- `wait_result`/`wait_for_state`/`load_save` 等待循环同时观测心跳；超过 `--stall-timeout`（默认8s）时用只读 `pidof` 判断：
  - 进程仍活 → `TickStallError(command_id, last_tick, stalled_seconds, process_alive)`（`ControlTimeout` 子类，CLI exit4）；
  - 进程不在 → `ProcessLostError`（CLI exit5）。
- `wait_result` 不逐次读 state：默认每 `heartbeat_interval=0.5s` 抽样心跳，避免额外 IPC；`get_state`/证据查询只在需要时执行。`wait_for_state` 本身就在读 state，不重复额外请求。
- `restart_game()` 仅显式调用：`am force-stop` → 只读等进程退出 → 再 `launch`；不发触摸、不操作 Saves，且不自动重放旧命令。
- 所有发现的问题首例均由新保护及时报出（8s 级），不再等 90s 或无限等。

