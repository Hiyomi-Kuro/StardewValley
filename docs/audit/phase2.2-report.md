# Phase 2.2：存档生命周期真机验收与首个公开事件

| 项 | 值 |
| --- | --- |
| 日期 | 2026-11-26（+08:00） |
| 阶段 | **Phase 2.2-A 完成；2.2-B / 2.2-C 未启动** |
| 分支 / 开工 HEAD | `main` / `7453b1bea44ec76a7f74ce45f5b085a32377545c` |
| 本地 `origin/main` / 远端 `main` | 同上（开工时一致） |
| 对应 Actions Run | **45751176318**（该 SHA，3/3 success） |
| 游戏程序集 | `StardewValley` 1.6.15.24354；9,280,000 B；SHA-256 `587FF5FF…E047`；MVID `573bf1e5-3245-46d6-925a-1c3713afb677` |
| APK 身份 | `com.chucklefish.stardewvalley` / versionCode **239** / versionName **1.6.15.0** |
| 四项判定 | 诊断候选准入 **PASS（仅主机/最终 APK）**；设备生命周期证据 **HOLD**；公开事件准入 **HOLD**；发布候选验收 **HOLD** |

> **证据分级**：**STATIC**（对仓库源码/IL/程序集字节的静态观察）、**HOST_MODEL**（协调器/分类器的宿主测试）、
> **SYNTHETIC_EXEC**（写出合成程序集、重新加载并真实执行）、**FINAL_APK**（从最终 APK 解出程序集反验）、
> **DEVICE_RUNTIME**（真机运行；本轮不存在）、**HISTORICAL**（历史文档/历史 CI）、**NOT_RUN**、**UNKNOWN**。
>
> 本轮**没有**连接设备或模拟器，没有停止进程、备份、安装、部署、进入/创建存档、读取 Saves，也没有
> commit/push、触发 Actions 或发布。凡涉及设备、真实存档、安装后的行为，均为 **NOT_RUN**，不得由
> 主机/合成/最终 APK 结果替代。

---

## 0. 结论摘要

| 问题 | 本轮结论 | 最强证据 | 关键限制 |
| --- | --- | --- | --- |
| 基线是否可复现 | 是 | HEAD/远端同 SHA；Run 45751176318 3/3 success；SDK 8.0.404 实跑 | 本轮改动未 push，CI = NOT_RUN |
| 诊断候选是否可构建 | **是** | `assembleDiagnosticDebug` exit 0；D2 APK 389,565,596 B / `423FA7A3…BA157`；D1 崩溃后已重建 | 主机/FINAL_APK + 设备安装；S1 PASS |
| 诊断钩子是否进入最终包 | **是** | 从 D APK 解出 `StardewValley.dll`：bridge=present；creation/advance/completion 各 1 | STATIC/FINAL_APK，未执行 |
| 诊断钩子是否污染 A/B/C | **否** | A/B/C 解出程序集均 bridge=absent | FINAL_APK |
| 合成轨迹能否区分 A/B 迟到、重复完成、取消/reset、跨日、异常 | **能** | PrototypeTests 106/106，含 9 个 Phase 2.2 用例 | HOST_MODEL + SYNTHETIC_EXEC，不是游戏 |
| 设备生命周期证据 | **HOLD** | 无 DEVICE_RUNTIME | 2.2-B 未授权/未执行 |
| 公开 `SaveLoaded` / `DayStarted` | **HOLD** | 未实现、未公开 | 需要真机轨迹与契约决策 |
| 发布候选 | **HOLD** | 本轮只有诊断 APK | 不能把 D 当发布包 |

**一句话**：诊断候选已经做到“可构建、可反验、与 A/B/C 隔离”，但还没有任何一台设备上的生命周期轨迹；
因此设备证据与公开事件都不能标 PASS。

---

## 1. 开工基线与前置条件

### 1.1 Git / 远端 / CI

| 查询 | 实际结果 |
| --- | --- |
| `git rev-parse HEAD` | `7453b1bea44ec76a7f74ce45f5b085a32377545c` |
| `git rev-parse origin/main` | 同上 |
| `git ls-remote origin refs/heads/main` | 同上 |
| `git status --porcelain`（开工） | 空 |
| Actions Run | `45751176318`，`event=push`，`status=completed`，`conclusion=success` |
| jobs | offline `success`；dotnet `success`；powershell gates `success`（3/3） |

`gh` 未安装，Run 用 GitHub REST 核验。该 Run 对应**开工 HEAD**，不是本轮工作区改动；
本轮改动未提交，远端 CI = **NOT_RUN**。

### 1.2 文档与历史证据的使用

已阅读：

- `docs/audit/phase2.1-p3-end-to-end-attribution-report.md`（P.3 报告与 §10 诊断方案）
- `docs/audit/phase2.1-p2-attempt-ownership-report.md`、`phase2.1-p1-reset-epoch-report.md`（反例）
- `docs/audit/phase2.0.1-device-acceptance-report.md`、`phase2.0.1-report.md`（安装/回退口径）
- `docs/architecture/phase2-events.md`（现有 `GameLaunched` / `Tick` 契约）
- `docs/architecture/phase2.1-save-lifecycle-feasibility.md`（HOLD 条件与候选点）
- `README.md`、`AGENTS.md` 顶部、构建/验证代码

历史报告中的计数、IL 偏移、设备结果只作 **HISTORICAL** 线索；本轮所有“通过”都来自本轮命令的
真实退出码/计数，或本轮对最终 APK 的重新解包。

### 1.3 .NET SDK

系统只有 .NET 8.0.4 运行时，`dotnet --list-sdks` 为空。本轮使用现有、项目外的官方 SDK：

```text
D:\Download\DSH\tasks\20261106-p115-recursive-deploy-a1\work\dotnet\dotnet.exe
```

```text
dotnet --version        -> 8.0.404
dotnet --list-sdks      -> 8.0.404 [<...>\work\dotnet\sdk]
```

未安装/修改系统 PATH，未在仓库内新增 SDK。该 SDK 的 `--info` 显示 `8.0.404`、MSBuild `17.11.9`。

