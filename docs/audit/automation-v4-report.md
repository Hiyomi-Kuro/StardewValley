# Stardew Valley 自动化 v4 审计与交付报告（2026-12-26）

## 1. 范围、结论与状态口径

- 目标环境：Stardew Valley Android **1.6.15.0 / versionCode 239 / StardewValley 1.6.15.24354**，MuMu VM index 0（V2309A / Android 12 / x86_64 Houdini），adb `127.0.0.1:16384`。
- v4 未重写控制层：**`Mod/MuMu.Automation` 保持 2.1.0 未修改**（原 v3 DLL 哈希 `66a1b1a5…8513d6`、v2 构建 `ef6a5aa1…032a` 均保留）；**`Tools/mumu_control.py` 未修改**；协议仍 `mumu-automation/2`、29 supported / 9 UNSUPPORTED。
- 交付核心是主机端 `Tools/stardew_agent/` v4.0.0：在既有 `GameObserver/WorldModel/TaskPlanner/ActionExecutor/StateVerifier/RecoveryManager/AgentController` 上扩展，新增 `autonomous_day`/`long_term` 动态任务模式，同时保留 v3 `farm_daily` 回归。无截图、OCR、坐标点击、模拟触摸或作弊 setter。
- 状态严格区分：
  - **PASS**：本轮真实执行且通过；
  - **FAIL**：真实执行失败（保留原证据，不隐藏）；
  - **NOT_RUN**：未真实执行（例如当前专用存档缺种子/食物/成熟作物）；
  - **UNSUPPORTED**：能力表明确不支持（sleep/save_game/craft/shop 等）。

## 2. 开发前审计与基线保留

- 开工 `HEAD=105fd14149c046860a193c4fe05a72d45f4a40b8`，工作区已有 v2/v3 全部未提交修改与未跟踪源码/构建/证据。没有 commit、reset、checkout、clean 或改写 v2/v3 证据。
- 基线审计保存于 `.tmp/automation-v4-evidence/audit/`：`git-status-before.txt`、`tracked-working-diff-before.patch`（v2/v3 既有 tracked 改动的二进制安全补丁）、`source-before-sha256.txt`（45 个源码/文档 SHA-256）、基线测试日志。
- 基线实际结果：v3 Agent **34/34 PASS**；控制层 fake-adb **28/28 PASS**；既有 Mod 构建产物哈希保持不变。
- 开工阅读并遵循：`AGENTS.md`、`docs/audit/automation-v2-report.md`、`docs/audit/automation-v3-report.md`、`docs/architecture/automation-control-layer.md`、`docs/architecture/automation-agent-v3.md`、`Tools/stardew_agent/`、`Tools/mumu_agent.py`、`Tools/mumu_control.py`、`Mod/MuMu.Automation/`。

## 3. v4 实现摘要

完整数据结构/评分/安全语义见 [`docs/architecture/automation-agent-v4.md`](../architecture/automation-agent-v4.md)，运行说明见 [`Tools/stardew_agent/README.md`](../../Tools/stardew_agent/README.md)。

### 3.1 文件清单

**新增**

| 文件 | 作用 |
| --- | --- |
| `Tools/stardew_agent/tasks.py` | 统一 Task / TaskBoard / 状态机。 |
| `Tools/stardew_agent/autonomous.py` | DynamicTaskPlanner：发现→过滤→评分→解释→物化为原语动作→note_outcome。 |
| `Tools/stardew_agent/long_term.py` | 六长期目标、权重/短期分解、facts/inferences/unverified 持久记忆。 |
| `Tools/stardew_agent/verification.py` | 真机动作变体验收登记；capabilities≠可调度。 |
| `Tools/tests/test_stardew_agent_v4.py` | v4 25 项 unittest/集成测试。 |
| `docs/architecture/automation-agent-v4.md` | v4 架构。 |
| `docs/audit/automation-v4-report.md` | 本报告。 |

**修改（均为 v3 新建、尚未入库的源文件扩展）**

