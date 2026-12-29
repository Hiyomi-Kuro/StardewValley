# Stardew Valley 主机端自主 Agent v4 架构（2026-12-26）

## 1. 边界与继承

v4 **没有重写控制层**：协议仍是 `mumu-automation/2`，`Mod/MuMu.Automation` 仍是 **2.1.0**（29 supported / 9 UNSUPPORTED），`Tools/mumu_control.py` 的 IPC/Tick 心跳/进程保护未改。新增能力全在主机端 `Tools/stardew_agent/`，复用 v3 的：

`GameObserver → WorldModel → TaskPlanner → ActionExecutor → StateVerifier → RecoveryManager → AgentController → AgentReport`

v3 `--task farm_daily` 保留用于对照回归；v4 主模式为 `autonomous_day` / `long_term`，不使用工作坐标、固定路线或动作脚本。实际游戏状态只来自结构化 IPC；没有截图/OCR/模拟触摸/坐标点击/反射/作弊 setter。

```text
真实游戏进程（既有 Mod OnTick）
   │ state.json / result.state / capabilities / 只读查询
   ▼
GameObserver ──► GameSnapshot（sessionId + snapshotVersion + tick）
   │                    │
   │                    ├── get_locations / get_farm / get_npcs（会话/地点上下文）
   │                    └── get_objects / get_tile（增量世界知识）
   ▼
WorldModel（provenance + 可过期/不可达/未知分离）
   │
LongTermPlanner + LongTermMemory ──► 目标权重 / 短期任务原型 / facts-inferences-unverified
   │
   ▼
DynamicTaskPlanner（每周期重新生成 TaskBoard）
   │  发现 → 前置/资源/时间/体力/背包/工具/可达候选过滤 → 评分排序 → 解释
   ▼
PlanDecision(kind, taskId, taskKind, score, rationale, alternatives, terminal, step)
   │
ActionExecutor（白名单 + 实能力 + 唯一命令 id + 同 id 传输重试）
   ▼
真实 result（含 inline state）
   ▼
证据查询：get_tile（Hoe/Water）、get_objects（资源移除/拾取）→ 真实库存/延迟掉落
   ▼
StateVerifier → 黑名单/重新规划/clear_menu/安全终止
   │
   └── 成功只在真实状态成立后更新 GoalProgress / 任务历史 / 长期记忆
```

## 2. WorldModel v4 数据结构

实现：[`Tools/stardew_agent/world_model.py`](../../Tools/stardew_agent/world_model.py)

### 2.1 知识与来源

```python
@dataclass(frozen=True)
class Provenance:
    session_id: str
    location: str | None
    snapshot_version: int | None
    tick: int | None
    source: str          # get_objects / get_tile / get_npcs / get_farm / state.characters ...
    updated_at: str
```

每个已知目标/地块的主体或元数据带 provenance。`provenance_state()` / `tile_knowledge_state()` / `object_knowledge_state()` / `terrain_knowledge_state()` / `query_state()` / `local_scan_state()` 返回：

- `unknown`：没有成功读证据，或字段缺失/从未覆盖；
- `known`：同 session/location 且 snapshotVersion 在 TTL 内；
- `stale`：旧 session/location 或 snapshotVersion 年龄超过 TTL，历史保留但不可当当前事实；
- `unreachable`：`world.failure_details`/`failedTargets` 中的 Agent 推断（例如某站位 `NO_PATH`、某格 Hoe 未生成 HoeDirt），带原因、错误码与失败时 provenance。

`DEFAULT_TILE_TTL_VERSIONS=6`，`DEFAULT_QUERY_TTL_VERSIONS=12`（覆盖查询）。控制器另有刷新阈值：世界查询相对当前 inline snapshot 超过 6 个版本即重新 `get_objects`。

**失败/缺失不是缺席**：

- `get_objects` 响应不是对象/列表、容器读失败时不执行合并，旧知识保留为原状态；
- `matchedObjects/matchedTerrainFeatures > len(objects/terrainFeatures)` 表示截断：只增加/更新返回项，不撤销未返回项；
- 只有成功、完整且覆盖某区域的查询才在该覆盖圆内撤销消失的对象/terrain；
- `snapshot.characters` 缺失字段不清空 NPC；`get_npcs` 失败保留原记录；成功响应才更新该地点；
- session 变化重置当前世界缓存/失败集/地图运行记录，旧长期事实由 `LongTermMemory.reconcile()` 标 stale。

### 2.2 地图、格子与实体

