# Phase 2.2-B3 主机审计与只读预检报告

| 项 | 值 |
| --- | --- |
| 日期 | 2026-12-25（+08:00） |
| 阶段 | Phase 2.2-B3：D3 真机生命周期验收与 MonoVM 运行时可靠性验证 |
| 报告范围 | **仅 Git/文档审计、D3 静态身份复核、主机测试**；不含设备运行证据 |
| 分支 / 开工 HEAD / `origin/main` | `main` / `105fd14149c046860a193c4fe05a72d45f4a40b8` / 同一 SHA |
| 工作区 | 开工 `git status --short --branch` 仅 `## main...origin/main`；无未暂存、无已暂存、无未跟踪改动，`git diff --check` 退出 0 |
| 证据等级 | `CURRENT_STATIC`、`FINAL_APK`、`HOST_MODEL`、`SYNTHETIC_EXEC`；**`DEVICE_RUNTIME = NOT_RUN`** |
| 本报告判定 | 主机/静态预检 **PASS**；D3 真机验收 **HOLD / NOT_RUN**，不是 PASS |
| 代码修改 | 无。未修改产品源码、公开 API、Loader、Bootstrap、GameAssembly、Gradle 构建或存档；未 commit/push |

> 本报告只记录静态与主机证据。设备只读预检另存于
> [device-preflight.json](../../.tmp/phase2.2-b3/01-preflight/device-preflight.json) 与
> [device-preflight.md](../../.tmp/phase2.2-b3/01-preflight/device-preflight.md)；
> 在获得后续设备写入明确批准之前，不安装 D3、不停止游戏、不部署读取器、不启动游戏、不创建或读写存档。
>
> **后续进展**：用户随后授权在 MuMu 虚拟机测试；实际设备运行、安装与 S1–S3 结果见
> [B3 设备验收暂停检查点](phase2.2-b3-device-acceptance-report.md)。本文件保留为当时的主机/静态预检记录，
> 其中 `DEVICE_RUNTIME = NOT_RUN` 是预检时点状态，不是最终运行结论。

---

## 1. 开工 Git 审计

本轮在目标工程根目录执行题目要求的只读 Git 命令，并把命令、输出与退出码保存到
[git-status.txt](../../.tmp/phase2.2-b3/00-baseline/git-status.txt)。

| 查询 | 实际结果 |
| --- | --- |
| `git status --short --branch` | `## main...origin/main`；无文件行 |
| `git rev-parse HEAD` | `105fd14149c046860a193c4fe05a72d45f4a40b8` |
| `git rev-parse origin/main` | 同上，无本地/远端引用差异 |
| `git branch --show-current` | `main` |
| `git log -5 --oneline --decorate` | `105fd14`（HEAD → main, origin/main, origin/HEAD）、`2024649`、`7453b1b`、`4534fc9`、`ce4c432` |
| `git diff --stat` / `git diff --cached --stat` | 空；无已暂存或未暂存改动 |
| `git diff --check` | 无输出，退出码 0 |
| 未跟踪 | `git ls-files --others --exclude-standard` 空；忽略目录（`.tmp/`、`.work/`、构建输出、本地 `AGENTS.md`）不属于用户未提交的源码修改 |

**历史归属**：B2 源码与报告已经进入当前提交 `105fd14`（提交说明日期 `2026-12-25 01:00:00`），
其父提交为 `2024649`。因此 B2 报告中的“开工 HEAD `2024649`、改动未提交”是 B2 当时的事实，
本轮无需也不得改写它。当前工作区没有用户未提交源码修改，本地与 `origin/main` 引用一致。
本轮未执行 `reset --hard`、`clean -fd`、切分支、删除历史产物、自动 commit 或 push。

---

## 2. 文档与安全门禁审计

已逐项阅读题目指定的 12 个文件；以下为与 B3 准入直接相关的事实。

