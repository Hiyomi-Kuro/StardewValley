# Stardew Valley 自动化 v3 审计与交付报告（2026-12-26）

## 1. 范围、结论与状态口径

- 目标环境：Stardew Valley Android **1.6.15.0 / versionCode 239 / StardewValley 1.6.15.24354**，MuMu VM index 0（V2309A / Android 12 / x86_64 Houdini），adb `127.0.0.1:16384`。
- 本阶段没有重写 v2：保留开工时所有未提交修改与 v2 证据。v2 控制层继续使用 **protocol `mumu-automation/2`、29 supported / 9 UNSUPPORTED、session 作用域、64 项 executed id 环、16 条结果缓存、OnTick 调度与原子文件 IPC**。
- **已交付**：
  1. 独立的纯主机端 Python Agent 包 `Tools/stardew_agent/` + 启动器 `Tools/mumu_agent.py`，实现 观察→理解→规划→执行→验证→修正→下一步 的完整闭环；无截图/OCR/触摸/坐标点击，不向 Mod 添加通用执行面。
  2. `MuMu.Automation` **2.1.0**：`load_save` 先按游戏正常读档路径清除已识别的 `TitleMenu` 再调用 `SaveGame.Load`；其余动作/协议保持兼容（165/165 合成测试、131/131 真实程序集反射契约）。
  3. 主机 `Tools/mumu_control.py`：Tick 停滞检测、进程失联识别、Action/State/Load 等待的快速失败、`restart_game()` 显式安全恢复；不自动重放在途副作用。
  4. **MuMu 真机自主任务完成**：Agent 在同一真实 session 中读到干土/工具/体力，先校验目标田块，首选站位 `(70,20)` 被游戏 `NO_PATH` 拒绝后自主改选 `(69,21)`，真实寻路 13 步到达，Hoe 生成 `HoeDirt`，再换 WateringCan 使目标 `watered=true`；每一步都有真实状态验证、原 JSON 结果和逐步报告。
  5. 离线测试、架构/运行文档、真机验收报告、备份与 SHA-256、原始日志。
- **未解决 / 不得宣称 PASS**：
  - `SaveGame.Load` 在 MuMu 上仍会**间歇性 Tick 停滞**（详见 §2）。清除 TitleMenu 与更长标题等待都**没有消除**问题；不能把 `load_save` 当作可靠读档/存档路径。主机现在能在约 8 秒识别并停止等待，而不是掩盖失败。
  - `plant`、`harvest`、`consume`、`answer_dialogue`、`advance_dialogue` **在本阶段没有真机验收**；只有 v2/新增主机合成测试。专用测试存档没有种子、食物、可收作物或带选项的真实问题对话；任务禁止新建游戏/覆盖存档，不能伪造真机 PASS。
  - 真机成功任务的初始位置是 `Farm (63,15)`（同一专用存档在内存中完成读档/出屋/前序尝试后），不是全新进档瞬间；该任务的 `initial-state.json`、`final-state.json`、每一步前后状态均完整保留。House 内出屋的 `walk_to` 也在另外的实时运行中真实验证（见 §5.2），但那一轮后续因未找到可耕门口地块而失败，未计作完整成功。

## 2. SaveGame.Load 根因调查（结论：环境级根因仍 HOLD，生命周期触发因素已证实，主机保护已落地）

### 2.1 代码审计（对真实 1.6.15.24354 `StardewValley.dll`，MVID `573bf1e5-3245-46d6-925a-1c3713afb677`）

审计使用 ILSpy 9.1.0.7988 只读反编译（临时工具/产物已移入 `.tmp/clean/automation-v3/`），关键事实：

1. `SaveGame.Load(filename,false,false)` → `MainActivity.PromptForPermissionsIfNecessary(LoadAfterPermissionCheck)`；本机已有权限时回调**同步**执行。`LoadAfterPermissionCheck` 设 `Game1.gameMode=6`、`Game1.currentLoader=getLoadEnumerator(...)`。
2. 正常 UI 路径 `LoadGameMenu.SaveFileSlot.Activate()` 为：
   ```csharp
   SaveGame.Load(Farmer.slotName);
   Game1.exitActiveMenu();
   ```
   即正常读档会立即清掉 `TitleMenu`。v2 的 mod 只调用 `SaveGame.Load`，让 `TitleMenu` 在整个加载过程中仍作为 `activeClickableMenu` 被 `Game1.Update` 更新，直到世界加载后才 `close_menu`。