| 结构 | 内容 |
| --- | --- |
| `locations: dict[name, LocationRecord-ish]` | `get_locations` 的 name/type/outdoors/isFarm/isGreenhouse/catalogued/visited；未访问不等于不存在。 |
| `map_records: dict[location, MapRecord]` | `width,height,visited_tiles:set[(x,y)],connections,first/lastSeenVersion`；访问格来自真实玩家 tile，连接来自真实 location 切换。 |
| `transitions: list[dict]` | `{from,fromTile,to,toTile,observedAtVersion,kind:"observed_transition"}`；`nearest_observed_route()` 只在已观察边上 BFS，反向门仅标为推断，不猜未见过出口。 |
| `tile_cache[(x,y)]` | `get_tile` 原始结构化数据：`inBounds,mapWidth,mapHeight,passable,water,object,terrainFeature,characters`；按地点存储，带 provenance。 |
| `objects/terrain_features` | 当前地点按距离排序的增量合并集合；每项 `x,y,distanceSq,object/terrainFeature` 与逐坐标 provenance。`terrain_at/object_at` 用于占用/站位判断。 |
| `_local_clear[(loc,x,y)]` | 对精确目标格做完整半径 0 `get_objects(terrain=true)` 的结果 `(provenance, clear)`：区分 `known_clear / known_occupied / stale / unknown`。用于防止 `get_tile.object` 看不到 Litter、以及宽扫描被 limit 截断导致误耕。 |
| `npcs_by_location` / `NPCInfo` | `name,display_name,kind,tileX,tileY,is_villager,can_socialize,friendship{points,hearts,status,giftsThisWeek,giftsToday,talkedToToday,...},raw`；来自 `get_npcs` 或完整 snapshot.characters，带来源。 |
| `farm_buildings` / `farm_animals` | `get_farm` 真实建筑/动物列表；当前存档 4 建筑、0 动物。 |
| `resources: list[ResourceTarget]` | 从 objects/terrain 分类：twig/stone/weeds/tree/grass/boulder/forage/interactive/…；字段 `kind,x,y,name,item_id,source,required_tool,action,can_be_grabbed,runtime_type,metadata,estimated_yield`。`interactive` 容器（如 FarmHouse 的 Chest error item）不误判为可采集 forage。 |
| `soil/crop` | `SoilTarget`/`CropTarget`：HoeDirt watered、crop ready/dead/grown。`dry_soil_targets/empty_tilled_targets/ready_crop_targets` 可只返回 fresh 知识。 |
| `failures/failure_details` | 不可达/失败目标黑名单：站位、土壤、对象、出口候选、NPC/plant 等；仅本次 session/location 有效，恢复/换 session 时按设计清理。 |

### 2.3 “可耕”判定规则

`passable=true` **只说明通行属性**，`WorldModel` 不把它当可耕事实：

1. `get_tile` 返回 `inBounds=true, passable=true, water=false, object=null, terrainFeature=null` → `arability_assessment.status="clean_hypothesis"`，`canClaimArable=false`；
2. 因为宽 `get_objects` 可能截断、`get_tile.object` 不显示 Litter，还必须对**同一坐标**成功读取 `get_objects(x,y,radius=0,limit=10,terrain=true)`，且返回完整（matched≤returned）并证明该格无 object/terrain，`local_scan_state="known_clear"`；
3. 只有此时才生成 Hoe **假设**任务；`Hoe` 返回 `ok=true` 不等于成功，必须动作后 `get_tile` 证明 `terrainFeature.kind=="HoeDirt"`（且未浇水）才计 `tilled_soil`；
4. 若 `ok=true` 扣了体力却无 HoeDirt，判验证 FAIL，Recovery 将 `soil:x,y` 拉黑，动态规划换下一候选，绝不重复无效挖地；若读到 HoeDirt，`arability_assessment.status="verified_soil", canClaimArable=true`。

## 3. 统一任务描述

实现：[`Tools/stardew_agent/tasks.py`](../../Tools/stardew_agent/tasks.py)

```python
@dataclass
class Task:
    id: str                      # 稳定目标级 ID，如 task:water:65,19
    kind: str                    # till_soil / water_soil / resource_clear / inspect_tile / ...
    goal: str                    # 进度归类 goal
    title: str
    preconditions: list[str]
    target: dict                 # 目标实体/位置/kind/名称/资源 key/种子槽等
    required_items: list[str]    # 工具/水/种子及实际条件摘要
    estimated_stamina: float     # 预计体力（实际由 result.state.stamina 核对）
    estimated_game_minutes: float
    base_priority: float
    priority: float              # 计算后的 score
    urgency: float
    benefit: float
    success_criteria: list[str]  # 真实状态/证据后置条件
    failure_reasons: list[str]
    recovery_strategy: str
    dependencies: list[str]
    status: str                  # CANDIDATE/ELIGIBLE/SELECTED/BLOCKED/.../PASS/FAIL/NOT_RUN/UNVERIFIED
    blockers: list[str]
    score_breakdown: dict[str,float]
    explanation: str
    metadata: dict
```