| 文件 | 修改 |
| --- | --- |
| `Tools/stardew_agent/models.py` | 库存容量/空槽、种子识别、查找物品、in-game clock minutes 等辅助；原解析保持兼容。 |
| `Tools/stardew_agent/world_model.py` | 从 v3 邻近缓存升级为带 provenance/TTL 的地点、地图、格子、NPC/友谊、建筑/动物、资源、作物、失败统合模型；增量合并、截断保护、局部占用查询、可耕假设边界。 |
| `Tools/stardew_agent/planner.py` | TaskSpec v4 预算/时间参数；GoalProgress 动态计数/工具准备/恢复原始 progress；PlanDecision 解释字段；TaskPlanner 委派 DynamicTaskPlanner；v3 farm_daily 逻辑保留。 |
| `Tools/stardew_agent/controller.py` | v4 上下文读取、动态规划/证据回读、局部占用查询、延迟掉落等待、动态进度/任务历史/世界/长期记忆同步、真实 progress 续跑、最终报告。 |
| `Tools/stardew_agent/verifier.py` | 通配真实转场验证、get_objects 结构验证、资源清除移除+库存增益验证。 |
| `Tools/stardew_agent/recovery.py` | 资源/出口/plant/NPC 等目标级黑名单扩展；scan 失败仅跳过候选不断言占用。 |
| `Tools/stardew_agent/cli.py` / `__init__.py` | v4 CLI 选项、registry/memory 注入、版本 4.0.0、导出。 |
| `Tools/stardew_agent/README.md` | v4 运行/参数/模块/报告/边界说明。 |
| `Tools/tests/run-all.ps1`、`.github/workflows/ci.yml` | 加入 v4 测试套件。 |
| `Tools/README.md`、`README.md`、`AGENTS.md` | 入口/状态/测试说明更新。 |

**未修改而保留**

`Mod/MuMu.Automation/*`、`Mod/ModFramework.Runtime/*`、`Tools/mumu_control.py`、`Tools/mumu_agent.py`、`Tools/stardew_agent/{executor,observer}.py`、v3 测试 `Tools/tests/test_stardew_agent.py`、`Tools/tests/test_mumu_control.py`、`Tools/tests/AutomationTests/*`、v2/v3 构建和证据。

### 3.2 关键实现点

- **WorldModel**：`Provenance(session_id,location,snapshot_version,tick,source)`；`unknown/known/stale/unreachable` 分离；快照/会话切换、TTL、完整覆盖才撤销缺席、截断不撤销；宽查询之外用目标格半径 0 `get_objects(terrain=true)` 验证隐藏 Litter/terrain；`passable=true` 仅 `clean_hypothesis`，真实 HoeDirt 才 `verified_soil`。
- **统一任务**：每个 Task 有 id/kind/goal/preconditions/target/required_items/estimated_stamina/estimated_game_minutes/base+computed priority/urgency/benefit/success_criteria/failure_reasons/recovery_strategy/dependencies/blockers/explanation。
- **动态规划**：每周期重建候选；按时间窗、体力保留、工具/水/种子、背包空位、精确动作验收和失败集阻塞；评分 `base+longterm+benefit+urgency-0.35*distance-0.15*time`；解释与 alternatives 落入每个 PlanDecision 与报告。
- **农场**：成熟作物（验收门控）→干土浇水→候选只读检查→局部占用检查→Hoe→真实 HoeDirt→浇水验证；种子/食物存在且动作验收才 plant/consume。
- **资源**：只调度真机验收的 Axe→Twig、Pickaxe→Stone、Axe→Weeds；验证目标 object 移除和 Wood/Stone/Fiber 库存增加（Stone/Fiber 等待异步 Debris 入包）；树/草/forage/容器记录未验证/NOT_RUN。
- **NPC/地图**：读取友谊，当前地点 talk + 对话关闭；未验收选项不动作。边界只读探针发现开口，真实切换后记录地图连接；未观察出口不猜。
- **长期能力**：六目标、权重和短期任务分解；记忆三分区、原子落盘、跨 session stale；无种子/未验证/升级缺 craft/shop 均明确阻塞。
- **安全恢复**：同 id 传输重试仅对幂等 Mod IPC；Tick stall/process lost uncertain 不重放；v4 修正报告保存 raw `progress`，同 session 续跑不重复侧效，新 session 重置。