3. `getLoadEnumerator` 不是单线程一次性读取：它通过 `Game1.hooks.StartTask(task, id)`（默认 `task.Start()`）在多个阶段把工作丢给 TaskScheduler/ThreadPool，并 `yield` 返回；已确认阶段包括 `Load_ReadSave`、`Load_LoadForNewGame`、`Load_Farmer`、`Load_Locations`。`LoadForNewGame` 会清空/重建农场与地点；`updateTitleScreenDuringLoadingMode` 每 Tick 仅调用 `currentLoader.MoveNext()`。
4. `Game1.Update` 在 `gameMode==6` 时仍会走 `UpdateTitleScreen`，并若 `activeClickableMenu != null` 继续 `updateActiveMenu`。v2 的直接调用把 stale `TitleMenu` 留在了异步重建世界的同一个主线程循环里，生命周期与正常入口不一致。

### 2.2 真机 A/B 证据

专用测试存档：`AutoTestFarm_20261226`；v3 基线备份 `.tmp/automation-v3-evidence/mumu/pre/`（Saves 10 文件、Mods 30 文件，逐文件 `device-pre-sha256.txt` + 本地 `local-pre-sha256.txt`）。所有试验只读档到内存，**没有 save_game/sleep/new_game/手改存档**。

| 试验 | Mod/行为 | 结果（原始证据目录） |
| --- | --- | --- |
| v2.0.0 直接 `SaveGame.Load`，TitleMenu 仍活跃 | 标题 tick=360 发送；进入 mode=6 loading；tick 到 **1020** 后停止（约10.7s 后冻结），PID 仍活、进程状态 S、state 停写；随后 `am force-stop` | **STALL** `.tmp/automation-v3-evidence/mumu/investigation/attempt-01-direct/` |
| 2.1.0 读档前清 TitleMenu，标题等待 300 tick | mode=6 期间 activeMenu=null；连续 Tick 到 mode=3、hasLoadedGame=true、FarmHouse；首次 world-ready 约 **16.3s**（最终记录因探测统计 bug 显示29s/64s，monitor 原始首条 mode3 为16.282/16.484s） | **LOAD OK** `attempt-02-preclose/`、`attempt-03-preclose-clean/` |
| 2.1.0 相同修复，但改标题等待 120/300/1200 tick、CLI/探测路径、重启 VM、多次重试 | 仍频繁在 mode=6 任意阶段 Tick 停住；冻结 tick 样本 **285、495、600、855、1575、1605、1635、1680、2040** 等；其中成功加载样本有 `attempt-04`、`attempt-14`（mode3 约21.7s/26.2s）。详见 `investigation/attempt-*`、`agent-run-01..04` | **间歇 STALL，非确定性** |
| 等待停滞时读取原生线程状态（`su -c debuggerd -b` + `/proc/<pid>/task/*/stat` 采样） | Java UI 线程正常 looper；托管主循环线程处于睡眠（3s 采样 utime/stime 0 增量），两个 `.NET TP Worker` 空闲（一个累计20 jiffies 后不再运行），无应用异常/崩溃日志；`debuggerd` 对 JIT 地址只能显示 `<unknown>`，无法取得托管栈行号。v3 运行中一次 live-world Tick 停滞后同样是托管线程空闲、TP Worker 空闲 | 支持“等待/续体/线程池同步问题”，不足以证明具体锁 |

**结论边界**：