| 文件 | 审计结果 |
| --- | --- |
| [phase2.2-b2-report.md](phase2.2-b2-report.md) | 当前候选身份、诊断修复与 16/16 最终 APK 反验的权威 B2 记录。D3 APK 为 `9103A0F1…74AD5`，DLL `99C17CBD…90AB2`，MVID `e500eebe-…53a2`；明确写的是 **D3 未安装、真机 S2–S7 NOT_RUN/HOLD**；还明确 S2 若缺 `after_completion` W 快照目前只记 warning。 |
| [phase2.2-report.md](phase2.2-report.md) | Phase 2.2-A/B 的 D2 历史报告：D2 APK `423FA7A3…BA157`、D1 `Interlocked` 崩溃、D2 S2 FAIL。仅作历史证据，**不是当前候选或本轮通过证据**。 |
| [phase2.2-save-event-contract-decision.md](../architecture/phase2.2-save-event-contract-decision.md) | `DECISION PENDING`，A=装载交接、B=OnDayStarted 后日初始化完成。只有 S2–S5 的 D3 schema 2 设备轨迹通过并满足 W/线程/身份条件后才可评审 2.2-C；当前仍不实现、不公开事件。 |
| [phase2-events.md](../architecture/phase2-events.md) | 公开契约只有 `GameLaunched` 与 `Tick`；`IModEvents` 无 `SaveLoaded`/`DayStarted`，Framework API `1.1.0`、AssemblyVersion `1.0.0.0`。诊断 APK 不改变公共 API。 |
| [phase2.2-b-device-runbook.md](phase2.2-b-device-runbook.md) | **已过时，不能按原文操作。** 仍写旧 `D = app-diagnostic-debug.apk` / `76F6AD87…`（历史 D1，非 D3）、`.tmp/phase2.2-a/diagnostic-mods`、`.tmp/phase2.2-b` 路径及 V1963A 设备假设；还把 S2 目标描述成“新建隔离档”，未覆盖 B3 的固定 D3/真实 B2 产物/独立证据目录要求。应保留历史段落并明确标为历史，当前执行以本报告和 B2 报告为准。 |
| [README.md](../../README.md) | 功能边界表正确写明 D3 只有主机/合成/最终 APK 静态证据、S2–S7 `HOLD / NOT_RUN`；README 只保留四节目录/前置条件/构建/二次开发。本轮未把未运行结果写成 PASS。 |
| [Tools/README.md](../../Tools/README.md) | 工具说明与当前代码一致：`verify_diagnostic_apk.py` 只读、`check_phase22_trace.py` schema 2 / 52 项自测、部署工具默认只读/fail-closed。 |
| [DiagnosticEntry.cs](../../Mod/Phase22.Diagnostics/DiagnosticEntry.cs) | schema 2 读取器：只订阅 `Tick`；`SyncRoot` 下最多排空 32 槽；4096 固定记录缓冲；`after_completion`/`after_day` 由后续 Tick 取 W 快照；失败计数饱和；不读取存档正文、名称或角色名；Flush 重写整个有界文本。当前源码 HEAD 包含 B2 版本。 |
| [check_phase22_trace.py](../../Tools/check_phase22_trace.py) | 只读校验器保留 schema 1 语义，schema 2 独立重建状态机并检查 seq/状态/归属/身份/epoch/线程/计数器/W 关联；S7 无 Advance 为 `INCONCLUSIVE`（退出码 2），不是 PASS。**注意**：当前脚本把 S2 缺失/字段不合法的 W 记 `warnings`，不自动使 `status=FAIL`；B3 最终验收必须另行坚持“W 缺失或非法不得宣布世界可读”，不得仅凭退出码 0 忽略 W。本轮不改校验器，也不手改轨迹。 |
| [deploy-apk-safe.ps1](../../Tools/deploy-apk-safe.ps1) | 默认只读；`-InstallApproved` 才走安装；同签名更新前拉取已装 APK 验证 signer，不匹配拒绝；从未安装到首次安装属于 `FIRST INSTALL`，不冒充同签名原位更新；任何路径不调用 `uninstall`/`pm clear`；安装后普通 shell 验证单 `pm path` 与 `sha256sum`。 |
| [deploy-mods-safe.ps1](../../Tools/deploy-mods-safe.ps1) | `inspect/plan/verify/rollback` 默认只读，写入要 `-Apply`；仅白名单外部 `files/Mods` 与 `.mods-deploy/<txid>`；不碰 Saves；不同内容需逐项 `-Overwrite`。**硬门禁**：`apiLevel >= 30` 时 `deploy/rollback -Apply` 以 `unverified-android-storage` 退出 2；`deploy -Apply` 还要求已安装游戏、`files` 目录存在、游戏未运行。 |
| [validate-test-backup.py](../../Tools/validate-test-backup.py) | 只读重新计算 MANIFEST 列出文件的 size/SHA-256、条目数、总字节，不连接设备、不写备份。它不会自行从设备拉文件，也不会证明未列出的额外文件属于原始备份；构建备份清单时必须先保证设备清单完整，再验证主机清单。 |