### 1.4 原始目标程序集身份

从仓库原始 blob 重新解出 65 个程序集到 `.tmp/phase2.2-a/refs`（gitignore），未使用旧 patched 副本：

| 维度 | 实测 |
| --- | --- |
| 文件 | `.tmp/phase2.2-a/refs/StardewValley.dll` |
| 字节数 | 9,280,000 |
| SHA-256 | `587FF5FF9C258679004977BBEEC359ABA86649BD3E4860DDCAA428DF8F07E047` |
| MVID | `573bf1e5-3245-46d6-925a-1c3713afb677` |
| 注入状态 | 原始：无 `ModFramework.Bootstrap`、无 `Phase21.Prototype.WorldReadyBridge` |

与 P.3 预期一致，因此本轮允许对该**独立副本**做静态改写；原始 blob 未被写回。

### 1.5 状态差异（本轮核对）

| 文档 | 开工时的过时/差异 | 本轮处理 |
| --- | --- | --- |
| `README.md` | 仍写“事件钩子未实现”“宿主测试 486 项”；没有 2.2-A 诊断构建 | 四节内更新：`GameLaunched`/`Tick` 已实现；宿主 552；增加 D 构建/反验；`SaveLoaded`/`DayStarted` 明确未公开 |
| `AGENTS.md` 顶部 | 仍停在 Phase 2.0.1（`97fdfa7`、改动未提交），没有 2.1/2.2 | 新增 Phase 2.2-A 当前状态，保留旧节为历史（文件仍不入库） |
| `docs/audit/adr-0001-mod-injection.md` | 状态仍是 **Proposed**；E3 是模拟器间接记录 | 未改历史 ADR；本报告只把它当 HISTORICAL，不用它证明当前事件已验收 |
| `docs/architecture/phase2-events.md` | 仍准确：只有 `GameLaunched`/`Tick`，明确没有 `SaveLoaded`/`DayStarted` | 未改；与本轮“不公开存档事件”的边界一致 |
| `docs/architecture/phase2.1-save-lifecycle-feasibility.md` | 仍是可行性/HOLD，不是实现 | 未改；2.2-A 只增加诊断仪器，不改变其 HOLD 结论 |


---

## 2. 主机测试与构建

### 2.1 PrototypeTests（本轮实跑）

```text
dotnet run --project Tools/tests/PrototypeTests/Phase21.PrototypeTests.csproj -c Release
  -> 106 checks, 106 passed, 0 failed      exit 0
```

P.3 基线为 97/97；本轮新增 9 项：

| 用例 | 层 | 证明 |
| --- | --- | --- |
| `diagnostic_trace_success_once` | HOST_MODEL | 创建→入口→推进→mode 3 完成：1 次 accepted，day edge 不重复 |
| `diagnostic_trace_late_advance_cannot_steal_b` | HOST_MODEL | A 的迟到推进被判 ForeignAttempt，B 仍完成 1 次 |
| `diagnostic_trace_duplicate_completion` | HOST_MODEL | 第二次成功推进 → DuplicateCompletion，不增 accepted |
| `diagnostic_trace_reset_cancels_pending` | HOST_MODEL | reset 取消 pending；旧对象后续推进为 NoPendingAttempt |
| `diagnostic_trace_cross_day_no_extra_completion` | HOST_MODEL | 两个 day edge 不增加完成计数 |
| `diagnostic_trace_exception_no_completion` | HOST_MODEL | 未完成即 reset：0 accepted、1 cancelled |
| `diagnostic_trace_identity_exhaustion` | HOST_MODEL | 254 个尝试后身份耗尽，不静默复用 |
| `synthetic_target_bridge_packing` | SYNTHETIC_EXEC | 写出 bridge、加载、执行 `.cctor`/`Record`：seq=3、kind 1/4/5、mode/epoch/identity/tid 正确 |
| `synthetic_ring_reader_end_to_end` | SYNTHETIC_EXEC | 真实 bridge → 共享 `DiagnosticRingReader` → `DiagnosticTrace`：同一 identity、1 次完成；40 条写满后 `dropped=8`、只读最新 32 条 |

### 2.2 目标程序集静态改写（诊断环）

在 Bootstrap 注入**之前**，用 `Phase21.PrototypeTests --target` 对原始副本注入
`Phase21.Prototype.WorldReadyBridge`：

| 项 | 实测 |
| --- | --- |
| 输入 | 9,280,000 B / `587FF5FF…E047` / MVID `573bf1e5…` |
| 输出（仅诊断） | 9,263,104 B / `DF98B58126538D6705074298A02198922B0274AC7201F72E8AED68CFB21AEDB3` / MVID `6bba7ce6-8f70-4b5f-9724-8d06cd00c329` |
| 变化方法 | **5**：`loadForNewGame(bool)`、`OnDayStarted()`、`ResetGameStateOnTitleScreen()`、`UpdateTitleScreenDuringLoadingMode()`、`SaveGame::LoadAfterPermissionCheck()` |
| 新增 bridge 方法 | **10**：7 个 hook/getter + `Record` + `SetMainThread` + `.cctor` |
| AssemblyRef 变化 | **无**（真实目标由 `TargetCheck.Apply` 断言；合成执行覆盖打包；见 §2.4） |
| 删除方法 | 0 |
| 结构验证 | `RESULT: PASS`；creation/advance 各 1、identity 来自工厂返回值、写入未变、epoch 先读、站点未受保护 |

随后 `Tools/ModInjector` 在同一副本上注入 Bootstrap + 事件钩子，得到最终程序集：

| 项 | 实测 |
| --- | --- |
| 最终 `StardewValley.dll` | 9,264,640 B / `c26d27c9d2ded1d05be539b5201ef1557df5820b51f735bca64af148e7b273bb` / MVID `9e761a93-cc4c-46a8-8c7c-eb3dcc04920d` |
| MVID | `363e1951-fc4e-47d3-a581-9f8a2ade8f45` |
| Bootstrap | present，`HookTarget=MainActivity.OnCreatePartTwo`，`hook-is-first=yes` |
| 事件钩子 | `GameLaunched` 1 个正常 ret 边；`Tick` 方法头；`event-hooks=enabled` |
| 诊断钩子 | 仍在；`verify_creation_calls=1`、`verify_advance_calls=1`、`verify_completion_calls=1` |
| 组件边界 | 未向 `ModFramework.Runtime` 添加公开存档事件；`Framework API` 仍 1.1.0、`AssemblyVersion` 仍 1.0.0.0 |