- 已证实 v2 绕过正常 `TitleMenu` 生命周期是触发/放大因素；2.1.0 恢复清理是必要且正确修复，也消除了“加载后残留 TitleMenu 要补 close_menu”的现象。
- 但预清 TitleMenu 后 17 次加载（含不同标题等待与重启）仍只有 4 次成功、13 次停滞，故 **不能声称根因已彻底解决**。主导假设是 MuMu/Houdini 翻译环境下 MonoVM 在 `SaveGame.getLoadEnumerator` 的异步 Task/ThreadPool 等待或续体调度发生间歇死等；清理 TitleMenu 只消除了其中一个生命周期冲突，标题预热不是充分条件。
- 进一步定位需要在游戏内对 `getLoadEnumerator` 各 `yield`/Task 完成点做只读阶段心跳（超出本阶段不改 Mod 异步状态机范围），或更换模拟器/运行时对照。当前对有价值存档明确 **HOLD / 不建议使用 `load_save`**。
- 主机保护已实测生效：每次停滞在约 8.0–8.2s 抛 `TickStallError`，CLI exit4，未再出现无限等待。`agent-run-04` 的调试证据还包含一次 stall 后 `debuggerd` 原始文本。

### 2.3 主机侧新增保护（`Tools/mumu_control.py`）

- `TickMonitor`：同 session 内严格递增 tick 才算 progress；session 变化重置；单调钟计时。
- `wait_result` 在轮询结果的同时按 `heartbeat_interval`（默认0.5s）抽样 `state.json`；超过 `stall_timeout`（默认8s）调用只读 `pidof`：
  - 进程仍活 → `TickStallError`（携带 `command_id/session_id/last_tick/stalled_seconds/process_alive`，继承 `ControlTimeout`，CLI exit4）；
  - 进程不在 → `ProcessLostError`（CLI exit5）。
- `wait_for_state`、`load_save` 的标题/世界等待同样受 Tick 守护；`load_save` 不再把 `TickStallError` 当普通超时吞掉；瞬时的 CLI stdout 捕获问题也修正为直接传播。
- `restart_game()` 只在显式调用时：`am force-stop` → 只读等进程消失 → `launch`，不动 Saves，不重放命令。参数/EXIT 码/API 文档已更新。
- `load_save` 仍保留对旧 mod 的“加载后若残留 TitleMenu 则 close_menu”后向兼容路径；2.1.0 正常路径下 `dismiss=null`。

## 3. Agent 核心实现

模块与详细机制见 [`docs/architecture/automation-agent-v3.md`](../architecture/automation-agent-v3.md) 与 [`Tools/stardew_agent/README.md`](../../Tools/stardew_agent/README.md)。摘要：

- `GameObserver` + `models.py`：读取/校验 capabilities、schema2 state；完整解析玩家位置/背包/工具/体力/金钱/技能、世界日期时间/天气/地图、NPC/任务/事件/菜单/对话详情。`not_in_world/menu/event/saving/busy` 原因可区分。
- `WorldModel`：附近 Objects/Terrain/+HoeDirt/Tree/Grass、成熟作物、干土、候选空地与站位；按 session/location 清理；保留失败目标黑名单。
- `TaskPlanner`：状态驱动逐动作规划（非录像脚本）；FarmHouse 真实走门→农场；按需刷新 `get_objects`；优先收获、浇水、清障、耕地；指定田块先 `get_tile`；体力/水壶/工具不足 defer；达到重规划上限中止。
- `ActionExecutor`/`ActionPolicy`：仅白名单且 supported 动作；强制拒绝 9 个 UNSUPPORTED 及 `set_stamina/set_money/set_time/add_money/warp/load_save/exit_to_title` 等；同一逻辑动作重试复用同一 command id，Tick stall/进程失联不重试。
- `StateVerifier`：真实状态/地块/物件/库存验证，包含 `ok=true` 但无实际变化时判失败；保存 `stateBefore/stateAfter/stateDiff`。
- `RecoveryManager`：菜单→`close_menu`；NO_PATH/目标消失/验证失败→黑名单+重规划；不足→defer；不确定传输/进程异常→停止不重放；可选显式进程恢复。
- `AgentController`/`AgentReport`：中断/超时/最大步数/取消、`--resume`（同 session 恢复，新 session 重置并记录原因）、完整 JSON/JSONL 报告、原始初始/最终状态与每个动作原始 result。

## 4. 构建与离线测试（本机真实执行）

