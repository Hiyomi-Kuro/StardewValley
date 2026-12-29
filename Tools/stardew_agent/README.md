# Stardew Host Agent v4

独立主机端 Python Agent 层，建立在 `Tools/mumu_control.py` + `Mod/MuMu.Automation` 2.1.0
（protocol `mumu-automation/2`，29 supported / 9 UNSUPPORTED）之上。v4 **没有改 Mod、IPC、协议或动作集**；
Agent 只读结构化状态/能力表，经既有 JSON IPC 动作闭环工作。无截图、OCR、坐标点击、模拟触摸或作弊 setter。

## 版本与兼容

- `AGENT_VERSION = "4.0.0"`；新增 `autonomous_day` / `long_term` 任务模式。
- 原 `--task farm_daily` 保留 v3 行为与回归测试，便于对照；它仍可使用 `--work-x/--work-y`。
- v4 自主任务不使用 `--work-x/--work-y`：不预设田块、资源、NPC、出口或路线。

## 运行

```powershell
$adb = 'D:\Program Files\MuMuPlayer\nx_main\adb.exe'
$serial = '127.0.0.1:16384'

# 只读检查结构化状态（游戏须已运行并加载）
python Tools/mumu_agent.py --adb $adb --serial $serial inspect

# v4：游戏已在可操作世界时运行自主经营循环（下面是预算，不是坐标或动作脚本）
python Tools/mumu_agent.py --adb $adb --serial $serial run `
    --task autonomous_day --till 3 --water 3 --max-resource 3 `
    --map-probe-budget 12 --scan-radius 8 --max-steps 100 --timeout 60 `
    --max-replans 20 --min-stamina-reserve 8 --work-end 18:00 `
    --memory .tmp\agent-runs\day-01\memory.json `
    --report-dir .tmp\agent-runs\day-01

# 旧的 v3 固定目标回归路径（仍可用，但 v4 自主验收不使用工作坐标）
python Tools/mumu_agent.py --adb $adb --serial $serial run `
    --task farm_daily --clear-litter 0 --till 1 --water 1 --work-x 70 --work-y 21 `
    --report-dir .tmp\agent-runs\farm-daily-v3