任务种类：

- **农场**：`inspect_tile`（只读干净假设）、`scan_candidate`（半径0局部占用完整查询）、`till_soil`、`water_soil`、`harvest_ready`（须验收）、`plant`（须验收且有种子）、`consume`（须验收且低体力/有食物）。
- **资源**：`resource_clear`（Twig/Stone/Weeds 等真实对象/地形；只调度验收通过的精确工具变体）、Forage/容器等未验证只报告；树/草/大石等未验收不动作。
- **NPC**：`npc_greet`（位置/友谊/距离；只 `walk_to` 到相邻 + `talk`；带选项的对话识别并 `close_menu`，`answer_dialogue/advance_dialogue` 未验收则 NOT_RUN）。
- **地图**：`map_probe_boundary`（只读边界探测）、`explore_transition`（走到已观察 passable 边界开口→向外一步，验证实际地点切换）；`return_farm`（时间/体力不足且离农场时，只在已有观察路线时允许；路线未知则 blocked，不猜坐标）。
  
## 4. DynamicTaskPlanner：发现、过滤、排序与解释

实现：[`Tools/stardew_agent/autonomous.py`](../../Tools/stardew_agent/autonomous.py)

每个 `plan_next` 周期从当前快照重新生成 `TaskBoard`（不做一次性固定计划）：

1. **任务发现**：从 WorldModel fresh 数据生成候选；已知失败目标跳过；必要前置由细分任务表达（`inspect_tile → scan_candidate → walk_to → use_tool`，种子/对话/工具选择类似）。
2. **可用性过滤**（blocked 原因写入 task/报告）：
   - 动作精确变体必须在 `VerificationRegistry` 真机 PASS；仅 capabilities supported 或 synthetic PASS 不调度；
   - 时间：`clock_minutes >= work_end_minutes` 或不足以完成预计成本；
   - 体力：`exhausted` 或 `stamina - estimated_stamina < min_stamina_reserve`；字段不可知时也保守 blocked；
   - 背包：需要掉落入包且 `free_slots==0` 且无预测物品既有堆叠 → `INVENTORY_FULL`；
   - 工具：工具栏无所需工具或水壶 `waterLeft<=0`（非 bottomless）→ blocked；
   - 目标/路径：没有新鲜知识、候选被截断未局部验证、没有安全正交站位、目标 blacklist；
3. **评分**：

```text
score = base_priority + long_term_bonus + benefit + urgency
        - 0.35 * manhattan_distance_to_target - 0.15 * estimated_game_minutes
```

- 高优先：到点安全退出/已就绪作物（若验收）/干土浇水/已验证且有利可图的近期资源/待种已耕地；
- 长期目标增加相应权重（例如资源积累提高已验证 twig/stone/weeds 的分数；作物目标仅在作物动作已验收且种子存在时提高 plant/water）；
- 每个 PlanDecision 记录 `score`、分项、距离、时间、比较的候选数、`alternatives`；`rationale` 说明为什么选它。报告 `taskBoard` 含所有候选/blocked/替代项。
4. **动态调整**：动作后重新观察/证据回读，更新 WorldModel & progress；下一周期重新生成任务。目标消失由完整刷新更新；路径失败仅标失败站位，下一周期可换另一正交站位；新耕地出现使浇水任务变高；达到配额后停止该类任务。
5. **安全结束**：无 eligible 任务时：
   - 所有必需配额（本次 till/water/resource 预算）由真实状态验证 → `finish partial=false` → `COMPLETED`；
   - 否则记录剩余配额、blocker（`STAMINA_RESERVE/TIME_WINDOW_ENDED/NO_WATER/NO_ARABLE_CANDIDATE/NO_HOE/INVENTORY_FULL/RESOURCE_ACTIONS_NOT_VERIFIED/GOALS_PENDING...`）并 `PARTIAL`；不会因超时/失败伪报 PASS。
6. **NOT_RUN/UNSUPPORTED 报告**：`notRun` 明确列出未验收的 harvest/plant/consume/answer_dialogue/advance_dialogue、未验证资源变体、sleep/save_game UNSUPPORTED；它们不是动作脚本的一部分。

### 4.1 门发现示例（不依赖固定坐标）