### 2.3 诊断环设计

目标 bridge 是一个**自包含**类型，位于 `StardewValley.dll`，不引用 `ModFramework.Runtime`，避免
“Bootstrap 尚未加载 Runtime 时 JIT 解析失败”的硬依赖。它只做固定容量记录：

| 字段 | 类型 | 含义 |
| --- | --- | --- |
| `Seq` | `long` | 全局递增序号；读者按序号排空 |
| `Ring[32]` | `long[]` | 打包事件：kind(4) / tid(20) / mode(6) / moved(1) / loaded(1) / epoch 低 32 位 |
| `Identities[32]` | `object[]` | 与 Ring 同槽的匿名 identity；读者用 `ReferenceEquals` 建映射 |
| `MainThreadId` | `int` | 首个 `Tick` 记录的 managed thread id |
| `TraceBusy` | `int` | `Interlocked.CompareExchange` 自旋锁；串行化创建/入口/推进/reset 的写入 |
| `SetMainThread(int)` | 方法 | 由诊断 mod 在首个 Tick 调用，set-once |
| `Record(...)` | 方法 | 自旋锁内先写 Ring/Identities，再发布 `Seq`；读者二次读 `Seq` 检测并发推进 |

六个 hook 的调用顺序与参数：

| hook | 站点 | 记录内容 |
| --- | --- | --- |
| `ResetBegan` | `ResetGameStateOnTitleScreen` 入口 | kind=1、当前 epoch、tid；随后 epoch++ |
| `ResetCompleted` | 同一方法的唯一正常 ret 前 | kind=2、epoch、tid |
| `LoadEnumeratorCreated` | `getLoadEnumerator` 返回、写入 `currentLoader` 前 | kind=4、epoch、mode、工厂返回的 identity、tid |
| `WorldLoading` | `loadForNewGame(bool)` 入口 | kind=3、loadedGame、mode、currentLoader、tid（非拥有，只观察） |
| `LoadAdvanced` | `UpdateTitleScreenDuringLoadingMode` 的 `MoveNext()` 后 | kind=5、局部 loader、mode、moved、hasLoadedGame、tid |
| `DayCompleted` | `OnDayStarted()` 唯一正常 ret 前 | kind=6、mode、hasLoadedGame、currentLoader、tid（辅助，不完成） |

匿名与隐私：

- 目标 bridge 不记录存档名、角色名、农场名、路径、存档内容、设备序列号或账号。
- 诊断 mod 用一个 255 项的定长表把 identity 对象映射为 1..255；`ReferenceEquals` 比较，**不重用**。
  超过 255 个不同对象 → `identityExhausted`，后续 identityKey=0（Unknown），不静默回绕。
- 尝试 ID 由 `DiagnosticTrace` 单调分配，最大 254；超过 → `AttemptIdentityExhausted`，不 wraparound。
- 诊断 mod 写出的行只有 `seq/kind/attempt/epoch/tid/mainTid/identityKey/mode/moved/loaded/outcome/refusal`。

缓冲区与盲区：

- 环容量 32；读者每 Tick 排空。若 `Seq - lastSeq > 32`，读者把差值计入 `dropped`，从最新 32 条开始读。
- 真实游戏里重置/创建/推进可能落在同一帧；环保证有序，但读者在两次 Tick 之间只能看到已发布条目；
  若写入超过 32 条，较早条目会被覆盖并显式报告 `dropped`。
- **mode 7**：`UpdateTitleScreen` 的 saveMode 分支调用 `currentLoader.MoveNext()` 后丢弃结果，且不经
  `UpdateTitleScreenDuringLoadingMode`；本轮**没有**在 mode 7 上增加钩子。若读档终结落在 mode 7，
  `LoadAdvanced` 不会记录，报告中必须标为**仪器盲区/UNKNOWN**，不能判“成功”。
- 取消：`ResetBegan` 取消 pending；`moved && mode==0` 归类为 `Cancelled`。绕过 reset 的外部
  `CancelToTitle` 在本模块内不可达（P.3 已证明唯一写点是 reset 置 false），仍保留为 UNKNOWN。

### 2.4 AssemblyRef 的一个实际坑（已修）

第一版 `Record` 用 `module.ImportReference(typeof(Environment)...)` 导入宿主的
`System.Environment::get_CurrentManagedThreadId`，在真实目标上**新增了一个 AssemblyRef**，导致
“AssemblyRef 不变”断言失败。修复为：在目标模块里查找**已有的** MemberRef 并复用；合成模块没有该
MemberRef 时，用 `module.TypeSystem.CoreLibrary` 构造，不引入新 AssemblyRef。修复后真实目标
`RESULT: PASS`，AssemblyRef 未变化。

---

## 3. 最终 APK 与反验

### 3.1 四个产物（同一轮构建）

| 产物 | 任务 | 路径 | 字节数 | SHA-256 | signer | bridge |
| --- | --- | --- | ---: | --- | --- | --- |
| A baseline | `assembleDebug` | `app/build/outputs/apk/debug/app-debug.apk` | 388,967,580 | `7BB90968…AB72` | `87ba8025…` | absent |
| B loader-only | `assembleLoaderOnlyDebug` | `app/build/outputs/apk/loader-only/app-loader-only-debug.apk` | 389,561,500 | `039E637D…A7A9` | `858ef62d…` | absent |
| C event | `assembleModdedDebug` | `app/build/outputs/apk/modded/app-modded-debug.apk` | 389,561,500 | `5E93C165…0D89` | `858ef62d…` | absent |
| D2 diagnostic | `assembleDiagnosticDebug` | `app/build/outputs/apk/diagnostic/app-diagnostic-debug.apk` | 389,565,596 | `423FA7A3…BA157` | `858ef62d…` | **present** |