```

`python -m Tools.stardew_agent ...` 与 `python Tools/mumu_agent.py ...` 等价。
退出码：0 `COMPLETED`、3 `PARTIAL`（真实状态未满足全部预算，显式 deferred/NOT_RUN）、4 `TIMEOUT` 或 Tick 停滞、
5 进程失联、1 `FAILED/INTERRUPTED`、2 参数/读状态错误。

`--load-save` 仍只是可选的宿主导入辅助，**`SaveGame.Load` 在 MuMu 上仍是 HOLD、不稳定**；只能对已备份的专用测试存档使用。
测试过程中宿主可调用既有 `pause_time`/`resume_time` 做掉电/ auto-save 安全保护；它们不在 Agent 的自主动作白名单中，
不会被任务规划器调用，也不能用来伪造游戏日结束。

## v4 任务参数

| 参数 | 含义 |
| --- | --- |
| `--task autonomous_day\|long_term` | 启用 v4 动态任务系统（`long_term` 目前同一动态循环，并输出六个长期目标进度）。 |
| `--till N` / `--water N` | 本次希望由真实状态验证的新耕/浇水次数。 |
| `--max-resource N` | 希望清除的已验证农场杂物数（Twig/Stone/Weeds；工具变体须在验收登记表中）。 |
| `--map-probe-budget N` | 边界只读探测预算；用于发现出口/建筑开口。 |
| `--max-exploration-transitions N` | 观察到 N 次真实跨地图切换后停止额外可选边界探索，默认 1。 |
| `--explore-beyond-farm` | 已在 Farm 时仍继续探测地图边界（默认只在非目标地点需要离开时进行）。 |
| `--min-stamina-reserve` | 体力保留线；预计消耗会跌破该线的任务直接 blocked，不发出工具动作。 |
| `--work-end HH:MM` | 游戏内工作时间截止（也接受午夜后分钟数），默认 18:00；到点不再开始新工作。 |
| `--max-npc-greetings` | 当前地点可社交 NPC 的问候预算。 |
| `--memory PATH` | 跨运行持久化的长期记忆 JSON；未给时只在本次报告中输出。 |
| `--verification-registry PATH` | 可选覆盖动作验收登记；`synthetic_only` 变体在真机模式下永不可调度。 |
| `--scan-radius/--max-steps/--timeout/--max-replans/--command-retries` | 扫描/步数/墙钟/重规划/同 id 传输重试预算。 |
| `--allow-process-recovery` | Tick 停滞/进程失联时显式 force-stop/relaunch；在途动作保持 uncertain，任务 INTERRUPTED，绝不重放副作用。 |

## 模块

| 文件 | 职责 |
| --- | --- |
| `models.py` / `observer.py` | 校验 protocol/schema、解析真实快照与 capabilities；宽松读取缺失字段但不把缺失当成不存在。 |
| `world_model.py` | **v4 WorldModel**：每个可变事实带 `Provenance(sessionId,location,snapshotVersion,tick,source)`；地点/地图/可达区域、格子属性与占用、NPC/友谊、建筑/动物、资源、作物、背包/工具、时间、探索位置、不可达/失败目标。区分 `unknown/known/stale/unreachable`；支持增量合并、截断查询、完整查询才撤销缺席、会话切换重置。 |
| `tasks.py` | 统一 `Task`/`TaskBoard`：ID/目标/前置条件/目标实体/所需物品/预计体力/时间成本/优先级/收益/紧急度/成功判定/失败原因/恢复策略/依赖/评分拆解/解释。 |
| `long_term.py` | `LongTermPlanner` 六个长期目标及短期任务分解；`LongTermMemory` 持久化并严格分开 **facts / inferences / unverified**，跨 session 旧事实标 stale。 |
| `verification.py` | 真机动作验收登记表；capabilities supported 只是必要条件，精确变体（如 `use_tool:axe_twig`）须有真实证据才可进入自主计划。 |
| `autonomous.py` | `DynamicTaskPlanner`：每周期从真实快照/WorldModel 重新发现任务、检查前置/依赖/资源/背包/时间/体力/路径候选，评分并解释，选最高分；输出多任务排序、替代项、blocked/NOT_RUN。 |
| `planner.py` | v3 `farm_daily` 保留；`TaskPlanner.plan_next` 对 v4 委托动态规划器；`GoalProgress/PlanDecision` 向后兼容扩展。 |
| `executor.py` / `verifier.py` / `recovery.py` | 既有安全执行/真实验证/有限恢复扩展：动作白名单、同 id 传输重试、真假 OK 校验、失败目标黑名单、菜单/对话关闭、不确定命令不重放。 |
| `controller.py` | `AgentController`：v4 上下文读取（get_locations/get_farm/get_npcs）、世界刷新、动态计划执行/证据回读/重规划/恢复/长时记忆落盘/报告；v3 路径仍保留。 |
| `cli.py` / `__main__.py` | 命令行、报告目录、可选 safe load-save bootstrap。 |

## v4 自主决策摘要

1. **发现**：地图边界只通过 `get_tile` 只读探测寻找 passable 开口；门内站位与外步均由观察得到，不读固定坐标脚本。
2. **农田**：`passable=true` **不等于可耕**。只有 `get_tile` 干净候选 + 对目标格半径 0 的 `get_objects(terrain=true)` 完整查询证明无隐藏 Litter/terrain 后才提出 Hoe 假设；真正成功必须有动作后 `get_tile.terrainFeature.kind=HoeDirt`。`ok=true` 但未生成 HoeDirt 会扣体力后判 FAIL，永久拉黑该格并换下一候选。
3. **顺序与动态调整**：当前不预先写死“耕地→浇水→采集”。分数由基础优先级 + 长期目标加权 + 收益 + 紧急度 − 距离/时间罚分组成；每个计划步骤记录完整算式、候选替代项和理由。每次动作后重新观察并重新生成任务板。
4. **资源**：从真实 objects/terrain 识别 Twig/Stone/Weeds/Tree/Grass 等；只调度验收登记中真机通过的 `Axe→Twig`、`Pickaxe→Stone`、`Axe→Weeds`。其余（砍树、割草、Forage/容器等）记录 NOT_RUN/未验证，不赌动作。
5. **路径**：站位优先正交相邻且不占用 Litter/terrain；`NO_PATH` 只拉黑失败站位，再选其它站位，不重放副作用；对在途 Tick stall/进程失联绝不重放。
6. **体力/水/背包/时间**：工具动作前要求工具存在、水壶有水、预计体力消耗后仍 ≥ reserve、背包有空位或可堆叠；资源不足或傍晚到点时保留 PARTIAL/NOT_RUN，不伪造完成。
7. **NPC/地图**：当前地点 `get_npcs`/characters 读取 NPC、友谊；已验证的 `talk` 可问候，对话弹窗用真实 `close_menu` 清理。选项/推进动作仍为 NOT_RUN，不自动选择未验收选项。观察到的地图切换组成持久探索记录/连接；未观察出口不猜测。
8. **长期目标**：农场发展、资源积累、工具升级准备、作物生产、地图探索、NPC 关系；根据实际游戏状态更新进度、阻塞原因与加权。工具升级因 `craft/shop` UNSUPPORTED 显式 blocked；无种子/未验收作物动作也明确 blocked/NOT_RUN。

## 报告文件

`--report-dir` 下：

- `report.json`：v4 含 `taskBoard`（当周期所有任务/替代项/状态/blocked 原因）、`taskHistory`（每步真实结果）、`longTermGoals`、`notRun`、`worldSummary`、`memorySummary`、`lastDecision` 及逐步 `decision/action/args/commandId/result/stateBefore/stateAfter/stateDiff/verification/recovery`。
- `task-board.json`、`long-term-goals.json`、`world-model.json`：最终快照视图。
- `long-term-memory.json`：若本次有持久记忆/导出，事实、推断、未验证三分区。
- `initial-state.json` / `final-state.json`：完整原始 schema-2 状态（来自 Mod IPC）。
- `raw-results.jsonl`：每个动作/证据查询的完整原始 result JSON（含 command id、inline state）。
- `raw-probes.jsonl`、`execution-log.jsonl`：世界/证据探测与展开时间线。
- 若使用 `--load-save`，另有 `load-save.json`、`launch-before-load.json`。

## 测试

```powershell
python Tools\tests\test_stardew_agent.py       # v3 兼容回归
python Tools\tests\test_stardew_agent_v4.py    # v4 WorldModel/动态规划/多任务/失败/资源/长期记忆
python Tools\tests\test_mumu_control.py
```

`test_stardew_agent_v4.py` 使用纯 Python 结构化模拟器，无设备/存档访问；明确区分 synthetic-only 证据与真机真实验收。
MuMu 实跑记录、原始 JSON/命令 id/状态变化、存档前后 SHA-256 以及未跑/未支持项见 [`docs/audit/automation-v4-report.md`](../../docs/audit/automation-v4-report.md)
与 [`docs/architecture/automation-agent-v4.md`](../../docs/architecture/automation-agent-v4.md)。