FarmHouse 进入时只知道玩家/地图尺寸；边界扫描从最近的底边开始逐个 `get_tile`。只有观察到 `passable=true` 的边界格才生成 `walk_to` 到该格，到达后下一周期向外一步 `walk_to(x+dx,y+dy)`，期望 `transitionTo="*"`。真实 gameplay 的延迟 warp 由控制器有界重新观察；StateVerifier 只认真实 location 变化 + world-ready。v4 测试故意用与 v3 不同的门坐标证明没有硬编码。**证据边界**：本轮只在已暂停的真机专用会话上用宿主手工只读探针验证了真实 FarmHouse 边界/延迟 warp 现象；完整 `autonomous_day` 未在该加载会话后的新进程中跑成，因此不把手工探查写成 v4 Agent 真机 PASS。

### 4.2 工具准备与 Litter 约束

真机发现刚加载时 `player.activeSlot=0` 但 `activeItem=null`，对同槽 `use_tool` 会安全失败（PRECONDITION：slot does not hold a tool）。动态规划器对“目标工具槽=当前槽且 activeItem null”先生成一次 `select_slot`，成功后写入 `prepared_tool_slots`，再 `use_tool`；不会循环选择。`walk_to` 不能到占用 Litter 格：资源清除使用已验证的相邻工具动作；拾取型 interact 只在角色已站同格且验收通过时可用。

## 5. 验收登记与真实验证扩展

实现：[`Tools/stardew_agent/verification.py`](../../Tools/stardew_agent/verification.py)

登记项带 `action,variant,level,status,evidence,notes`：

- `real_device PASS`：v3 的 `walk_to`、`use_tool:hoe`、`use_tool:wateringcan`、`interact:litter_same_tile`、`talk:npc_greet`、`close_menu:dialogue`；v4 新增独立验收 `use_tool:axe_twig`、`use_tool:pickaxe_stone`、`use_tool:axe_weeds`（证据见审计报告）。
- `synthetic_only PASS`：harvest/plant/consume/answer_dialogue/advance_dialogue；默认 `allow_synthetic=False`，仅单测可显式打开验证主机逻辑，永远不会因测试而变成真机登记。
- 未登记变体（如 axe_tree、其他工具变体）不可调度；缺工具/冷却/背包等只产生 blocked/NOT_RUN。

`StateVerifier` v4：

- `walk_to` 支持 `transitionTo="*"`：要求 before/after location 不同且新状态 world-ready；
- `get_objects` 只读验证结构化 objects/terrain 列表；
- 资源清除要求工具结果 OK + 后置 `get_objects` 完整证据该格 object 消失 + 库存相较 before 真正增加。Stone/Fiber 掉落是异步 Debris：控制器在移除成功后以有界等待（≤2.5s）观察真实掉落入包（不把延迟当失败，也不伪造库存）；Axe→Twig Wood 在结果内立即入包。

## 6. 长期目标与记忆

实现：[`Tools/stardew_agent/long_term.py`](../../Tools/stardew_agent/long_term.py)

六个持久目标及当前分解：

| 目标 | 进度来源 | 短期任务/阻塞 |
| --- | --- | --- |
| 农场发展 | 真实 HoeDirt/浇水/成熟作物/本次收获 | till/water（若验收可 harvest）；无作物可收仍可耕地浇水 |
| 资源积累 | 背包 Wood/Stone/Fiber，目标各 2 | 已验证 clear_twig/break_stone/clear_weeds；达到后降低权重/完成 |
| 工具升级准备 | 工具 upgradeLevel + 材料 | `craft/shop` UNSUPPORTED → blocked；仍可先积累资源 |
| 作物生产 | 种子数、观察作物、本次 plant/harvest | 无种子 → blocked `NO_SEEDS_IN_INVENTORY`；有种子但 plant/harvest 未真机验收 → `blocked_unverified`；单测打开 synthetic 后可分解并执行 |
| 地图探索 | WorldModel 访问地图数/已观察转换/已访问格/目录 | 边界只读探测、真实出口步进；只在观察到的边上建图 |
| NPC 关系 | 当前地点 NPC/友谊/本次问候 | 无当前 NPC 只声明当前地点不可见（不推断全游戏无 NPC）；有可社交 NPC 生成已验证 talk；高级选项未验收 blocked |

`LongTermMemory` schema 1：

