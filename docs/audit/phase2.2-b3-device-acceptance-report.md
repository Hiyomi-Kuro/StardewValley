# Phase 2.2-B3：D3 MuMu 设备运行验收报告（暂停检查点）

| 项 | 值 |
| --- | --- |
| 日期 | 2026-12-25（+08:00） |
| 阶段状态 | **PARTIAL / PAUSED — HOLD**；S1–S3 已实跑，S4–S7 未完成 |
| 设备 | MuMu 虚拟机 `V2309A` / Android 12 / API 32 / `x86_64` + `libnb.so` 翻译 |
| 固定候选 | D3，APK SHA-256 `9103A0F1…74AD5`；未重建、未改代码 |
| 证据级别 | `DEVICE_RUNTIME` 仅限本 MuMu 翻译环境，不能外推 V1963A/ARM64 物理机或其他 Android 版本 |
| 最终门禁 | **不具备进入 Phase 2.2-C 的条件；`PHASE_2.2-B3 = HOLD`** |

> 本报告是实际运行后的**暂停检查点**，不是完整验收通过报告。用户随后要求暂停任务并清理垃圾，
> 因此没有继续 S4/S5，也没有把未运行项目写成 PASS。主机静态预检详见
> [B3 预检报告](phase2.2-b3-preflight-report.md)。

---

## A. 测试设备

| 项 | 实测 |
| --- | --- |
| 设备 | MuMu 实例 index 0，`start_finished`；型号 `V2309A` / `PD2309`，厂商 vivo |
| Android | 12 / API 32 / build incremental `2721` / `user` / `ro.debuggable=0` |
| ABI | 主 ABI `x86_64`；ABI 列表包含 `arm64-v8a`；native bridge `libnb.so`，exec=1 |
| 设备类 | `EMULATOR-TRANSLATED`；不是 Phase 1.2 的 V1963A / Android 10 / API 29 / arm64-v8a 物理机 |
| serial | 脱敏 `127.0.0.1:16***`；所有设备命令显式 `-s`，原始值只在 gitignored 原始证据 |
| 游戏版本 | `com.chucklefish.stardewvalley` / versionCode 239 / versionName 1.6.15.0 |
| 安装包签名 | 候选 signer `858ef62d7bb63bfea0cf2868e3548ce92d72669b43728330e34ba6afecfae5ff`；apksigner 验证 PASS |
| D3 APK | `9103a0f141c41c15c1855642ba03d6383d89d1bfc053c094ac2eb02203574ad5` / 389,565,596 B |

固定 D3 的身份与主机预检保持不变：解出 `StardewValley.dll` 为 9,265,152 B /
`99c17cbd40fd744a43dbe0640619efa2d61835479a50e34c68331a435ba90ab2` / MVID
`e500eebe-2598-421b-ad6f-6577cfe953a2`；读取器为 25,600 B /
`3c2fe5c228b4a4fd8f5215cc6bdd14dfed087c51b603b185052fa1d425b31c8e`。
本轮没有重建 APK、修改目标程序集或新增产品代码。

---

## B. 安装、备份与读取器部署

### B.1 空基线备份

安装前确认查询时游戏未安装、进程未运行；项目外备份只保存了“空”的事实：