| 项 | 结果 | 证据/备注 |
| --- | --- | --- |
| `dotnet build Mod/MuMu.Automation -c Release -p:AndroidRefsDir=.tmp/phase2.2-b2/refs -o .tmp/automation-v3-build` | **0 warning / 0 error**；DLL **127,488 B**，SHA-256 `66a1b1a56f2f17ae2295e22aa96c06e8a531904c25d85783bc8739c6628513d6`；manifest 784 B `796c488448b466dbd3b27f6f06c1d18cc9dc8441a1ce121f04b100f03ada8c27` | 设备部署后 sha256 与本地一致；旧 2.0.0 DLL 保留在 v3 pre 备份 |
| `Tools/tests/AutomationTests`（合成 StardewValley + 真实 mod IPC） | **165/165 PASS** | 新增 load_save 预清除 TitleMenu、拒绝意外菜单、加载后无残留 TitleMenu 的断言；状态/动作/幂等/restart 环保持通过 |
| `Tools/tests/AutomationContractTests`（真实1.6.15.24354反射元数据） | **131/131 PASS** | 绑定/动态成员/签名单字未变 |
| `Tools/tests/test_mumu_control.py`（fake adb + 模拟等待） | **28/28 PASS** | 新增 load request/world-wait TickStall 传播且不重试、TickMonitor 严格递增/会话重置、restart_game force-stop→wait→launch、Tick 前进时不会误报停滞 |
| `Tools/tests/test_stardew_agent.py`（34 项 unittest） | **34/34 PASS**，约 1.2s | 解析/能力/策略、多步自主任务、菜单恢复、NO_PATH/无效果 Hoe 重规划、体力 defer→PARTIAL、max_replans、目标失败、目标消失/同格拾取、Tick stall/进程失联/显式恢复、timeout/stop、resume 同/异 session、harvest 机会优先级、报告无截图/OCR/触摸、IPC 超时同 id 重试与重复命令 |
| `test_ci_offline.py` / `privacy-scan.py` | 见 §8 最终回归 | 新增 Agent 测试已加入 `.github/workflows/ci.yml` 与 `Tools/tests/run-all.ps1` |

## 5. MuMu 真机验收

### 5.1 部署与基线

- VM：`mumu-cli info -v all` → index 0、V2309A、Android 12、adb `127.0.0.1:16384`。真机试验期间曾重启一次 VM 排除残留状态，Saves/Mods 持久文件未被重启改变。
- 基线备份：`.tmp/automation-v3-evidence/mumu/pre/`；`device-pre-sha256.txt` 记录 Saves 10 文件 + Mods 三个身份文件；Mods 完整 30 文件也拉回。原始/其它测试副本均保留。
- 部署 2.1.0：只推送 `manifest.json` 与 `MuMu.Automation.dll` 到既有 `Mods/MuMu.Automation/`，旧 DLL/manifest 已保存在 pre 备份；`ModFramework.Runtime.dll ac1800a3…` 未动。设备 sha256 与 `.tmp/automation-v3-build` 一致。Loader 报告：`mods-initialized=1, events=subscribed=1, initialized=MuMu.Automation, snapshot=sha256:66a1b1a5…`。
- 数据安全：最终 `post-remediation-save-hashes.txt` 与 pre 的 **10/10 Saves 文件全部一致**（`save-integrity-compare.txt all_match True`）。`AutoTestFarm_20261226` 四文件在整个过程中哈希不变（`4f5687d1…/1ad4da41…/a6bd4428…/111353d3…`）；`B3Farm_457885503` 四文件不变。
- **测试副作用与恢复（必须保留的记录）**：在人工探索/等待期间未暂停游戏，游戏时间快速推进并跨日自动保存，设备上的 `AutoTestFarm_457885503` 在 15:28 被改写（我们未调用 save/sleep；是未暂停运行导致的自动跨日写盘）。发现后立即 force-stop；把误保存的 4 文件完整拉回并移入隔离区：
  - 主机 `.tmp/clean/automation-v3/accidental-autosave/AutoTestFarm_457885503-device-after-autosave/`；
  - 设备 `files/.v3-quarantine/AutoTestFarm_457885503-after-accidental-autosave-20261226/`；
  - 再从 v3 pre 备份逐字节恢复原 2 文件并恢复 `u0_a156:ext_data_rw` / 660 权限；恢复后哈希精确回到 `e9ac043c…e2fda`、`839d2ec7…`。最终 10/10 Saves 与 pre 完全一致，游戏进程已停止。后续真机运行在数秒内完成并立即停止，未再次触发。