## 4. 本地真实测试结果（主机，不接触设备）

最终回归日志保存在 `.tmp/automation-v4-evidence/final-*.log`（填充详见 §8）。

| 套件 | 结果 | 说明 |
| --- | --- | --- |
| `python Tools/tests/test_stardew_agent_v4.py` | **25/25 PASS** | WorldModel 6、验收登记1、动态规划5、自主执行11、长期2；覆盖要求全部类别。 |
| `python Tools/tests/test_stardew_agent.py` | **34/34 PASS** | v3 兼容回归，原断言保持。 |
| `python Tools/tests/test_mumu_control.py` | **28/28 PASS** | 既有 Tick/进程保护回归。 |
| `dotnet Tools/tests/AutomationTests/bin/Release/net8.0/AutomationTests.dll` | **165/165 PASS** | 既有二进制直接运行；未改 Mod，未重新构建。 |
| `python Tools/tests/test_ci_offline.py` | **13/13 PASS** | 含新 CI 步骤、编码/mojibake/schema/privacy 门禁。 |
| `python Tools/privacy-scan.py` | **RESULT: OK** | 仅既有机器路径 INFO。 |
| `git diff --check` | **PASS（0 whitespace errors；仅 CRLF 提示）** | 未 stage/commit。 |
| `AutomationContractTests` 真实反射契约 | **NOT_RUN（v4）** | v4 未改 Mod；本机 `.tmp/phase2.2-b2/refs` 参考程序集缺失。v3 保留的 131/131 真实反射证据仍有效，不冒充 v4 重跑。 |
| 远端 CI | **NOT_RUN** | 未 commit/push；本地离线门禁通过。 |

### 4.1 测试与需求映射

| 要求 | 测试/证据 |
| --- | --- |
| WorldModel：未知/已知/过期/不可达、增量/截断、不把失败当缺席、session 重置、NPC/建筑/地图、可耕非 passable | `WorldModelV4Tests` 6 项 |
| 动态任务规划：多任务排序、解释、长期加权、前置/验收门控、时间/体力/水/背包/工具不足 | `DynamicPlanningTests` 5 项 + `test_inventory_full_and_missing_tool...` + `test_work_cutoff...` |
| 多任务自主执行：地图转场+检查+占用地验证+耕地+浇水；资源+耕地+浇水；NPC问候 | `AutonomousExecutionTests` 对应测试，模拟不同门坐标、隐藏 Litter、延迟掉落 |
| 路径失败/重规划：仅拉黑 NO_PATH 站位换替代站位；假成功 Hoe（ok=true无HoeDirt）拉黑换候选不重复 | `test_path_failure_blacklists_only_failed_stand_and_replans`、`test_invalid_hoe_candidate_is_blacklisted_and_never_retried` |
| 资源不足：体力 reserve、水=0、背包满、缺 Hoe | 对应 blocked/PARTIAL/无动作断言 |
| 游戏状态过期/中断恢复：TTL stale、新 session 重置；同 session 恢复不重复侧效；Tick stall 不重放 | `LongTermMemory...`、dynamic resume、tick stall 测试 |
| 长期记忆/目标：六目标、三分区持久化、stale、确认假设不混事实；synthetic-only 不真机 PASS | `LongTermTests` 2 项 + multi-task memory assertions |

## 5. MuMu 专用存档与真机证据

### 5.1 备份、SHA-256 与只读初始化

- VM `mumu-cli info -v all`：index0、V2309A、Android12、`adb_host_ip=127.0.0.1`、`adb_port=16384`、`start_finished`。
- v4 基线备份：`.tmp/automation-v4-evidence/mumu/pre/`。
  - 主机拉取 Saves **10 文件**、Mods **30 文件**；`.tmp/automation-v4-evidence/mumu/pre/device-saves-pre-sha256.txt` 逐文件记录 SHA-256，本地逐文件重算 **10/10 匹配**。
  - 专用存档 `AutoTestFarm_20261226` 四文件及 `B3Farm_457885503` 四文件哈希与 v3 pre/最终一致；另一个 `AutoTestFarm_457885503` 两文件仍旧基线。原始 `B3Farm_457885503` 从未作为 v4 写入/加载目标。
  - 设备 Mods 实际身份：Runtime `ac1800a3…a5d55`、MuMu.Automation DLL `66a1b1a5…8513d6`（=v3构建）、manifest `796c4884…`；v4 未重部署、未改 APK/VM 数据。