完整 SHA-256：

```text
A 7BB9096867BD129768A871C222941BB2469A1DD888AF4B126DF43F6543FBAB72
B 039E637D69476A395444AB2F4E6681A5E58FCEA0713E648A3D57E64A9867A7A9
C 5E93C165E75D0404D293F506965DBF56CA4C4544BE0F70D45913712E0C560D89
D2 423FA7A37F5BC4227E22AAF98DB63439CF25F75CCD8D40E1DE8427CBD7EBA157
```

A 的 signer 与 B/C/D 不同：A 是**内容 baseline**，本轮由本地 `.tmp/build/debug.keystore` 签名；
B/C/D 用 `.work/debug.keystore`（`858ef62d…`），与历史测试机已装包签名一致。**A 不能用于原位升级**；
本报告不把 A 当候选。

### 3.2 从最终 APK 反验

命令：

```powershell
python Tools/verify_diagnostic_apk.py `
  --candidate app/build/outputs/apk/diagnostic/app-diagnostic-debug.apk `
  --baseline app/build/outputs/apk/debug/app-debug.apk `
  --loader-only app/build/outputs/apk/loader-only/app-loader-only-debug.apk `
  --event app/build/outputs/apk/modded/app-modded-debug.apk `
  --dotnet <SDK> --report .tmp/phase2.2-a/logs/apk-verify-final2.json
```

结果：**16/16 passed, 0 failed，exit 0**。

关键行：

```text
candidate  sha256=423FA7A3…BA157 bytes=389,565,596
           package=com.chucklefish.stardewvalley versionCode=239 versionName=1.6.15.0
           signer=858ef62d… mvid=363e1951-fc4e-47d3-a581-9f8a2ade8f45 bridge=present
           verify=PASS
baseline   bridge=absent verify=FAIL
loader-only bridge=absent verify=FAIL
event      bridge=absent verify=FAIL
candidate_creation_calls   1
candidate_advance_calls    1
candidate_completion_calls 1
candidate_signer_matches_event 858ef62d… vs 858ef62d…
```

脚本从每个 APK 的 `assemblies/assemblies.blob` 解出 65 个程序集，再对 `StardewValley.dll` 跑
`--inspect-target` / `--verify-target`；不是只读构建 manifest。`bridge=absent` 的 A/B/C 被
`--verify-target` 以 `bridge type missing` 拒绝，符合“诊断钩子不得混入”的预期。

### 3.3 诊断读取器

`Mod/Phase22.Diagnostics` 是普通 manifest mod（不在 A/B/C/D APK 内，需部署到 Mods）：

| 项 | 值 |
| --- | --- |
| 程序集 | `Phase22.Diagnostics.dll`，18,432 B，SHA-256 `D47EE19406013D04C882261C0806E9B8D5899422383917CA3453A656E890BB31` |
| manifest | `A35279AB…E1B0`；`frameworkVersion >=1.1.0` |
| 订阅 | 仅 `Tick` |
| 输出 | 自己的 `phase22-trace.txt`；header + R 行 + W 世界快照 + H 心跳 |
| 公开存档事件 | **0**；不调用 `SaveLoaded`/`DayStarted` |
| 存档内容 | 不读取、不记录 |

设备部署集（`.tmp/phase2.2-a/diagnostic-mods/`，gitignore）：

```text
ModFramework.Runtime.dll                 130,560 B  6DA5AB288568569A74AFB2810627E05B2FBEEF0F4FA733635048B12FE39AEB7D
Phase22.Diagnostics/Phase22.Diagnostics.dll  18,432 B  D47EE19406013D04C882261C0806E9B8D5899422383917CA3453A656E890BB31
Phase22.Diagnostics/manifest.json            574 B  A35279AB61AF5A4C1C7012FA106A2F2245E4164E63055D997F24AA5CE12E1EB0
SHA256SUMS.txt                               checksums for the three files above
```

Runtime 必须放在 Mods 根（`Mods/ModFramework.Runtime.dll`），不能打进 mod 包；诊断 mod 目录只含
自己的 DLL + manifest。

读取器在首个 Tick 调用 `SetMainThread(args.ThreadId)`，header 记录 `mainTid/loaderTid/firstTickTid`；
`H` 行每 600 Tick 一条，含 attempts/accepted/cancelled/superseded/dropped/identity/errors。
`R` 行在排空到事件时重写文件；不是每 Tick I/O。

在 `CompletionAccepted` 后的下一 Tick、以及 `DayEdgeAfterCompletion` 后的下一 Tick，读取器通过反射读取
`Game1.player`、`Game1.currentLocation`、`Game1.year`、`Game1.season`、`Game1.dayOfMonth`，写一行：

```text
W|phase|seq|attempt|mode|loaded|playerPresent|locationPresent|year|season|day|mainTid
```

它不记录角色名、农场名、路径或存档内容。这是“世界在 Tick 入口是否可读”的直接证据：若
`after_completion` 的 player/location 已非空、日期合法，候选 A 的消费时机才有设备依据；否则必须等
`after_day` 或保持 HOLD。

**边界**：读取器的 C# 代码只做了 AndroidRefsDir 编译与宿主模型/合成 Ring 的对应测试；读取器**本身**
没有在桌面或设备上执行，`phase22-trace.txt` 的真实内容仍属 **DEVICE_RUNTIME NOT_RUN**。

---

## 4. 2.2-B：设备验收（S1 PASS / S2 FAIL / S3–S7 NOT_RUN）

> 2026-11-27 用户明确授权 ADB 测试、删除存档等操作后执行。设备 `6d7200a`（vivo V1963A / Android 10 / API 29）。
> 详细证据见 4.5；S2 **没有**通过归属校验，不能据此宣布 `SaveLoaded`。

### 4.1 授权门槛

| 阶段 | 改变设备 | 状态 | 说明 |
| --- | --- | --- | --- |
| A. 只读预检 | 否 | **DONE** | 设备/包/签名/进程/Saves/Mods 均已读取 |
| B. 停止进程 + 项目外备份 | 是（进程/备份目录） | **DONE** | 27 Mods + 33 deploy 文件双端哈希一致；Saves 0 |
| C. 安装 D + 部署诊断 mod | 是 | **DONE（D2）** | D1 崩溃后修复为 D2；D2 设备字节一致 |
| D. 进入/创建隔离档 | 是（生成存档） | **DONE（创建）** | 新建 P22Farm；S2/S3 等场景未全部完成 |

设备 `adb` 路径：`%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe`；全程显式 `-s 6d7200a`。

### 4.2 场景与判定

实际结果：S1 **PASS**；S2 **FAIL（缺 EntryMatchesPending）**；S3–S7 **NOT_RUN**。判定规则如下：

| # | 场景 | 预期 | 失败条件 |
| --- | --- | --- | --- |
| S1 | 标题空跑 ≥30 s | 装载类信号 0；`mainTid` 已设定 | 出现 Start/Completion；mainTid=0 |
| S2 | 隔离档普通读档 | creation 1、entry 1、advance 成功 1、completion 1、superseded 0 | 0/2 次完成；identity 不匹配；Foreign/NoPending |
| S3 | 普通跨日 | completion 总数仍 1；day edge 可 +1 | 跨日新增 completion |
| S4 | 回标题 | reset 进出；pending 取消；之后无完成 | reset 后仍 pending/新增完成 |
| S5 | 同档重载 | 第二次独立 attempt；总完成 2 | 只有 1 或 3 |
| S6 | 取消 | 仅当可安全重复触发；0 完成 | 取消后完成；pending 悬挂 |
| S7 | mode 7 | 若终结在 mode 7，无 Advance；标仪器盲区 | 无 Advance 却出现“完成” |

### 4.3 轨迹校验器（HOST_MODEL，本轮已实现）

设备轨迹写回主机后，先跑：

```powershell
python Tools/check_phase22_trace.py --trace phase22-trace.txt --scenario S2 `
    --json-out .tmp/phase2.2-b/S2.json
```