### 5.2 自主农场任务真实执行（`agent-live-05`）

命令：

```powershell
python Tools/mumu_agent.py --adb "$adb" --serial 127.0.0.1:16384 `
  --poll-interval 0.2 --heartbeat-interval 0.5 --stall-timeout 8 run `
  --task farm_daily --clear-litter 0 --till 1 --water 1 --work-x 70 --work-y 21 `
  --scan-radius 8 --max-steps 80 --timeout 120 --max-replans 8 `
  --report-dir .tmp\automation-v3-evidence\mumu\agent-live-05
```

结果：**COMPLETED**，`durationSeconds=7.86`，报告 `all required farm goals verified by real state`；`cleared_litter 0/0、tilled_soil 1/1、watered_soil 1/1`。控制元数据 `usesScreenshots=false, usesOcr=false, usesTouchOrCoordinateClicks=false`；mod 2.1.0；`ipc.actionCalls=12`（5 个唯一命令 id + 证据查询/世界刷新）、`stateReads=2`、`capabilityReads=1`。原始文件在 `.tmp/automation-v3-evidence/mumu/agent-live-05/`（`report.json`, `initial-state.json`, `final-state.json`, `raw-results.jsonl`, `raw-probes.jsonl`, `execution-log.jsonl`, `post-save-sha256.txt`）+ `post-state-shell.json`。

初始（07:50）→ 最终（08:00）：

| 字段 | 执行前 | 执行后 |
| --- | --- | --- |
| session | `20261226T075219376Z` | 同左（无重启） |
| tick / snapshotVersion | 7125 / 519 | 7590 / 562 |
| location / tile | Farm `(63,15)` | Farm `(69,21)` |
| stamina | 262 | 258 |
| active slot/item | slot1 Hoe | slot2 Watering Can；waterLeft 40→39 |
| clock | 07:50 | 08:00 |
| 目标格 `(70,21)` | `terrainFeature=null` | `HoeDirt(watered=true,state… crop=null)`（`get_tile` 证据） |
| 菜单/对话 | null | null；无错误/崩溃 |

逐步闭环：

| 步 | 目标 | 动作/参数 | 结果 | 真实验证与状态变化 | 决策/恢复 |
| ---: | --- | --- | --- | --- | --- |
| 1 | till_soil | `get_tile(70,21)` | OK | `inBounds=true, passable=true, water=false, object=null, terrainFeature=null` | 先验证用户指定田块是干净可耕候选；没有盲信坐标 |
| 2 | till_soil | `walk_to(70,20)` | **NO_PATH** | tick旧位置仍 `(63,15)`；`verify` 判失败；报告记录失败码/原结果 | Recovery 分析 NO_PATH →黑名单 `stand:70,20`、`replans=1`、重读状态重新规划 |
| 3 | till_soil | `walk_to(69,21)` | OK | 真实 `PathFindController` 走13步/154 Tick 到达 `(69,21)`，inline state 验证 | 重新选择另一正交站位；不是固定脚本 |
| 4 | till_soil | `use_tool(tool=Hoe,x=70,y=21)` | OK，stamina 262→260 | `get_tile(70,21)` 返回 `HoeDirt, watered=false`，验证通过，进度 `tilled_soil=1` | 仍用结果内联状态；额外证据查询只针对目标格 |
| 5 | water_soil | `use_tool(tool=WateringCan,x=70,y=21)` | OK，stamina 260→258，waterLeft 40→39 | `get_tile(70,21)` 返回 `HoeDirt, watered=true`；active slot/item 1/Hoe→2/Watering Can；进度 `watered_soil=1` | 下一周期根据新状态选择浇水而非重耕；所有 required goals 达成为 COMPLETED |