- `SaveGame.Load` 仍 HOLD，并再次在本轮真实重试中表现为大量 `TickStallError`/`ControlTimeout`。宿主每次失败立即 force-stop，不重放旧命令、不写 Saves；重启 VM 后恢复主屏幕/唤醒，继续仅用已备份专用副本。重试日志：`.tmp/automation-v4-evidence/mumu/live-day-01-loader-*.txt` 与 `pre/device-saves-pre-sha256.txt` 对照。
- 成功加载后使用既有 `pause_time` 暂冻时钟以完成只读探查与初始验收；最终自主任务前用 `resume_time` 恢复真实时间流逝。Agent 自身 policy 不含 pause/resume，两者仅宿主安全保护，不是任务动作或作弊 setter；不调用 set_time/set_stamina/set_money/add_money/warp/sleep/save_game。

### 5.2 独立真机动作验收（新资源变体，先验收后纳入）

成功暂停专用存档会话：`20261226T125735617Z`（见 `.tmp/automation-v4-evidence/mumu/probe-paused-state.json`、`exploration/` 原始回执/状态）。先用 read-only 探查真实对象：附近 341 个 Objects（半径32只返回最近100）、Tree/Grass 等 Terrain；观察到多种 itemId 的 Twig/Weeds/Stone。随后独立执行：

| 变体 | 命令 id / 原始文件（`.tmp/automation-v4-evidence/mumu/standalone/`） | 真实结果 |
| --- | --- | --- |
| `use_tool:Axe`→Twig | `v4-standalone-06-select-axe`、`-07-axe-twig`、`-08-check-twig` | 首次未 select 时 `ok=false PRECONDITION_FAILED slot 0 does not hold a tool`（无副作用，证明需工具准备）；`select_slot(0)` 后 Axe `(60,20)` `ok=true`，stamina270→268，activeItem Axe；后置 `get_objects` Twig 消失，库存新增 Wood×1（`after-axe-state.json`）。 |
| `use_tool:Pickaxe`→Stone | `v4-standalone-09-state`、`-10-pickaxe-stone`、`-11-check-stone`、`-12-state-after-debris` | 从 `(60,21)` 对相邻 `(59,21)` id343 Stone：`ok=true`，stamina268→266，activeItem Pickaxe；后置 objects 无该 Stone；内联库存暂未变，稍后 get_state 实际 Stone+1（`after-pickaxe-settled-state.json`）。证明延迟掉落并纳入有界等待验证。 |
| `use_tool:Axe`→Weeds | `v4-standalone-13-walk-weeds-stand`、`-14-axe-weeds`、`-15-check-weeds`、`-16-state-after-weeds` | 寻路至相邻站位后 Axe `(59,19)` Weeds id675：`ok=true`，stamina266→264；后置 objects 该 Weeds 消失；稍后库存 Fiber+1（`after-axe-weeds-settled-state.json`）。 |

所有探查/动作只在内存态；过程中 Saves 逐文件 SHA-256 与 pre **一致**（`post-probe-saves-sha256.txt`）。完成后强制停止游戏。登记表 `verification.py` 仅把上述精确变体标 real-device PASS；harvest/plant/consume/answer/advance 仍 synthetic-only。

### 5.3 完整 v4 自主经营真机验收：**NOT_RUN（被 `SaveGame.Load` 环境 HOLD 阻塞）**