### 2.1 文档审计发现

1. **运行手册候选过时**：旧手册引用 D1（`76F6AD87…`）与旧 `.tmp/phase2.2-a`/`.tmp/phase2.2-b` 路径；当前固定候选是 D3（`9103A0F1…74AD5`）。旧 D1/D2 身份保留在历史报告，不得作为当前候选，旧手册原文不得直接执行。
2. **B2 实际产物位置**：B2 只构建、未部署，未找到已拼好的 `diagnostic-mods/` 目录；实际 B2 构建产物在
   `.tmp/phase2.2-b2/work/diagnostics-artifacts/bin/`。本轮复核其中 `Phase22.Diagnostics.dll` 为 25,600 B /
   `3C2FE5C2…31C8E`，`ModFramework.Runtime.dll` 为 130,560 B /
   `AC1800A3…A5D55`，内置 manifest 与受版本控制的源 manifest 哈希相同。
3. **旧 bin 输出是陷阱**：`Mod/Phase22.Diagnostics/bin/Release/net8.0/Phase22.Diagnostics.dll` 是 18,432 B /
   `D47EE194…0BB31` 的旧读取器构建，不匹配 D3 基线；**禁止部署**。B3 只能从已验证的 B2 artifacts 输出暂存，不能把旧 `bin` 当 D3 读取器。
4. **校验器标准需要组合读取**：schema 2 W 缺字段/非法在脚本内是 warning；最终工程门禁仍要求 W 真实证明世界可读，不能用脚本退出码替代人工判定，也不能自行修改轨迹。
5. **安全门禁的适用范围**：`deploy-apk-safe.ps1` 支持首次安装分支但不替代同签名准入；`deploy-mods-safe.ps1` 的 API 30+ apply 明确 fail-closed，因此 B3 若实际目标不是 Android 10/API 29，必须先停下评估目标，不能用原始 `adb push` 或自写脚本绕过。

---

## 3. D3 固定候选身份复核

本轮只读复核既有 `.tmp/phase2.2-b2/outputs/app-diagnostic-d3.apk`，**没有重建 APK 或 DLL**。
`verify_diagnostic_apk.py` 从该 APK 的 `assemblies/assemblies.blob` 重新解出程序集到
`.tmp/phase2.2-b3/work/d3-verify/candidate/`，不是读取 B2 的旧提取件或历史日志。机器可读结果见
[d3-identity.json](../../.tmp/phase2.2-b3/00-baseline/d3-identity.json)。