### 5.3 真实运行暴露并修正的 Agent 问题

- 早期 `agent-live-01`：`walk_to` 过门报 `ACTION_FAILED` 后真实 warp 稍晚才出现，最初实现立即判失败；修正为对 `transitionTo` 期望做≤6s 有界再观察。`agent-live-04` 真实完成 FarmHouse→门外 Farm `(64,15)` 的完整出门步骤并被报告采信（旧失败码被真实状态覆盖）。
- 早期 `agent-live-02`：把 5 个附近 Litter 当作可寻路终点全得 `NO_PATH`；真实游戏 `PathFindController` 不接受占用格为目标。修正：Litter 只在角色已站该格时 `interact`，否则 defer；默认 `clear_litter=0`。
- 早期 `agent-live-03`：相邻 Litter `interact` 全 `handled=false`；`agent-live-04` 在门口非耕地 Hoe 虽 `ok=true` 扣体力但不生成 HoeDirt，Agent 正确验证失败并重规划（没有把 `ok=true` 当成功）。由此增加指定 preferred work tile 并从 `get_tile` 与 `get_tile`后证据闭环；最终 `agent-live-05` 成功。
- `agent-live-03` 在第10步行进中遇到非加载引起的 live-world Tick 停滞，主机 8s 内报 `HOST_TICK_STALL` 并停止、未重放该 `walk_to`。进一步说明当前 MuMu 环境整体 Tick 稳定性也需保留。

### 5.4 未真机验证动作清单（不冒充 PASS）

| 动作 | v3 真机状态 | 说明 |
| --- | --- | --- |
| `plant` / `harvest` / `consume` / `answer_dialogue` | **NOT_RUN** | 专用存档无种子/成熟作物/食物/带选项对话；无新建游戏或改存档授权；仅合成测试通过（AutomationTests + Agent verifier 单测） |
| `advance_dialogue` | **NOT_RUN（v3）** | v2 合成通过、真实 `talk`+`close_menu` 通过，但真实推进未在 v3 重新执行；需要已加载世界与对话 fixture，不能由无选项首句推断 |
| `load_save` | **部分/不稳定，HOLD** | 2.1.0 请求受理、清 TitleMenu、成功样本可达 mode3；但仍间歇 Tick 停滞，不标记可靠 PASS；Tick 守卫验证 PASS |
| `load_save` 跨重启 id 防重放、`get_farm` 动物 | **NOT_RUN**（仅合成/v2说明） | 与 v2 相同；本次未覆盖 |
| v2 已真机通过并继续复用 | 保持 PASS 口径 | state/capabilities、pause/resume/set_time/add_money/swap/select/warp/close_menu、talk、get_locations/npcs/farm/tile/objects、walk_to/use_tool(Hoe,WateringCan)、interact（站在 Twig 同格时）；v3 额外真机覆盖 Agent 的 walk_to/use_tool/get_tile/get_objects |

## 6. 自主任务边界与已知缺陷

1. **SaveGame.Load 异步等待死等未根治**（最高优先）：不要用于唯一/有价值存档；主机已能快速检测；下一步应按阶段在只读诊断 Mod 中记录 loader 阶段/Task 状态并对照非 Houdini 环境，或等待更稳定 MuMu/游戏运行时。
2. **Hoe 可耕性未由 `get_tile` 暴露**：`passable=true/无 object/无 terrain` 在门廊仍可能不可耕；当前 MVP 支持 `--work-x/--work-y` 指定已验证田块，扫描候选只作为启发式并必须有真实 HoeDirt 证据。建议 Mod 只读 `get_tile` 增加游戏实际可耕/地块属性字段，或由 Agent 读取地图图块属性做完整农场规划。
3. **Litter 交互范围限制**：`checkAction` 只处理玩家所站格的 Litter；`walk_to` 不能走到占用 Litter 格；默认不把清障算作必须目标。下一步可评估专门的合法“站上/拾取”动作或工具清理（须先合成+专用存档真机验收）。
4. **未验证的 5 个动作**：需要获授权的独立 fixture 测试存档或测试专用 Mod/存档准备流程，不能通过 Agent 正常游戏动作凭空获得种子/食物/作物/问题对话；在此之前保持合成测试/未验证标签。
5. **时间流逝与自动存档副作用**：Stardew 游戏一日仅约 84 秒真实时间且加载副本内部 slot 身份可能指向另一个测试文件夹；长测试必须尽快停止或使用真正独立内部 slot 的专用测试存档。Agent 不调用 sleep/save；本次误自动保存已隔离并恢复。
6. **报告细节**：`recoveries` 同时保留 RecoveryManager 原始记录和控制器增强记录（同一次 NO_PATH 会出现两条关联视图）；不影响执行，可在 v3.1 合并去重。
7. **Agent 目前验证的任务范围**：`farm_daily` 目标计数（收获机会/浇水/清障同格/耕地）；NPC 长对话、种植/收获循环、进食补给、跨场景通用门图尚未纳入自主任务。Agent 的 policy 也未开放 `warp`，因此不会用传送绕过寻路。