- 目标：在新进程的专用测试存档中，让 v4 `AgentController --task autonomous_day --till 3 --water 3 --max-resource 3` 从清晨开始连续自主执行地图发现、资源清除、农田检查/耕地/浇水、验证与重规划，并保留 `report.json`/原始结果/最终状态。**本轮没有取得这个完整 v4 Agent 真机报告，因此严格记为 NOT_RUN，不能写成 PASS。**
- 实际发生：成功进行的独立真机验收/手工结构化探查在会话 `20261226T125735617Z`（暂停中的专用存档，§5.2）。在该会话后强制停止并尝试为最终 Agent 实跑重新加载时，MuMu/Houdini 的 `SaveGame.Load` 反复出现：
  - 大多为 `TickStallError`（如 `last_tick=375..3450 stalled=6–8s process_alive=True`）；
  - 少数 `ControlTimeout`（load_save 等世界就绪/新鲜标题等待超时）；
  - 重试覆盖 `settle_ticks` 0/30/60/120/150/180/240/300/360/450/600/900/1200，强制停止后重新 `am start`、经 `mumu-cli control app launch` 前台启动、VM `restart`、VM `shutdown`+`launch` 冷启动、原始专用副本和新建的等哈希专用副本，以及把游戏可重建的 `cache`/`code_cache` 移动到 `/data/local/tmp/stardew-v4-cache-quarantine-20261226/` 后重启（保留 `files`、`shared_prefs`、Saves、Mods 不动，随后 ART 已重建新 cache/code_cache）；均未使最终 v4 Agent 在可操作世界中启动。
  - 用户后续反馈“已加载”时只读到新游戏开场：session `20261226T163611293Z`、`mode=3/hasLoadedGame=false/currentMinigame=GrandpaStory/location=Temp/day=0/clock=06:00`、空背包，原 Saves 仍10/10与 pre 一致。宿主用既有结构化 `exit_to_title`（command id `v4-host-20261227-exit-grandpa-story-01`，结果 `ok=true,requested=true`，状态回 `mode=0,TitleMenu`，证据 `mumu/title-recovery/`）安全退出误开的开场，再对健康长跑进程尝试 `load_save(AutoTestFarm_20261226)`；仍在 `last_tick=16965 stalled=8.0s` 出现 TickStall。随后立即 force-stop，最终 Saves 仍10/10一致（`mumu/final-post-user-attempt-save-sha256.txt`）。v4 Agent 没有接管或操作该开场世界。
  - 原始失败日志全部保留：`.tmp/automation-v4-evidence/mumu/live-day-01-loader*.txt`（18 份日志合计记录 **128 条** TickStall/ControlTimeout 错误行；其中早期少量为重试时读到旧 IPC 的重复尝试，其余为真实新进程加载；覆盖上述所有重试策略）。已落盘的尝试摘要如 `mumu/live-day-01/load-attempts.json`、`load-attempts-05.json`、`mumu/probe-load-attempts.json` 也保留；被主动终止的后续批次只留下逐次文本日志。这些是**真实加载 FAIL / 环境 HOLD** 的证据，不是 Agent 动作 FAIL（Agent 在真实环境尚未开始任务）。
- 运行过程中曾为安全探查加载成功过一个暂停会话（§5.2）；它用于只读状态/对象调查及独立资源工具动作验收，之后强制停止。不能把这个早期加载成功或 v3 的 `farm_daily` 真机成功冒充 v4 `autonomous_day` 真机成功。最终真相：**v4 Agent 真机自主经营 = NOT_RUN；独立新动作真机验收 = PASS（Axe→Twig/Pickaxe→Stone/Axe→Weeds）；完整控制层/主机逻辑 = PASS（tests）；`SaveGame.Load` = FAIL/HOLD。**
- 为验证新副本身份，v4 额外创建过 `V4DedicatedFarm_20261226` 等哈希专用副本（主机哈希记录 `mumu/new-dedicated-copy-renamed-sha256.txt`）。未改写任何原 Saves；失败后所有新增副本移入设备 `files/.v4-quarantine/`，最终核对 Saves 10 文件与基线**逐文件一致**（`mumu/saves-after-quarantine-new-copy.txt` / 最终 `post-save-sha256.txt`）。未调用 `save_game/sleep/set_time/set_stamina/set_money/add_money/warp` 或任何存档编辑。游戏进程最终 force-stop。
- 这意味着“首个核心验收：自主经营一个游戏日”在当前 MuMu 环境 **未完成真机验收**；完成的是其实现、完整结构化合成验证、真实动作单体验收和真实失败证据。要关闭该缺口，需先在不依赖不可靠 `SaveGame.Load` 的条件下获得已加载的专用测试会话（如另行授权的稳定加载修复/可复用暂停 fixture），然后直接运行 §1 已提供的 `autonomous_day` CLI 并检查 `report.json`、动作后真实状态及 Saves 哈希。