校验器检查：

- header `schema=1`、`mainTid>0`；R 行严格连续（缺口/重复直接 FAIL）；
- 每条记录的 `mainTid` 与 header 一致、`tid>0`；未知 outcome 直接 FAIL；
- `CompletionAccepted` 必须是 `kind=5, mode=3, moved=1, loaded=1`；
- H 心跳的 `dropped>0`、`identityExhausted>0`、`readErrors>0`、`writeErrors>0` 直接 FAIL；
- S1：无装载/重置活动；S2：attempt/entry/completion 各 1；S3：completion 不增、day edge 至少 1；
  S4：reset 后无 completion；S5：2 次 attempt + 2 次 completion；S6：取消后无 completion；
  S7：只观测，没有 Advance 时输出 **INCONCLUSIVE**，不冒充 PASS。

```text
python Tools/check_phase22_trace.py --self-test
  -> 11 checks, 11 passed, 0 failed      exit 0
```

自测覆盖 S1–S7、序列缺口、错误完成形状、缺 `mainTid`。这是合成/主机校验，**不是**设备证据。
设备真实轨迹已取得：S1 PASS；S2 轨迹存在 CompletionAccepted，但缺 `EntryMatchesPending`，校验器判 **FAIL**。

### 4.3.1 设备轨迹结果

| 场景 | 文件 | 结果 |
| --- | --- | --- |
| S1（D2 标题空跑 35 s） | `.tmp/phase2.2-b/04-S1-D2/phase22-trace.txt` | **PASS**：0 records，mainTid/loaderTid/firstTickTid=1 |
| S2（D2 读 Day 1/Day 2 档） | `.tmp/phase2.2-b/03-S2/phase22-trace-S2c.txt`、`...-second.txt` | **FAIL**：attempt=1、completion=1、W player/location=1，但 `EntryMatchesPending=0`，且存在 `NewGameEntry/NotLoadAttempt` |
| S3–S7 | — | **NOT_RUN**（S2 归属未通过，停止继续写档） |

### 4.4 已执行的操作与后续

逐条命令、证据命名、停止/回退条件见
[`phase2.2-b-device-runbook.md`](phase2.2-b-device-runbook.md)（本轮只写手册，未执行）。

1. **只读预检**（不改变设备）：
   ```powershell
   & "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe" devices -l
   & "...\adb.exe" -s <serial> shell pm path com.chucklefish.stardewvalley
   & "...\adb.exe" -s <serial> shell sha256sum <base.apk>
   & "...\adb.exe" -s <serial> shell getprop ro.product.model
   & "...\adb.exe" -s <serial> shell getprop ro.build.version.sdk
   ```
   证据：serial/model/SDK、installed APK SHA、signer（从 installed APK 拉回后 `apksigner`）。
2. **停止进程 + 备份**（需要授权）：`am force-stop`；项目外备份 Saves、Mods、`.mods-deploy`，
   逐文件 SHA-256 双端一致；记录目录 mtime。
3. **安装 D + 部署诊断 mod**（需要授权）：用 `deploy-apk-safe.ps1 -InstallApproved` 或既有安全入口；
   安装后普通 shell `pm path` + `sha256sum` 证明设备字节 = D；用 `deploy-mods-safe.ps1` 部署
   `Phase22.Diagnostics`，记录 txid 与前后哈希。
4. **进入/创建隔离档**（需要授权）：只新建隔离档，不打开既有档；按 S1–S7 每个场景独立运行、独立 dump。
5. 停止条件：候选身份不符、备份差异、非测试数据变化、崩溃、错线程、归属不明、预期 1 次却 0/2 次、
   轨迹丢失 → 立即停止写入，按已授权回退路径处理并报告前后哈希。

### 4.5 2026-11-27 真机证据（DEVICE_RUNTIME）

**设备与安装前基线**