| 维度 | 本轮重新实测 | 基线 | 结果 |
| --- | --- | --- | --- |
| D3 APK 文件名 | `.tmp/phase2.2-b2/outputs/app-diagnostic-d3.apk`，存在且为普通文件 | 固定 D3 稳定副本 | 存在 |
| APK 字节数 | `389,565,596` | `389,565,596` | 一致 |
| APK SHA-256 | `9103a0f141c41c15c1855642ba03d6383d89d1bfc053c094ac2eb02203574ad5` | `9103A0F1…74AD5` 全文一致 | **一致** |
| 包名 / 版本 | `com.chucklefish.stardewvalley` / versionCode `239` / versionName `1.6.15.0` | 同 | 一致 |
| APK 签名验证 | `apksigner verify --print-certs` 经 `verify_diagnostic_apk.py` 读取；signer `858ef62d7bb63bfea0cf2868e3548ce92d72669b43728330e34ba6afecfae5ff` | 同 | 一致 |
| 解出 `StardewValley.dll` 大小 | `9,265,152 B`（APK 解出目录 `.tmp/phase2.2-b3/work/d3-verify/candidate/`） | `9,265,152 B` | 一致 |
| 解出 DLL SHA-256 | `99c17cbd40fd744a43dbe0640619efa2d61835479a50e34c68331a435ba90ab2` | `99C17CBD…90AB2` | **一致** |
| MVID | `e500eebe-2598-421b-ad6f-6577cfe953a2` | 同 | **一致** |
| AssemblyIdentity | `StardewValley, Version=1.6.15.24354` | 同 | 一致 |
| 诊断桥 | `Phase21.Prototype.WorldReadyBridge` = **present**；10 个 bridge 方法；含 `SyncRoot`/`RecordFaults`/`Seq`/`Ring`/`Identities`/`MainThreadId` | D3 bridge present | **一致** |
| 读取器 DLL | 实际 B2 构建输出 25,600 B；SHA-256 `3c2fe5c228b4a4fd8f5215cc6bdd14dfed087c51b603b185052fa1d425b31c8e`；schema 2 | `3C2FE5C2…31C8E` | **一致** |
| 读取器依赖 | `ModFramework.Runtime.dll` 130,560 B；SHA-256 `ac1800a351802a2c0d3a8342d34ee0e48b24d8c17763e01a4d2a503c806a5d55`；Android refs 编译产物 | B2 实际依赖 | 记录 |

**身份准入结论**：固定 D3 与 B2 基线全部一致，没有发生重建换 MVID；本轮未把旧 D2 或旧读取器 `bin` 当候选。

---

## 4. 最终 APK 静态反验与目标 IL

### 4.1 `verify_diagnostic_apk.py`

实际重新执行（退出码 0，耗时约 18.5 s）：

```text
python Tools/verify_diagnostic_apk.py
  --candidate .tmp/phase2.2-b2/outputs/app-diagnostic-d3.apk
  --baseline app/build/outputs/apk/debug/app-debug.apk
  --loader-only app/build/outputs/apk/loader-only/app-loader-only-debug.apk
  --event app/build/outputs/apk/modded/app-modded-debug.apk
  --dotnet <SDK 8.0.404>
  --report .tmp/phase2.2-b3/00-baseline/host-tests/d3-apk-verify.json
  --work .tmp/phase2.2-b3/work/d3-verify
```

结果：**16 passed, 0 failed**。原始日志与 JSON：[d3-apk-verify.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/d3-apk-verify.log)、
[d3-apk-verify.json](../../.tmp/phase2.2-b3/00-baseline/host-tests/d3-apk-verify.json)。

| 检查组 | 本轮结果 |
| --- | --- |
| D3 候选 | package/versionCode/versionName 三项符合；bridge `present`；结构 verify `PASS`；creation/advance/completion 各 1 |
| A/B/C 对照隔离 | baseline、loader-only、event 的 bridge 均 `absent`；对其直接做诊断结构 verify 均 `FAIL`（这是预期拒绝，不是候选失败） |
| 签名 | D3 signer 与 event 相同且均为 `858ef62d…`；loader-only 与 event 相同；候选/对照 APK 均已实际读签，不是相信历史报告 |

### 4.2 D3 解出目标的精确 IL 证据