## 6. 已知缺陷、边界与下一阶段建议

1. **`SaveGame.Load` 仍 HOLD**：本轮再次证实在 MuMu/Houdini 上异步加载随机 Tick stall；主机能在约8s内识别、force-stop/重启，但成功率不稳定。对唯一/有价值存档禁止依赖；继续定位需在只读诊断构建中对 loader 各 Task/yield 阶段心跳，或换非 Houdini 真机对照。v4 没有用不稳定 load_save 作为 Agent 自主动作。
2. **游戏日完整跨夜 NOT_RUN/UNSUPPORTED**：`sleep`/`save_game` 未实现；v4 不做跨夜、不伪造“一整天到凌晨”的结束。真机验收覆盖同一连续会话内从起床/清晨开始的一段自主动态经营；若预算/时间/体力先到则按真实状态结束，完整 06:00→02:00 结算/存档未宣称 PASS。
3. **未真机验收动作**：harvest/plant/consume/answer_dialogue/advance_dialogue 没有专用种子/食物/成熟作物/带选项对话的真实执行证据；默认在 v4 `notRun` 标 NOT_RUN，仅合成测试在 `allow_synthetic=True` 下验证逻辑，记忆仍把其标 unverified。不得把合成 PASS 写成真机 PASS。
4. **作物全周期受限**：当前存档无种子，商店 UNSUPPORTED，不能通过作弊/改存档凭空获得；作物生产长期目标显式 blocked。需要获授权的 fixture 专用存档与独立动作验收后再开放真实种植/收获/进食。
5. **资源变体覆盖有限**：仅 Twig(id294 name Twig)、Stone(id343)、Weeds(id675) 独立真机验收；Axe/Pickaxe 对其他树/大石、Grass/Scythe/forage/容器、武器未验收，不调度。Tool grading/技能/蓄力 AOE 未建模，只 power=1。
6. **地图探索边界**：FarmHouse→Farm 为实际发现边界开口+真实延迟 warp；Farm→Town 等跨区域通用导航未真机覆盖，不猜出口/不保证召回。返回农场任务仅在已观察路线存在时可用；否则低体力/晚时安全停 PARTIAL（可能停在非农场位置，不调用 warp）。长时多区域推进需只读出口/门元数据或更完整地图图结构。
7. **NPC 长对话**：默认只做已验证 talk+关闭；选项/推进等未验收不自动处理。真正对话选择状态机需先在真机带选项 fixture 验收。
8. **Litter/地形**：`get_tile.object` 不暴露 Litter 且宽 get_objects 会截断；v4 用目标格局部完整查询弥补，仍可能因游戏内部隐藏地形/ porch 等使 Hoe ok=true 无 HoeDirt，此时扣少数体力后判 FAIL 拉黑换候选，不重试同一格。更高效率需 Mod 只读暴露实际可耕/占用属性，但本阶段禁止重写接口故未做。
9. **时间流逝/自动存档风险**：游戏日相对墙钟很快；真机运行需宿主 guard、及时 force-stop、前后哈希。若未来长时运行，应加只读自动暂停/跨日检测（需另授权/验收），不能使用 set_time/sleep。
10. **Host-only 逻辑规模**：Python Agent 串行 IPC 每动作约0.3–0.6s，适合农场小时段，不等同低延迟游戏AI；持续经营需后台/增量事件、每周期少量查询、断点长期记忆。当前真机成功仅覆盖已实际执行路径/本VM/本存档。

## 7. 最终交付物与保留物