| 项 | 值 |
| --- | --- |
| serial / 设备 | `6d7200a` / vivo V1963A（PD1963） |
| Android / ABI | 10 / API 29 / arm64-v8a；非 debuggable；无 Root |
| 包 / 版本 | `com.chucklefish.stardewvalley` / 239 / 1.6.15.0 |
| 安装前 base.apk | `c571a25b8e5fa89afd9d2aef4ca4d8af336257f07517ca3795d0552d8a68302a` |
| 安装前 signer | `858ef62d7bb63bfea0cf2868e3548ce92d72669b43728330e34ba6afecfae5ff` |
| 备份 | `C:\Users\Kaori Izuki\Documents\StardewValley-TestBackups\V1963A\20261127-003011` |
| 备份校验 | Mods 27/27、`.mods-deploy` 33/33 双端 SHA-256 一致；Saves 0；`backup_ok=true` |

**D1 崩溃（重要负面结果）**

- 首次安装 D1：`76F6AD87AAC8F89B1871E46CC2D412E09FB71FD2CAFCBA3CE0C6A08B478CB0D6`。
- S1 标题空跑 **PASS**（0 records，mainTid=1）。
- 点击 New Game 后进程崩溃（PID 10512）：
  `System.TypeLoadException: Could not resolve type ... 'System.Threading.Interlocked' in assembly 'System.Runtime'`
  栈顶 `Phase21.Prototype.WorldReadyBridge.WorldLoading` → `Game1.loadForNewGame`。
- 原因：诊断 bridge 的 spin lock 使用 `Interlocked.CompareExchange`，MonoVM 的
  `System.Runtime` 不提供该类型。崩溃日志：`.tmp/phase2.2-b/03-S2/crash-logcat.txt`。
- 处置：移除 `TraceBusy`/`Interlocked`，重建 D2；没有把 D1 当候选通过。

**D2 修复后**

| 项 | 值 |
| --- | --- |
| D2 APK | **389,565,596 B / `423FA7A37F5BC4227E22AAF98DB63439CF25F75CCD8D40E1DE8427CBD7EBA157`** |
| 设备实际 D2 base.apk | 与上面 SHA-256 逐字节一致 |
| 最终 `StardewValley.dll` | 9,264,640 B / `c26d27c9d2ded1d05be539b5201ef1557df5820b51f735bca64af148e7b273bb` / MVID `9e761a93-cc4c-46a8-8c7c-eb3dcc04920d` |
| 诊断 mod | 18,432 B / `D47EE19406013D04C882261C0806E9B8D5899422383917CA3453A656E890BB31` |
| Mods 部署事务 | `20261126T163831Z-bdc8b0cb`（Runtime REPLACE + 诊断 ADD），后续 `20261126T172132Z-5ef63206`（诊断 DLL REPLACE） |
| S1（D2） | **PASS**，0 records，mainTid/loaderTid/firstTickTid=1 |

**S2 失败（归属未证明）**

- 新建隔离档 `P22Farm`，产生两个存档（Day 1 / Day 2）；读档时执行了普通读档。
- 轨迹出现 `AttemptCreated`（mode 6）→ `NewGameEntry|NotLoadAttempt` → 大量 `InProgress`（mode 6）
  → `CompletionAccepted`（mode 3）→ `DayEdgeAfterCompletion`，并有：
  ```text
  W|after_completion|590|1|3|1|1|1|1|0|2|1
  W|after_day|590|1|3|1|1|1|1|0|2|1
  ```
- W 表明下一 Tick 的 `Game1.player` / `currentLocation` **可读**、日期 Spring 2 Year 1；这是候选 A 的
  正面信号，但**不能**单独证明 completion 属于本次读档。
- 校验器判 **FAIL**：`EntryMatchesPending=0`；`NewGameEntry` 明确标 `NotLoadAttempt`。早期
  `AttemptCreated` 发生在标题阶段（mode 6），当前 hook 没有把后续 completion 绑定到本次 Load。
- 因此：**S2 FAIL**，不能宣布 `SaveLoaded`/`WorldReady`；S3–S7 停止，未继续写档。

**设备现状**

- 游戏已停止；D2 已安装；`Phase22.Diagnostics` 与 Runtime 已部署；Saves 中有两个 P22Farm 存档。
- 没有卸载、没有 `pm clear`、没有 Root、没有回滚到 D1；备份仍在项目外。
- 外部数据在第一次安装 D1 时被清空，已从备份恢复并校验；第二次安装 D2 未再清空。这是本机
  vivo 安装行为，必须记录，不能假设 `install -r` 一定保留外部数据。

---

## 5. 2.2-C：事件契约状态

**未实现、未公开。** 本轮没有修改 `IModEvents`/`IModContext`，没有新增 `SaveLoaded`/`DayStarted`。
候选时机、线程、次数规则、二进制兼容风险和实现门禁见
[`phase2.2-save-event-contract-decision.md`](../architecture/phase2.2-save-event-contract-decision.md)
（DECISION PENDING，不是实现承诺）。

本轮新增 **host-only 二进制兼容探针**（不改产品 API）：

```text
Compat110 (frozen 1.1.0) -> CompatConsumer -> Compat120 (proposed 1.2.0, OnSaveLoaded appended)
tick_calls=1, consumer_ticks=1
RESULT: PASS (1.1.0 consumer binds the appended 1.2.0 member)
```

它只证明旧 `OnTick` 成员仍可绑定/调用，不证明新成员的语义、线程或次数；后者仍等 S2–S5 设备证据。

需要设备轨迹回答的契约问题：

| 问题 | 当前状态 |
| --- | --- |
| 公开时机是“已完成装载”还是“世界在游戏循环上可供 Mod 使用” | **UNKNOWN**；P.3 静态证据支持“推进点 mode 3 + hasLoadedGame”是装载交接，`OnDayStarted` 晚一帧 |
| 触发线程 | 静态推断为游戏循环；**DEVICE_RUNTIME NOT_RUN** |
| 每次尝试次数 | 设计为 1；合成 1；**真机未测** |
| 回标题/重载 | 设计为 reset 取消、重载新尝试；**真机未测** |
| 新游戏 | P.3 明确 UNKNOWN（`generateNewFarm` 创建/推进未配对） | 
| 取消/失败 | 设计为 0；**真机未测** |
| 普通跨日 | 设计为不增加读档完成；**真机未测** |
| mode 7 | 仪器盲区；需单独边或明确不支持 |

版本决策保持：