```json
{
  "schema": 1,
  "scope": {"sessionId":"...","location":"Farm","snapshotVersion":...,"tick":...,"knownLocations":[...],"visitedLocations":[...]},
  "facts": {"soil:65,19": {"kind":"fact","value":{...},"status":"current|stale","source":"verification:get_tile","sessionId":"...","location":"...","snapshotVersion":...,"tick":...}},
  "inferences": {"unreachable_or_unusable:stand:66,17": {"kind":"inference","value":{...},"status":"active|refuted|stale","basis":"single failed ...","source":"agent_inference"}},
  "unverified": {"action:harvest:ready_crop": {"kind":"unverified","hypothesis":{...},"status":"unverified|refuted|confirmed","neededEvidence":"..."}}
}
```

- **事实**只来自真实游戏结构化响应/验证证据（如 `get_tile` HoeDirt、`get_objects` 移除+库存增加、状态位置/背包）；
- **推断**是 Agent 从一次观察得出的结论（如 `NO_PATH` 站位、某格工具无效），带 basis，非永久地图事实，可在后续成功证据 `refute_inference`；
- **未验证**是未在真机接受的假设/动作变体；确认后 `confirm_unverified` 移入 facts 并保留 `confirmedHypothesis` 追溯，不能直接混成事实；
- 新 session `reconcile` 将旧 current/active fact/inference 标 `stale`，unverified 保持未验证；`save` 仅原子替换 Agent 自己的记忆文件（`tmp+os.replace`），不触碰游戏存档。

## 7. 安全、恢复与边界

- 每个逻辑动作唯一 `agent-<runToken>-<seq>-<action>` 命令 id；传输超时/连接错误最多同 id 重试让 Mod 幂等环去重；Tick stall/进程失联标 uncertain、立即停止，绝不重放副作用；`--allow-process-recovery` 仅显式重启并将任务标 INTERRUPTED（不碰 Saves）。
- 非幂等动作（Hoe/WateringCan/Axe/Pickaxe/plant/harvest/consume/talk）失败后目标/站位拉黑并重规划；不把 `ok=true` 当成功。
- 菜单/对话意外阻塞：Recovery 通过已验证 `close_menu` 清掉再重读；对话选项未验收时不自动选，仅关闭和记录。
- `sleep`/`save_game`/`new_game`/`craft`/`shop` 等仍 UNSUPPORTED；v4 从不调用，不用 `set_time/set_stamina/set_money/add_money/warp` 伪造工作任务；不会强行跨日或写入存档。
- `SaveGame.Load` 仍 HOLD：主循环不调用 `load_save`；只有测试宿主在已备份专用存档上做 import bootstrap（仍可能 Tick stall，由 `mumu_control` 心跳守卫快速识别）。测试完成立即 force-stop，磁盘 Saves 前后逐文件 SHA-256 比较；若发现意外自动保存则保留证据并从 pre 备份逐字节恢复（见审计报告）。
- 恢复/续跑：报告保存原始 `progress` 字段（v4 修正 v3 只保存 summary 导致细粒度恢复不足的问题）；仅同 sessionId 接受恢复，不同 session 重置内存进度并记录 `accepted:false`。v4 synthetic 测试覆盖同 session 续跑不重复已完成非幂等资源目标与新 session 重置。
- 真机边界：当前专用存档无种子/食物/成熟作物/可及任务 NPC，相关任务只在合成测试中验证；不能宣称真实 PASS。跨区域 Farm→Town 通用导航未真机覆盖。v4 完整 `autonomous_day` 任务是 **NOT_RUN**（`SaveGame.Load` 在本轮大量重试中仍 Tick stall/Timeout，根因 HOLD）；真机仅完成独立动作验收与手工结构化探查，不等于 Agent 自主经营 PASS。

## 8. 关键文件

- 新增：`Tools/stardew_agent/{autonomous,long_term,tasks,verification}.py`、`Tools/tests/test_stardew_agent_v4.py`、`docs/architecture/automation-agent-v4.md`、`docs/audit/automation-v4-report.md`。
- 修改：`Tools/stardew_agent/{models,world_model,planner,verifier,recovery,controller,cli,__init__,README}.md/py`（README.md 为说明）、`Tools/tests/run-all.ps1`、`.github/workflows/ci.yml`、`Tools/README.md`、`README.md`、`AGENTS.md`。
- 未改：`Mod/MuMu.Automation/*`（保持 2.1.0 / 原 DLL 构建）、`Tools/mumu_control.py`、`Mod/ModFramework.Runtime`、全部游戏存档。
- 保留：v2/v3 全部未提交修改、构建 `.tmp/automation-v2-build` / `.tmp/automation-v3-build`、证据 `.tmp/automation-v2-evidence` / `.tmp/automation-v3-evidence`；v4 新证据在 `.tmp/automation-v4-evidence/`。清理不删除，只移动到 `.tmp/clean/automation-v4/`。