- **v4 源码**：`Tools/stardew_agent/`（15 个 `.py` + README）及 `Tools/mumu_agent.py` 启动器；新功能/修改清单见 §3.1。旧 `Mod/MuMu.Automation` 二进制/源码和 `Tools/mumu_control.py` 原样保留。
- **新增测试**：`Tools/tests/test_stardew_agent_v4.py`；CI/本地 runner 已登记。
- **文档**：本报告、`docs/architecture/automation-agent-v4.md`、`Tools/stardew_agent/README.md`，以及根 `README.md`/`Tools/README.md`/`AGENTS.md` 状态说明（真机结论统一为：独立资源动作 PASS；完整 `autonomous_day` NOT_RUN/HOLD）。
- **构建产物（保留未重建）**：`.tmp/automation-v2-build/MuMu.Automation.dll`（v2 旧）、`.tmp/automation-v3-build/MuMu.Automation.dll`（`66a1b1a5…8513d6`，即设备上 v4 沿用版本）；Mod 2.1.0 是最终控制层构建。v4 是纯主机 Python，无新 DLL。
- **v4 真机证据**：
  - `.tmp/automation-v4-evidence/mumu/pre/`：原始 Saves 10/30 Mods 文件备份与哈希。
  - `probe-paused-state.json`、`exploration/`：成功暂停的专用会话原始状态/只读返回（初始 state、locations、farm、npcs、objects、perimeter tiles、网格、农场状态）。
  - `standalone/`：新资源变体独立验收的原始 result 摘要、命令 id、inline/settled state、库存前后。
  - `live-day-01-loader*.txt`、`live-day-01/`、`probe-load-console*.txt`、`probe-load-attempts.json`：加载 FAIL/HOLD 原始日志与尝试。
  - `post-save-sha256.txt`：最终设备 Saves 10 文件 SHA-256；与 `pre/device-saves-pre-sha256.txt` 逐行一致。设备 `.v4-quarantine/` 保留本次新建的两个专用测试副本（一个文件名不匹配而无法加载的副本、一个文件名修正后的等哈希副本）供审计，未删除原任何存档。最终原 Saves 目录只有原始10文件。
  - `.tmp/automation-v4-evidence/final-*.log`：最终真实主机测试原始输出；`audit/` 保留开工基线 git/patch/哈希与迭代日志。
- **既有证据**：`.tmp/automation-v2-evidence/`、`.tmp/automation-v3-evidence/` 未修改；v2/v3 报告与 v3 `agent-live-05` 原始 JSON 保留可追溯。

## 8. 最终回归、哈希与清理

最终真实执行（全部退出码0）：

| 命令/套件 | 最终计数 | 日志（`.tmp/automation-v4-evidence/`） |
| --- | --- | --- |
| `test_stardew_agent_v4.py` | **25/25 PASS**（7.540s） | `final-agent-v4-tests.log` |
| `test_stardew_agent.py`（v3 兼容） | **34/34 PASS**（2.219s） | `final-agent-v3-tests.log` |
| `test_mumu_control.py` | **28/28 PASS** | `final-mumu-control.log` |
| `test_ci_offline.py` | **13/13 PASS** | `final-ci-offline.log` |
| `AutomationTests.dll`（既有 Release 二进制） | **165/165 PASS** | `final-automation-host.log` |
| `privacy-scan.py` | **RESULT: OK** | `final-privacy-scan.log` |
| `python -m py_compile` all agent/launcher modules | **PASS** | 最终复核命令 |
| `git diff --check` | 0 whitespace errors（仅 CRLF 提示） | 最终复核命令 |
| MuMu v4 full live | **NOT_RUN / HOLD** | §5.3 原始加载失败日志；不得写 PASS |

清理仅用移动，不直接删除：

- 开发期 probe/loader 临时 `.py` 脚本、调试目录/日志（`audit/debug-*`）及 `Tools/**/__pycache__` 在最终验证后移动到 `.tmp/clean/automation-v4/`（对应 `probe-scripts/`、`audit-debug/`、`pycache-*`）。
- 保留所有源码、配置、最终构建、原始真机证据/存档备份/SHA-256 与最终测试日志；未触碰 `final/`、`.git`、原用户存档。未 commit/push，v4 远端 CI = NOT_RUN。