- `ModFramework.Runtime` 的 `AssemblyVersion` = **1.0.0.0**（旧 Mod 绑定身份不变）。
- Framework API = **1.1.0**（`GameLaunched`/`Tick`）。
- 若未来新增 `SaveLoaded`，API 版本是否升到 1.2.0 是单独决策；本轮不承诺。
- 旧 Mod 二进制兼容在本轮 Loader 回归中仍通过（`phase20_legacy_binary_compat`），但没有新增 API，
  因此不能据此声称“新事件 API 已兼容”。

---

## 6. 回归门禁（本轮实跑）

| 命令 | 退出码 | 结果 | 日志 |
| --- | ---: | --- | --- |
| `dotnet run --project Tools/tests/PrototypeTests/... -c Release` | 0 | **106/106** | `.tmp/phase2.2-a/logs/prototype-reader.log` |
| `dotnet build Tools/tests/InjectorTests` + 运行 | 0 / 0 | **29/29** | `.tmp/phase2.2-a/logs/injector-tests.log` |
| `python Tools/tests/test_loader.py --dotnet <SDK> --refs <65>` | 0 | driver **53/53**；host **552/552**；legacy compat PASS | `.tmp/phase2.2-a/logs/test_loader.log` |
| `python Tools/tests/test_mod_pipeline.py --dotnet <SDK> --refs <65>` | 0 | **39/39** | `.tmp/phase2.2-a/logs/test_mod_pipeline.log` |
| `python Tools/tests/test_modded_build.py` | 0 | **55/55** | `.tmp/phase2.2-a/logs/test_modded_build.log` |
| `python Tools/tests/test_ci_offline.py` | 0 | **13/13** | `.tmp/phase2.2-a/logs/test_ci_offline.log` |
| `python Tools/check_phase22_trace.py --self-test` | 0 | **11/11**（S1–S7、缺口、错误完成形状、缺 mainTid、W 快照） | 本轮实跑输出 |
| `dotnet ... CompatHarness.dll <CompatConsumer.dll>` | 0 | **1/1 PASS**（1.1.0→1.2.0 追加成员，旧 OnTick 仍可调用） | `.tmp/phase2.2-a/logs/compat-ci-run.log` |
| `python Tools/tests/test_apk_admission.py` | 0 | **16/16** | `.tmp/phase2.2-a/logs/test_apk_admission.log` |
| `python Tools/verify_diagnostic_apk.py ...` | 0 | **16/16** | `.tmp/phase2.2-a/logs/apk-verify-final2.json` |
| `python Tools/tests/test_p114_probe.py` | 0 | **46/46** | `.tmp/phase2.2-a/logs/test_p114_probe.log` |
| `powershell ... test_device_precheck.ps1` | 0 | **10/10** | `.tmp/phase2.2-a/logs/test_device_precheck.log` |
| `powershell ... test_deploy_safe.ps1` | 0 | **101/101** | `.tmp/phase2.2-a/logs/test_deploy_safe.log` |
| `powershell ... test_deploy_mods_safe.ps1` | 0 | **76/76**（29 个夹具设备；Saves/keystore/APK sentinel 未变；负向控制命中） | `.tmp/phase2.2-a/logs/test_deploy_mods_safe.log` |
| `python Tools/privacy-scan.py` | 0 | `RESULT: OK` | `.tmp/phase2.2-a/logs/privacy-scan.log` |
| `git diff --check` | 0 | 无输出 | — |

**未跑 / NOT_RUN**：设备/模拟器、ADB 安装/部署、Saves 读写、真实存档、mode 7 真机、新游戏真机、
多人、GitHub Actions（本轮改动未 push）、`final/` 发布。

### 7.1 收尾检查

```text
git status --short
 M .github/workflows/ci.yml
 M README.md
 M Tools/README.md
 M Tools/build_modded_apk.py
 M Tools/prototype/WorldReady/TargetBridgeEmitter.cs
 M Tools/tests/PrototypeTests/Program.cs
 M Tools/tests/PrototypeTests/TargetCheck.cs
 M app/build.gradle.kts
?? Mod/Phase22.Diagnostics/
?? Tools/prototype/WorldReady/DiagnosticRingReader.cs
?? Tools/prototype/WorldReady/DiagnosticTrace.cs
?? Tools/verify_diagnostic_apk.py
?? Tools/check_phase22_trace.py
?? Tools/tests/Compat110/
?? Tools/tests/Compat120/
?? Tools/tests/CompatConsumer/
?? Tools/tests/CompatHarness/
?? docs/audit/phase2.2-report.md
?? docs/audit/phase2.2-b-device-runbook.md
?? docs/architecture/phase2.2-save-event-contract-decision.md

git diff --check   -> exit 0，无输出
```

未跟踪项均为本轮源码/报告；没有 APK、程序集、密钥、存档或设备日志进入仓库。`.tmp/phase2.2-a/`
保存构建中间物、日志、APK 副本与部署集，均在 gitignore 内。诊断 APK 的稳定副本在
`.tmp/phase2.2-a/outputs/app-diagnostic-debug.apk`（附 `SHA256SUMS.txt`）；设备部署集在
`.tmp/phase2.2-a/diagnostic-mods/`（附 `SHA256SUMS.txt`）。机器可读汇总在
`.tmp/phase2.2-a/outputs/evidence-manifest.json`（git_head、SDK、target/final DLL、A/B/C/D、
读取器、测试计数与四项判定）。

---

## 7. 改动范围

本轮新增/修改（未 commit）：