复用了 B2 的只读审计探针程序（不修改目标），但对本轮刚从 D3 APK 解出的 DLL 重新执行；
新日志在 `.tmp/phase2.2-b3/00-baseline/host-tests/`，不复制旧日志充当本轮输出。

**WorldLoading 参数打包**（[il-worldloading.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/il-worldloading.log)）：

```text
static System.Void Phase21.Prototype.WorldReadyBridge::WorldLoading(System.Int64, System.Boolean, System.Int32, System.Object)
IL_0000: Ldc_I4 3
IL_0001: Ldarg_2
IL_0002: Ldc_I4_0
IL_0003: Ldarg_1
IL_0004: Ldarg_0
IL_0005: Ldarg_3
IL_0006: Call Record(System.Int32, System.Int32, System.Boolean, System.Boolean, System.Int64, System.Object)
```

对应 `Record(kind=3, mode=arg2/gameMode, moved=false, loaded=arg1/loadedGame, epoch=arg0/resetEpoch, identity=arg3/loader)`；
`moved` 恒 false，`loaded` 真正来自 `loadedGame`。该方法 22 条 IL，调用点在原始 `Game1.loadForNewGame(Boolean)`。
`TargetCheck` 的精确压栈检查在最终解出 DLL 上通过。

**Monitor 串行化与 Interlocked 范围**（[il-record.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/il-record.log)、
[memberrefs-monitor.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/memberrefs-monitor.log)、
[il-interlocked-scan.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/il-interlocked-scan.log)）：

- `Record`：94 条 IL、maxstack 3、5 locals、2 个 EH（`catch System.Exception` + `finally`）。
- `IL_0007: Call System.Void System.Threading.Monitor::Enter(System.Object, System.Boolean&)`；
  `IL_0091: Call System.Void System.Threading.Monitor::Exit(System.Object)`；Exit 位于 `finally` 且按 lockTaken 保护。
- `Record` 与整个新增 `WorldReadyBridge` 内 **Interlocked 调用 = 0**；TargetCheck 的 bridge serialization 结构检查 PASS。
- **范围说明（不夸大）**：对整个 D3 模块扫描，原始游戏代码仍保有 Interlocked 的 3 个 MemberRef、26 个泛型/非泛型成员、70 个调用点（如事件 add/remove 的 CompareExchange、寻路计数），它们**不是诊断桥新增**。因此只可宣称“D3 新增 Monitor/诊断逻辑不使用 Interlocked”，不能宣称整个 9 MB 游戏 DLL 没有任何 Interlocked 引用。

**读取器静态**（[reader-memberrefs-monitor.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/reader-memberrefs-monitor.log)、
[reader-memberrefs-interlocked.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/reader-memberrefs-interlocked.log)）：
`Phase22.Diagnostics` 的 `Monitor::Enter(Object, Boolean&)` 与 `Monitor::Exit(Object)` MemberRef scope 均为
`System.Private.CoreLib, Version=8.0.0.0`；Interlocked MemberRef 命中 0。

**目标结构复核**：使用本轮从源码重建的 `Phase21.PrototypeTests.dll --verify-target <本轮新解出 DLL> <本轮 refs>`，
退出码 0、`RESULT: PASS`。Reset 入/出各 1、WorldLoading 1、完成观察 1、创建绑定 1、推进 1；
`epoch_read_first=True`、`creation_from_factory=True`、`creation_write_intact=True`、`advance_identity_local=True`。
原始日志 [target-static-verify.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/target-static-verify.log)。
这些仍是**静态结构证据**，不证明 MonoVM 已执行。

聚合机器可读结果：[static-verification.json](../../.tmp/phase2.2-b3/00-baseline/static-verification.json)。

---

## 5. 本轮主机测试实测

所有下列命令都是本轮重新运行；没有把 B2 报告中的历史计数标成“已执行”。
原始命令合并输出、退出码、耗时见 [host-tests/summary.json](../../.tmp/phase2.2-b3/00-baseline/host-tests/summary.json) 及同目录完整日志。