## 7. 交付文件

- Agent 源码：`Tools/stardew_agent/{models,observer,world_model,planner,executor,verifier,recovery,controller,cli,__main__}.py`、`Tools/mumu_agent.py`、`Tools/stardew_agent/README.md`。
- 控制层更新：`Tools/mumu_control.py`（Tick/进程保护）、`Mod/MuMu.Automation/*` 2.1.0、`Tools/tests/test_mumu_control.py`、`Tools/tests/test_stardew_agent.py`、`Tools/tests/AutomationTests` 更新。
- 文档：本报告、`docs/architecture/automation-agent-v3.md`、`docs/architecture/automation-control-layer.md`（v2 历史 + v3 注记）、`Mod/MuMu.Automation/README.md`、`README.md`、`Tools/README.md`。
- 最终构建：`.tmp/automation-v3-build/`（保留）；设备部署 `Mods/MuMu.Automation/` 2.1.0。
- 真机/离线证据：`.tmp/automation-v3-evidence/mumu/`（pre/、investigation/、agent-run-01..04、agent-live-01..05、保存哈希/完整性对比）；`.tmp/automation-v3-evidence/*tests.log`。

## 8. 最终回归与清理

最终回归全部真实执行（日志保存在 `.tmp/automation-v3-evidence/final-*.log`）：

| 套件 | 最终结果 |
| --- | --- |
| `test_mumu_control.py` | **28/28 PASS** |
| `test_stardew_agent.py` | **34/34 PASS** |
| `AutomationTests`（Release，合成 StardewValley） | **165/165 PASS** |
| `AutomationContractTests -- .tmp/phase2.2-b2/refs` | **131/131 PASS** |
| `test_ci_offline.py` | **13/13 PASS** |
| `privacy-scan.py` | **RESULT: OK**（扫描253个已跟踪文本文件；0 CRITICAL/HIGH/MEDIUM，INFO仅既有机器路径提示） |
| `git diff --check` | 0 问题（仅 CRLF 提示） |

清理约定：未直接删除任何文件。`.tmp/agent-tools`（ILSpy 安装/失败版本）、`.tmp/automation-v3-investigation`（反编译中间产物）、`Tools/stardew_agent/__pycache__`、`Tools/__pycache__`、调试重复日志均移动到 `.tmp/clean/automation-v3/`（对应 `tools-ilspy/`、`investigation-decompiled/`、`pycache-*`、`agent-test-debug.log`）。保留：源码/配置、最终构建 `.tmp/automation-v3-build/`、真机证据 `.tmp/automation-v3-evidence/mumu/`（含所有失败/成功原始 JSON/日志、备份、SHA-256）、离线测试最终日志；误自动保存版本在 `.tmp/clean/automation-v3/accidental-autosave/` 与设备 `files/.v3-quarantine/` 保留，不删除。设备最终状态：游戏进程已停止，Mods/MuMu.Automation 为2.1.0，Saves 10/10 与 v3 pre 哈希一致；未做任何 git commit/push，v3 远端 CI = NOT_RUN。