| 文件 | 作用 |
| --- | --- |
| `Tools/prototype/WorldReady/TargetBridgeEmitter.cs` | 诊断环（32 条）、`Record`/`SetMainThread`、复用已有线程 MemberRef |
| `Tools/prototype/WorldReady/DiagnosticTrace.cs` | 匿名尝试分类器（A/B、重复、reset、跨日、异常、身份耗尽） |
| `Tools/prototype/WorldReady/DiagnosticRingReader.cs` | 目标环解码 + 匿名 identity 映射（设备读取器与宿主测试共用） |
| `Tools/tests/PrototypeTests/Program.cs` | 9 个 Phase 2.2 用例 |
| `Tools/tests/PrototypeTests/TargetCheck.cs` | 新 bridge 字段/方法校验、`--inspect-target` |
| `Tools/build_modded_apk.py` | `--diagnostic-hooks`，先诊断后 Bootstrap，最终反验 |
| `Tools/verify_diagnostic_apk.py` | 从最终 APK 解包反验 D vs A/B/C、包/版本/签名 |
| `Tools/check_phase22_trace.py` | S1–S7 轨迹校验器 + 11 项合成自测（含 W 世界快照解析） |
| `Tools/tests/Compat110/`, `Compat120/`, `CompatConsumer/`, `CompatHarness/` | host-only 1.1.0→1.2.0 接口二进制兼容探针（不发布） |
| `docs/audit/phase2.2-b-device-runbook.md` | 2.2-B 只读预检/备份/安装/部署/S1–S7/回退手册（未执行） |
| `docs/architecture/phase2.2-save-event-contract-decision.md` | 2.2-C 候选时机/门禁/版本决策记录（DECISION PENDING） |
| `app/build.gradle.kts` | `assembleDiagnosticDebug`，独立输出/工作目录 |
| `Mod/Phase22.Diagnostics/` | 只读轨迹读取器（普通 manifest mod） |
| `.github/workflows/ci.yml` | 独立 PrototypeTests 主机步骤 |
| `README.md` | 四节内更新已证实状态与 D 构建/反验 |
| `Tools/README.md` | 新工具/PrototypeTests 计数与部署门禁计数 |
| `AGENTS.md` | 本地当前状态（不入库） |
| `docs/audit/phase2.2-report.md` | 本报告 |

未改：`Mod/ModFramework.Runtime` 公共 API、事件调度器、Bootstrap、Loader 语义、`Tools/ModInjector`
生产注入规则、`final/`、Android 11+ 支持口径、部署脚本。

---

## 8. 限制与未知

- **DEVICE_RUNTIME = 1（仅 S1）**：S1 已 PASS；S2 有轨迹但 **FAIL（归属未证明）**；S3–S7 未执行。
  创建点线程、推进线程、`OnDayStarted` 线程、真实帧序列、reset 覆盖、mode 7、新游戏、取消、多人
  仍有 UNKNOWN。
- **D1 的 `Interlocked` 崩溃已修复**：D2 不再使用 `TraceBusy` 自旋锁；`Record` 只做数组写与线程 ID 读取。
  因此不再声明“自旋锁无 try/finally”的风险，但也失去了跨线程写串行化；当前设备上观察到的
  创建/推进都在主线程（tid=1），跨线程仍未验证。
- 合成夹具不是 `Game1`/`SaveGame`：它复刻创建边/推进边/单一正常 ret 的形状，不复刻真实方法其余 IL。
- 诊断环的线程 ID 只有 20 位；managed thread id 超过 1,048,575 时会截断（本设备 tid=1，远小于此）。
- identity 表是强引用，最多 255 个，运行期不释放；只用于诊断窗口。
- 诊断 mod 在排空到事件时重写整个 trace 文件；如果事件非常密集，I/O 可能影响帧时间；本轮没有设备
  性能数据。
- 诊断 APK 只覆盖 `StardewValley` 1.6.15.24354 / versionCode 239；不外推到其它版本。
- 首次安装 D1 时 vivo 清空了外部 `files`（Mods/.mods-deploy/Saves）；已从项目外备份恢复并校验。
  不能假设 `adb install -r` 一定保留外部数据；每次安装前后都必须重新做备份/哈希核对。
- 本轮没有 commit/push；CI 新增步骤本身 **NOT_RUN**。

---

## 9. 四项判定

### 9.1 诊断候选准入：**PASS（HOST_MODEL + FINAL_APK + 设备 S1）**

证据：D2 APK 构建 exit 0；从 D2 解出程序集 bridge=present、5 个变化方法、10 个 bridge 方法；
A/B/C bridge=absent；包名/版本/签名核对通过；106/106 合成/模型测试；D2 设备 base.apk 哈希一致；
S1 标题空跑 35 s PASS（0 records，mainTid=1）。

边界：**不包含** S2 归属、S3–S7 或公开存档事件。D1 崩溃不计入通过。

### 9.2 设备生命周期证据：**HOLD**

证据：S1 PASS；S2 轨迹有 `CompletionAccepted` 和 W 快照（player/location=1），但
`EntryMatchesPending=0` 且出现 `NewGameEntry|NotLoadAttempt`，校验器判 **FAIL**。P.3 的 HOLD 条件
（创建线程、帧序列、reset 覆盖、mode 7、新游戏、外部写入）仍未全部真机解除。

### 9.3 公开事件准入：**HOLD**

证据：S2 归属未证明；`SaveLoaded`/`WorldReady` 未实现、未公开；“装载完成”与“世界可用”的时机
仍不能用本次真机轨迹区分。只有 S1 与合成/静态通过时不得标 PASS。

### 9.4 发布候选验收：**HOLD**

证据：本轮只交付诊断候选 D2，不是发布包；`final/` 未更新；S2–S7 未完成，没有发布候选验收。

---

## 10. 下一步

**先修仪器，不再写档。** 当前 S2 的早期 `AttemptCreated` 在 mode 6，后续 `NewGameEntry` 标
`NotLoadAttempt`，说明移动端标题 Load 路径没有被当前创建/归属 hook 覆盖。下一步：

1. 静态确认 `SaveGame.Load` → `LoadAfterPermissionCheck` → `getLoadEnumerator` 与
   `loadForNewGame(true/false)` 的实际调用关系；解释为什么设备上没有 `EntryMatchesPending`。
2. 修正创建/归属 hook，或明确该路径不可归属；新增合成负向用例，避免把标题阶段的 attempt
   误当成本次读档。
3. 只重建诊断 APK/读取器，先重跑 S1、S2；S2 PASS 后才恢复 S3–S7。
4. S2 通过前，不实现/不公开 `SaveLoaded`/`WorldReady`，不进入发布候选。

设备已授权但本阶段因 S2 失败主动停止写入；游戏已停止，D2 已安装，备份保留在项目外。