- 路径：`%USERPROFILE%\Documents\StardewValley-TestBackups\MuMu-V2309A\20261225-215930\`。
- `Saves`、`Mods`、`.mods-deploy` 以及父目录均不存在；`file_count=0`、`total_bytes=0`。
- `validate-test-backup.py --root <backup>` 退出 0、`RESULT: OK`；这是空基线校验，不是用户数据备份。
- 无已装 APK，故 `installed-before.apk` 合法缺席，没有伪造回退镜像；签名信息记录为未安装/不可比较。
- 原始证据：[MANIFEST.json](../../.tmp/phase2.2-b3/02-backup/MANIFEST.json)、
  [backup-verification.json](../../.tmp/phase2.2-b3/02-backup/backup-verification.json)。

### B.2 D3 首次安装

获得用户 `/mumu 允许你在 MuMu 虚拟机测试` 授权后，用
`Tools/deploy-apk-safe.ps1 -Serial <serial> -ApkPath <fixed-D3> -InstallApproved` 安装。
该脚本的 gate 是 **FIRST INSTALL**（不是同签名原位替换）；脚本最终打印的通用
“INSTALLED (same-signature replace …)”措辞不代表旧包存在，实际结果以 `installed: no` 和首次安装门禁为准。

- 安装退出 0，`Performing Streamed Install / Success`；安装后设备只有一个 `base.apk`。
- 设备端普通 shell `sha256sum` 重新计算为 `9103a0f1…74ad5`，与固定 D3 完全一致。
- 未执行 `adb uninstall`、`pm clear`、Root、数据清除或历史破坏式部署脚本。
- 证据：[installed-d3.json](../../.tmp/phase2.2-b3/03-install/installed-d3.json)、
  [device-apk-hash.txt](../../.tmp/phase2.2-b3/03-install/device-apk-hash.txt)、
  [install-d3.log](../../.tmp/phase2.2-b3/03-install/install-d3.log)。

### B.3 schema 2 读取器部署：记录一次明确偏离

实际 B2 构建输出（未重建 D3 候选）暂存后为 3 个 ADD、无覆盖、无冲突：

| 相对路径 | 字节 | SHA-256 |
| --- | ---: | --- |
| `ModFramework.Runtime.dll` | 130,560 | `ac1800a351802a2c0d3a8342d34ee0e48b24d8c17763e01a4d2a503c806a5d55` |
| `Phase22.Diagnostics/manifest.json` | 574 | `a35279ab61af5a4c1c7012fa106a2f2245e4164e63055d997f24aa5ce12e1eb0` |
| `Phase22.Diagnostics/Phase22.Diagnostics.dll` | 25,600 | `3c2fe5c228b4a4fd8f5215cc6bdd14dfed087c51b603b185052fa1d425b31c8e` |

1. `deploy-mods-safe.ps1 -Action inspect` 和 `-Action plan` 只读通过：3 files / 156,734 B / 全 ADD。
2. 规定的 `-Action deploy … -Apply` **未写入**，以退出 2 返回
   `blocked / unverified-android-storage / Android 11+ has no project evidence; writes are fail-closed`。
3. 在用户明确允许该 MuMu 继续测试后，为取得实际 DEVICE_RUNTIME 证据，采用**仅本一次性测试 VM 的
   MANUAL_NONROOT_ADD_ONLY_DEV_FALLBACK**：普通 adb shell `uid=2000(shell)`，无 `su`、无 Root，
   只创建原不存在的 `Mods` 目标，三文件逐一 push 后重算设备 SHA-256，3/3 与 B2 构建字节相同。
4. 没有生成 `deploy-mods-safe` 事务，故 **txid / 设备事务 journal 不存在**；[deploy-journal.json](../../.tmp/phase2.2-b3/03-install/deploy-journal.json)
   明确是手工操作记录，不冒充安全工具 journal。首次手工辅助调用仅推入 Runtime 后因本地 `stat` 引号错误中止；
   恢复时只对同一字节重新校验并补齐其余两个 ADD，没有覆盖不同内容。
5. 该偏离仅适用于已获授权的一次性 MuMu 测试，不等同于 Android 11+ 部署支持验收，也不应推广为生产流程。

证据：[mods-deploy.json](../../.tmp/phase2.2-b3/03-install/mods-deploy.json)、
[mods-plan.json](../../.tmp/phase2.2-b3/03-install/mods-plan.json)、
[mods-deploy-safe.json](../../.tmp/phase2.2-b3/03-install/mods-deploy-safe.json)。

### B.4 读取器与 Loader 初始化

首次部署后启动的真实 Loader 报告：[S1 loader-report.txt](../../.tmp/phase2.2-b3/04-S1/loader-report.txt)
记录 `mods-discovered=1`、`mods-initialized=1`、`mods-failed=0`、`events=ready`、
`initialized=Phase22.Diagnostics`、`assembly-snapshot=…3c2fe5c2…`、
`event-session=1`、`event-subscriptions=1`、`event-loader-thread-id=1`。
读取器成功绑定目标桥并写出 schema 2；无 `bridgeRefusals`、无绑定/读取异常。

---

## C. S1–S7 实测结果

每场景独立 app 进程、独立主机证据目录、独立 trace。S2/S3 使用显式
`am start -S -W -n …/.MainActivity` 冷启动（MuMu 上 monkey 偶发停在启动画面）；
所有场景均先归档并校验上一场景，才进入下一场景。

### S1：标题界面空跑 — **PASS**

- 新进程进入标题并保持 ≥30 s；从渲染标题截图计时到最终采集约 35 s；未点击存档或进入新游戏。
- Trace：145 B，SHA-256 `cf14d58c4944bf52f689bb55f2019cf662e5e1b1ef33ee412015d4a04d8ac5e4`。
- Header：schema 2、`mainTid=1`、`loaderTid=1`、`firstTickTid=1`，attempts/accepted 均 0。
- Records **0**；最终 H：ticks 4800，全部错误/丢失/耗尽/未知计数 0。
- 校验器 **PASS**，0 fail / 0 warning。
- 证据：[raw trace](../../.tmp/phase2.2-b3/04-S1/phase22-trace.txt)、
  [validation.json](../../.tmp/phase2.2-b3/04-S1/validation.json)、
  [logcat](../../.tmp/phase2.2-b3/04-S1/logcat.txt)。

### S2：普通存档读取 — **PASS**

- 独立进程经标题 LOAD 菜单选择本 VM 上新建的唯一专用测试存档；等待进入世界并仅观察。
- Trace：35,750 B，SHA-256 `ab94bb65a35760894195d20a3de6945bc5fc5dc4aaa697190e3d2c78cf8d540c`；
  schema 2，**774 records**，seq 连续校验通过。
- 关键记录：`AttemptCreated=1`（attempt 1 / identity 1 / epoch 1）、
  `EntryMatchesPending=1`（entry seq 626，非拥有观察）、
  `InProgress=768`、`CompletionAccepted=1`（seq 772、attempt 1、identity 1、epoch 1、
  tid 1 = mainTid、mode 3、moved 1、loaded 1、state COMPLETED）。
- `DuplicateCompletion=0`、`ForeignAttempt=0`、`IdentityMismatch`/`EntryIdentityMismatch=0`、
  `IdentityExhausted=0`。创建记录对应 REGISTERED，状态机实际推进为
  `REGISTERED → ADVANCING → COMPLETED`；没有独立持久化瞬态 CREATED 行。
- 最终 H：ticks 10800、attempts 1、accepted 1、identityCount 1；dropped、logDropped、
  identityExhausted、readErrors、writeErrors、bridgeRefusals、recordFaults、
  duplicateCreations、wrongThreadAdvances、staleAdvances、failedAttempts、
  unknownTransitions **全部 0**。
- **世界快照**：`W|after_completion|772|1|3|1|1|1|1|0|1|1|1`；
  即 seq=772 对应 CompletionAccepted、attempt=1、mode=3、loaded=1、playerPresent=1、
  locationPresent=1、year=1、season=0、day=1、mainTid=1、currentTid=1，全部字段合法。
  `after_day` 均引用同一完成 seq/attempt，亦合法；`CompletionAccepted` 不是单独的世界可读证明，
  但本场景有真实下一 Tick 世界字段正证据。
- 校验器 **PASS**，0 fail / 0 warning。证据：[raw trace](../../.tmp/phase2.2-b3/04-S2/phase22-trace.txt)、
  [validation.json](../../.tmp/phase2.2-b3/04-S2/validation.json)、
  [world-snapshot.json](../../.tmp/phase2.2-b3/04-S2/world-snapshot.json)、
  [logcat](../../.tmp/phase2.2-b3/04-S2/logcat.txt)。

### S3：普通跨日 — **PASS（含快照语义边界）**

- 独立进程重新读取同一专用测试存档，进入世界；通过正常游戏 UI 点击床并确认
  “Go to sleep for the night? Yes”。画面从第一日变为第二日，等待新日世界初始化后采集。
- Trace：41,328 B，SHA-256 `a1a45ca2c8db3187235703e707e95d4716fc03a260f5accbbb69831da49599b7`；
  schema 2，**895 records**，seq 连续校验通过。
- `AttemptCreated=1`、`EntryMatchesPending=1`、`InProgress=888`、
  `CompletionAccepted=1`（attempt 1 / identity 1 / epoch 1 / tid 1 / mode 3 / moved 1 / loaded 1）；
  `DayEdgeAfterCompletion=2`：seq 893 为读档后日初始化，seq 894 为实际睡到第二天的跨日边。
- 跨日没有新增 AttemptCreated 或第二次 CompletionAccepted；completed 尝试保持终态。
- 最终 H：ticks 31200、attempts 1、accepted 1、identityCount 1；全部错误/丢失/耗尽/未知计数 0。
- W：`after_completion` 与 `after_day` 均引用完成 seq=892、attempt=1、mode3/loaded1、
  playerPresent=1、locationPresent=1、year=1、season=0、day=1、mainTid=1、currentTid=1，合法。
  **边界**：schema 的 W 只携带触发它的 completion seq，没有独立 day-edge seq 字段；读取器在
  第一个 DayEdge 后的下一 Tick 写一次 `after_day`，所以该 W 反映读档后的日初始化，并非第二个
  跨日边的日期快照。跨日本身由第二条 `DayEdgeAfterCompletion`（seq 894）与真实游戏画面共同证明。
- 校验器 **PASS**，0 fail / 0 warning。证据：[raw trace](../../.tmp/phase2.2-b3/04-S3/phase22-trace.txt)、
  [validation.json](../../.tmp/phase2.2-b3/04-S3/validation.json)、
  [logcat](../../.tmp/phase2.2-b3/04-S3/logcat.txt)。

### S4–S7 — **未完成 / NOT_RUN**

| 场景 | 状态 | 原因与边界 |
| --- | --- | --- |
| S4 返回标题 | **NOT_RUN** | 用户暂停前尚未开始有效 S4 采集；没有 S4 trace/validation，不推断 Reset 行为。 |
| S5 同档重读 | **NOT_RUN** | 未在新进程完成第二次普通读取；尚无 2 个独立 attempt/identity 的真机证据。 |
| S6 取消加载 | **NOT_RUN** | 未验证存在安全、可重复的正常 UI 取消路径；未用杀进程/删档模拟取消。 |
| S7 Mode 7 | **NOT_RUN** | 未执行专门观察；已知仪器盲区仍在，若未来无 Advance 只能 INCONCLUSIVE，当前不提前宣称结果。 |

另：S2/S3 的 ResetBegan/ResetCompleted 是启动加载流程内观察到的重置生命周期，不等于 S4 的
“完成读取后由用户返回标题”验证。

---

## D. MonoVM 与诊断运行时结果

### D.1 已证实的正向事实

- **新增 Monitor 逻辑实际在 MonoVM 翻译环境运行**：目标桥串行写与读取器 Tick 排空在 S1–S3 持续工作，
  未出现 TypeLoadException、MissingMethodException、MethodAccessException、Monitor 异常、
  bridgeRefusals 或 recordFaults。D3 没有再次触发 D1 的 Interlocked 类型加载崩溃。
- 普通读档只产生 1 次本地枚举器 identity 绑定（identity 1）与 1 次接受完成；完成在游戏主线程
  `tid=mainTid=1`，同 epoch；W 的 `currentTid=1`。Entry 的异步入口观察出现于不同线程（S3 tid=10），
  但完成归属来自推进点局部枚举器，不来自该非拥有型观察。
- `GETPROP`/界面/进程证据表明 D3 已真实启动到标题并读取真实存档进入世界；不是主机合成或仅静态。
- S1–S3 最终心跳的 `dropped`、`identityExhausted`、`readErrors`、`writeErrors`、
  `bridgeRefusals`、`logDropped`、`recordFaults`、`duplicateCreations`、`wrongThreadAdvances`、
  `staleAdvances`、`failedAttempts`、`unknownTransitions` 均为 0，无未解释错误计数。
- 对目标游戏进程的 logcat 未发现 `FATAL EXCEPTION`、`Fatal signal`、ANR、类型/方法加载异常或
  `System.Threading.Monitor` 运行时异常。Android 系统其他 PID 的无关日志不计入目标结论。

### D.2 重大发现：启用读取器时新建存档卡死

这是不能忽略的诊断可靠性问题，导致本轮结论继续保持 HOLD：

1. 在 S1 之后用正常游戏 UI 完成新建角色/农场流程（专用空 VM），点击确认后游戏停在
   `Saving…`。logcat 于 22:11:13 显示 `DOTNET : Save in Progress` 后不再推进；约 4 分钟
   主进程与 .NET 线程全部 sleeping、CPU 约 0%、`Saves` 无输出文件。
2. 此时 schema 2 轨迹只有预期的 `NewGameEntry|NotLoadAttempt`（attempts=0、accepted=0），
   H ticks 停在 14632；无 CompletionAccepted、无虚假身份归属，但游戏未完成保存。
3. 保留现场后强制结束该**新建测试档的 setup 进程**；只把本轮新增的
   `Mods/Phase22.Diagnostics` 目录暂时移到应用外部 files 根下禁用，Reading 端 Loader 报告
   `mods-discovered=0`、`events=ready`、`event-subscriptions=0`。同一 D3 APK、同 VM 再走相同正常 UI，
   约 40 秒内完成保存并进入可操作农场，CPU 有正常活动，产生唯一测试存档的 2 个初始文件。
4. 再把读取器目录原位恢复，3 个部署文件 SHA-256 重新匹配；随后新进程 S2/S3 普通读档均通过。
5. 该对照强烈表明读取器/诊断运行会扰动新建存档流程，但尚未做重复第二用例/底层堆栈定位，
   不能断言具体是哪个 Tick/锁/IO/反射调用导致；同时新游戏 `generateNewFarm` 本就是 D3 已知
   UNKNOWN/未归属边界。诊断代码未修改，问题未修复。

### D.3 环境与性能边界

- MuMu 该翻译环境启动/加载存在明显波动：少数 monkey 启动停在启动画面，显式冷启动可恢复；
  S3 加载中途在读数 accepted=0 时按用户提示双击后继续并完成。期间保留的最终 schema 2 轨迹连续、
  无丢事件，但这些现象说明不能把本环境当作低端机性能或稳定启动基准。
- 没有可信 FPS、延迟、CPU 时间百分比或内存增长基准；长会话/10 分钟性能观察 **NOT_RUN**。
  Tick 计数仅作心跳/活性字段，不换算成帧率。
- 单次 S2/S3 完成过程中未观测异常计数器或进程崩溃；不据此宣称长时间/所有路径可靠。

---

## E. 存档安全与暂停时设备状态

- 安装前外部数据全空；测试存档由本轮正常 UI 新建，是 VM 上唯一存档根，无其他玩家存档可被修改。
- 创建后测试存档为 2 个普通文件（仅保存元数据/聚合哈希，不解析存档内容）。
  S2 仅读取并进入世界，停机后 2 文件聚合哈希与创建后基线相同，未发生写入。
- S3 正常跨日保存后仍为同一测试存档根，文件数变为 4，聚合哈希按预期改变；
  未出现第二个存档根，没有删除/覆盖其它存档。
- 暂停时重新查询：MuMu 游戏进程已停止（`pidof` 退出 1、空），设备仍安装固定 D3（base APK
  SHA-256 匹配），读取器 3 个文件仍在且哈希匹配；没有卸载、`pm clear`、Root 或自动回退。
  保留失败/暂停现场供恢复；未修改 D3，也未创建新候选。

---

## F. 结论与恢复建议

### F.1 当前门禁

| 门禁 | 状态 |
| --- | --- |
| D3 固定身份、静态反验、主机测试 | PASS |
| 安装字节/版本、Loader、schema 2 读取器初始化 | PASS |
| S1 / S2 / S3 | **PASS / PASS / PASS** |
| S4 / S5 | **NOT_RUN**，因此进入 C 的必要条件不成立 |
| S6 / S7 | **NOT_RUN**；S7 的已知盲区没有因本轮而消失 |
| 诊断系统不破坏游戏 | **HOLD**：新建存档卡死对照待定位，尚未修复/复现确认 |
| Phase 2.2-C | **HOLD，不得实现或公开事件 API** |

### F.2 恢复时最小步骤

1. 保留当前 D3/VM/证据；若要重新开始 S4，先确认进程独立且 trace 为新进程文件，不混用 S3 记录。
2. 完成 S4（读取成功后正常返回标题并检查 Reset 不误完成）、S5（同档两个独立 attempt/identity 与两次完成）。
   随后仅按安全可重复的 UI 判定 S6；S7 单独记录盲区，不伪造 Advance。
3. 若要继续推进 Phase 2.2-B3，必须优先评估“启用读取器时新建存档卡死”的最小修复或明确证据边界；
   该修复会产生新候选身份，不得覆盖固定 D3 或将本报告改成新候选通过。
4. 即使 S4/S5 后续通过，当前证据仅覆盖 MuMu `V2309A`/Android 12/API 32/x86_64 翻译环境，
   不等同于 V1963A ARM64 物理机、其他 Android 版本或所有存档路径。

### F.3 核心问题当前答案

1. D3 是否在 MonoVM 上运行？**是**，在 MuMu 翻译环境真实安装、启动、读档并采样；
   Loader/读取器 Monitor 路径实际执行且有正证据。
2. S2 身份归属是否解决？**普通读档在本环境通过**：同一 identity/epoch、本地推进点完成、
   主线程、唯一完成、W 合法；Entry 仍只是非拥有观察。
3. 同档重载是否可靠区分？**尚无真机结论**，S5 NOT_RUN；只有 S2/S3 各自单次读取通过。
4. Reset 是否产生错误完成？**尚无完成加载后回标题的 S4 证据**；仅读档前/后日初始化观察通过。
5. 世界快照是否证明可读？S2/S3 的 `after_completion` 有 player/location/日期/TID 正证据；S3 的
   `after_day` 只对应首次日边，不能代替第二次跨日快照。
6. 是否足以开始正式事件契约设计？**不足**：S4/S5 未测，且诊断系统在新建测试档出现未解决的卡死风险。