| 套件 | 本轮实测结果 | 退出码 | 日志 |
| --- | --- | ---: | --- |
| `python Tools/check_phase22_trace.py --self-test` | **52/52 passed, 0 failed**（含 schema 1 兼容负向 + schema 2 S1–S7/状态/并发/W/计数器） | 0 | [trace-selftest.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/trace-selftest.log) |
| `python Tools/tests/test_ci_offline.py` | **13/13 passed, 0 failed, 0 skipped** | 0 | [test_ci_offline.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/test_ci_offline.log) |
| `python Tools/privacy-scan.py` | `RESULT: OK`；253 tracked text files；CRITICAL/HIGH 0、MEDIUM 0、INFO 51 machine-specific paths、allow-list 2 | 0 | [privacy-scan.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/privacy-scan.log) |
| 重建并运行 PrototypeTests（当前 HEAD） | Release 构建成功；**124/124 passed, 0 failed** | 0 | [prototype-tests.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/prototype-tests.log) |
| 重建并运行 InjectorTests（当前 HEAD） | Release 构建成功；**30/30 passed, 0 failed** | 0 | [injector-tests.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/injector-tests.log) |
| `verify_diagnostic_apk.py` | **16/16 passed, 0 failed** | 0 | [d3-apk-verify.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/d3-apk-verify.log) |
| `Phase21.PrototypeTests.dll --verify-target` | `RESULT: PASS`；结构/参数顺序/Monitor 检查通过 | 0 | [target-static-verify.log](../../.tmp/phase2.2-b3/00-baseline/host-tests/target-static-verify.log) |

说明：

- 使用既有 .NET SDK 8.0.404；本轮编译产物分别进入 `.tmp/phase2.2-b3/work/prototype-artifacts` 与
  `injector-artifacts`，没有覆盖 `.tmp/phase2.2-b2` 历史产物。使用既有 65 个 B2 refs 作为原始游戏参考；本轮 D3 提取目录自带 65 个新解程序集供目标结构验证。
- PrototypeTests 是 `HOST_MODEL`/`SYNTHETIC_EXEC`（宿主合成程序集执行）；InjectorTests 是 `SYNTHETIC_EXEC`；校验器自测是合成轨迹；
  `verify_diagnostic_apk.py` 与 IL 是 `FINAL_APK`/`CURRENT_STATIC`。**它们不是 MuMu/MonoVM 运行时结果。**
- 本轮未跑 45 分钟级 PowerShell fake-adb 全套；D3 验收不需要重复证明那些部署工具内部自测，且 `test_ci_offline` 的 13 项已实际通过。远端 CI 因未 push 不适用/未运行。

---

## 6. 预检判定与后续门禁

| 项目 | 结果 |
| --- | --- |
| Git/文档审计 | PASS（发现运行手册旧候选、旧 bin 读取器等需在后续文档/操作中防误用） |
| D3 身份 | PASS（APK、DLL、MVID、签名、读取器全部固定基线一致） |
| 静态反验 | PASS（16/16 + target PASS） |
| 主机回归 | PASS（本轮真实计数见 §5） |
| DEVICE_RUNTIME | **NOT_RUN**：本轮没有启动 D3，没有依赖注入读取器产生设备轨迹 |
| S1–S7 | **全部 NOT_RUN**，没有设备校验 JSON、W 快照或 MonoVM 运行时结论 |
| Phase 2.2-C | **HOLD**，不得开始公共事件 API 实现 |

**下一动作**：仅在目标设备身份、已装签名、备份/测试存档/工具适用性全部过门禁并取得用户明确授权后，方可停止进程、备份、安装 D3、部署 schema 2 读取器、启动与采集 S1–S7。当前主机通过不能替代这些步骤，也不能宣布进入 `DEVICE_RUNTIME`。
