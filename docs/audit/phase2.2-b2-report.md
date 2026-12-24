# Phase 2.2-B2：存档加载身份归属修复与诊断系统完善

| 项 | 值 |
| --- | --- |
| 日期 | 2026-12-25（+08:00） |
| 分支 / 开工 HEAD | `main` / `202464980020fc2e2643b4f4452b691676e9abf4`（工作区干净，无未提交/未跟踪改动） |
| 远端 `origin/main` / `origin/HEAD` | 与开工 HEAD 相同（`git ls-remote` 只读复核） |
| 目标程序集 | `StardewValley 1.6.15.24354`；9,280,000 B；SHA-256 `587FF5FF…E047`；MVID `573bf1e5-3245-46d6-925a-1c3713afb677` |
| 目标 APK 版本 | `com.chucklefish.stardewvalley` / versionCode `239` / versionName `1.6.15.0` |
| 最终判定 | 诊断候选 D3 **PASS（仅 FINAL_APK 静态 + HOST_MODEL + SYNTHETIC_EXEC）**；真机生命周期证据 **HOLD / NOT_RUN**；公开存档事件 **HOLD（未实现、未公开）**；发布候选 **HOLD** |

> **证据分级**：`CURRENT_STATIC`（本轮对原始/改写后 IL 与仓库源码的只读核查）、`HOST_MODEL`（协调器/分类器主机测试）、`SYNTHETIC_EXEC`（写出合成程序集并真实加载执行）、`FINAL_APK`（从最终 APK 解出程序集反验）、`DEVICE_RUNTIME`（真机运行；**本轮没有**）。
>
> 本轮**没有**进行任何真机安装、卸载、`pm clear`、ADB Server/设备操作、存档创建/读取/修改/删除，也没有 commit/push/触发 Actions。D3 安装、部署读取器与 S1–S7 真机验收属于下一阶段 Phase 2.2-B3，必须等待单独授权。

---

## 0. 结论摘要

| 验收项 | 状态 | 本轮实际证据 | 边界 |
| --- | --- | --- | --- |
| S2 根因 | **PASS** | D2 轨迹 R|271 与从 D2 APK 解出的 `WorldLoading` IL、原始静态调用链互相吻合 | 根因是参数打包错位，不是“根本没有 identity” |
| 身份创建 | **PASS（CURRENT_STATIC/HOST_MODEL/D3 FINAL_APK）** | 创建点 `getLoadEnumerator` 返回值存局部并传入目标桥；读取器按引用身份分配单调 key | 真机新轨迹未测 |
| 身份关联 | **PASS（同上）** | 创建/推进均传实际枚举器引用；推进端点使用局部 loader，不复读全局 | 仅普通读档；新游戏未注册 |
| 异步隔离 | **PASS（HOST_MODEL/SYNTHETIC_EXEC）** | `stale_load_attempt_cannot_steal_new_attempt`、旧 A 不能覆盖/消费 B；目标桥用 Monitor 串行化 | D3 MonoVM 实际调度/线程仍属 DEVICE_RUNTIME NOT_RUN |
| Reset | **PASS（HOST_MODEL）** | 只取消有序 Reset 点上仍为非终态的活动尝试；之后 B 不受影响，Reset 窗口内创建记 UNKNOWN | Reset 自身没有 identity 参数，见 §8 |
| 完成边 | **PASS（主机/合成/静态）** | `MoveNext` 返回后同帧读取 mode/hasLoadedGame，且只接受本尝试 identity、主线程、同 epoch、moved/mode3/loaded 的形状 | 真机运行未测 |
| 重复完成 | **PASS（HOST_MODEL）** | 第二完成 → `DuplicateCompletion`，接受数不增；校验器第二个 `CompletionAccepted` 直接 FAIL | — |
| 未知路径 / Mode 7 | **有界覆盖（UNKNOWN）** | Mode 7 旁路未注入，S7 输出 `INCONCLUSIVE`；未知状态/未知 mode 不能完成 | Mode 7 仍是仪器盲区，未宣称覆盖 |
| MonoVM 兼容 | **PASS（编译 + 目标引用 + D3 IL 静态）** | 新代码无 `Interlocked`；目标桥复用已有 `Monitor::Enter/Exit` MemberRef；诊断 mod 用 65 refs 编译通过 | D3 真机 JIT/AOT 尚未执行 |
| 诊断安全 | **PASS（设计/主机/静态）** | 目标环 32、读取器身份表 255、尝试表 254、trace 记录 4096；显式 dropped/耗尽/读写错误/RecordFaults；锁定快照、节流写盘、异常隔离 | 设备性能/长会话未测 |
| 测试 | **PASS（本地实跑）** | PrototypeTests **124/124**、InjectorTests **30/30**、轨迹校验器自测 **52/52**、web/loader/pipeline 等见 §10 | 主机通过不等同真机 |
| CI 源码门禁 | **PASS（本地离线）** | `test_ci_offline.py` **13/13**；工作流新增/保留 Host、Injector、校验器、条件目标静态改写步骤 | 本轮未 push，远端新 CI **NOT_RUN** |
| D3 诊断 APK | **PASS（构建 + FINAL_APK 静态反验）** | SHA-256 `9103A0F1…AD5`，16/16 反验 PASS，MVID `e500eebe-…53a2` | 仅诊断，不是发布 APK，未安装 |
| 文档 | **PASS** | 本报告、README、Tools/README、契约决策记录按实际更新 | AGENTS 为本地不入库维护说明 |

---

## 1. 本轮基线（开工只读审计）

### 1.1 Git 与 CI

| 查询 | 实际结果 |
| --- | --- |
| `git status --short --branch` | `## main...origin/main`，空输出 |
| `git rev-parse HEAD` | `202464980020fc2e2643b4f4452b691676e9abf4` |
| `git rev-parse origin/main` | 同上 |
| `git ls-remote origin HEAD refs/heads/main` | 均为 `202464980020fc2e2643b4f4452b691676e9abf4` |
| 最近提交 | `2024649`（2026-12-24 23:28:03 +08:00）；更早 `7453b1b`、`4534fc9` 等 |
| 开工改动 | 无未提交、无未跟踪；未执行 reset/clean/checkout/commit/push |

**HEAD 的真实 Actions Run**：`51614842925`（`event=push`，`status=completed`，`conclusion=failure`）。

- `dotnet build + loader host tests`：**success**
- `powershell gates`：**success**
- `offline checks`：**failure**，失败步骤是 `offline suite`（后续步骤 skipped）。本地复现为
  `test_ci_offline.py` 的 `privacy_scan`：`docs/audit/phase2.2-report.md:421` 含 Windows 用户目录绝对路径。
  本轮已将该历史报告行脱敏为 `%USERPROFILE%\Documents\...`，本地 `privacy-scan.py` 恢复 `RESULT: OK`，
  `test_ci_offline.py` 恢复 **13/13**。这是对旧报告隐私泄漏的修复，不改变任何历史测试结论。
- 该 Run 属于**开工 HEAD**；本轮改动未 commit/push，因此本轮改动的远端 CI 仍为 **NOT_RUN**，不拿旧 Run 冒充。

### 1.2 工具链与参考程序集

| 项 | 实测 |
| --- | --- |
| 系统 `dotnet` | 只有 .NET 8.0.4 运行时，`--list-sdks` 为空 |
| 本轮使用 SDK | `D:\Download\DSH\tasks\20261106-p115-recursive-deploy-a1\work\dotnet\dotnet.exe`，SDK **8.0.404** |
| Gradle wrapper | **8.10.2** |
| JDK | Adoptium **11.0.32.1** |
| Android SDK | `%LOCALAPPDATA%\Android\Sdk`；build-tools **35.0.0 / 36.0.0**；platforms android-35/36/36.1 |
| Python | **3.12.10** |
| 密钥库 | `.work/debug.keystore`（既有，未生成新 key） |
| 参考程序集 | 从仓库原始 `assemblies.blob` + `assemblies.arm64_v8a.blob` 重新解到 `.tmp/phase2.2-b2/refs`，共 **65** 个；未使用旧 patched 副本 |

原始 `StardewValley.dll` 独立副本：9,280,000 B / SHA-256
`587FF5FF9C258679004977BBEEC359ABA86649BD3E4860DDCAA428DF8F07E047` /
MVID `573bf1e5-3245-46d6-925a-1c3713afb677` / AssemblyVersion `1.6.15.24354` /
`ModFramework.Bootstrap` absent / `WorldReadyBridge` absent。输入 blobs 未变：
`assemblies.blob` `C8EE504E…EECABD9`、`assemblies.arm64_v8a.blob` `C465D9D4…4CD78`。

---

## 2. S2 失败根因（CURRENT_STATIC + 历史 DEVICE_RUNTIME 证据复核）

### 2.1 直接根因：`WorldLoading` 参数打包顺序错误

D2 的 `Phase21.Prototype.WorldReadyBridge::WorldLoading`（从既有诊断 APK 解出）实际 IL：

```text
IL_0000: Ldc_I4 3
IL_0001: Ldarg_2            ; gameMode
IL_0002: Ldarg_1            ; loadedGame -> 被错误占用了 Record 的 moved 参数
IL_0003: Ldc_I4_0           ; 固定 false -> 被错误当成 loaded
IL_0004: Ldarg_0            ; resetEpoch
IL_0005: Ldarg_3            ; loader
IL_0006: Call Record(int kind, int mode, bool moved, bool loaded, long epoch, object identity)
```

`Record` 的签名是 `(kind, mode, moved, loaded, epoch, identity)`。真实普通读档在
`SaveGame/<getLoadEnumerator>d__123::MoveNext` 的 `loadForNewGame(true)` 路径调用
`loadForNewGame(bool=true)`，因此编码结果恒为 `moved=1, loaded=0`，而不是 `moved=0, loaded=1`。

历史 D2 S2 轨迹 `.tmp/phase2.2-b/03-S2/phase22-trace-S2c.txt` 的关键行：

```text
R|2  |4|1|1|1|1|1|6|0|0|AttemptCreated|
...
R|271|3|0|1|14|1|1|6|1|0|NewGameEntry|NotLoadAttempt
...
R|590|5|1|1|1|1|1|3|1|1|CompletionAccepted|
```

按 `R|seq|kind|attempt|epoch|tid|mainTid|identity|mode|moved|loaded|outcome|refusal` 解读：

- `R|2`：`AttemptCreated`，mode=6，identity=1，创建线程 tid=1（== mainTid）。
- `R|271`：`kind=3`（`loadForNewGame` 入口观察），tid=14（工作线程），**identity 仍为 1，与创建对象一致**；
  它实际带着 `loadedGame=true`，但因桥的错位被解成 `moved=1, loaded=0`。
- `DiagnosticTrace.WorldLoading` 的第一条判断是 `if (!ev.Loaded) return NewGameEntry / NotLoadAttempt`，
  于是在身份检查之前提前返回，没有产生 `EntryMatchesPending`。
- `R|590` 的完成边来自推进点局部 loader（identity=1），mode=3/moved=1/loaded=1，说明世界确实装载；
  但 S2 要求有可证明归属的 entry 记录，旧轨迹因此被 `check_phase22_trace.py`（schema 1 原规则）判 **FAIL**。

**复现命令（只读）**：

```powershell
python Tools/check_phase22_trace.py `
  --trace .tmp/phase2.2-b/03-S2/phase22-trace-S2c.txt --scenario S2
# status: FAIL; records: 592; FAIL S2 expected 1 matching entry, got 0
```

**结论**：S2 不是 `getLoadEnumerator` 没有绑定/读取器没有识别同一对象；同一对象在 creation 与 entry
的 identity 都是 1。直接缺陷是**目标桥把 loadedGame 放进了 moved 位**，使分类器误判为 NewGameEntry。
修复为 `mode=arg2; moved=false; loaded=arg1; epoch=arg0; identity=arg3`，并由 `TargetCheck` 在 D3 的
最终 DLL 上再次硬断言；D3 解出 IL 已是 `Ldc_I4 3 / Ldarg_2 / Ldc_I4_0 / Ldarg_1 / Ldarg_0 / Ldarg_3`。

### 2.2 不在本阶段修复、但已被静态确认的边界

- `loadForNewGame(bool)` 没有携带创建它的枚举器/task 身份。工作线程里重新读取全局 `currentLoader`
  仍不能证明“是哪一个 Task 调用”，所以它只作为**非拥有观察点**；观测到的 loader 身份不改状态机。
- Mode 7 的 `UpdateTitleScreen` saveMode 分支仍绕过 `UpdateTitleScreenDuringLoadingMode`，见 §6.3。
- 新游戏走 `Utility.generateNewFarm` + `loadForNewGame(false)`，没有进入 `getLoadEnumerator` 创建钩子，
  本轮明确不注册新游戏 attempt，保持 UNKNOWN。
- `ResetGameStateOnTitleScreen` 没有尝试 identity 参数；本设计按锁定顺序解释 Reset，不能证明是哪一个 Reset，
  对窗口内创建标 UNKNOWN，而不是清空整个身份表。

---

## 3. 静态调用链（CURRENT_STATIC，原始 1.6.15.24354）

> 位置口径：本轮 `AuditProbe` / `IlProbe` 输出的 `IL_XXXX` 为 Cecil 指令序号（与 P.3 报告一致），
> 不是 PE 文件字节偏移。`body ins/EH` 为 Cecil 读到的指令数/异常处理器数；IL 位置已写入
> `.tmp/phase2.2-b2/logs/audit-*.txt` 可复核。

| 阶段 | 方法（真实签名） | 作用 / 关键 IL | 线程（静态；历史 D2 运行时） | 是否拥有身份 |
| --- | --- | --- | --- | --- |
| 请求入口 | `static void SaveGame::Load(string file, bool emergency, bool backup)`，22 IL，0 EH | IL_0005–0009 保存 `tempFilename/tempLoadEmergencySave/tempLoadBackupSave`；IL_0010–0020 把 `ldftn LoadAfterPermissionCheck` 交给 `MainActivity::PromptForPermissionsIfNecessary(Action)` | 调用线程 → 权限回调线程；D2 创建记录 tid=1（mainTid） | 否（仅转发） |
| 权限后/创建点 | `static void SaveGame::LoadAfterPermissionCheck()`，157 IL，2 EH | IL_0038 `Game1.set_gameMode(6)`；IL_0151–0154 `ldloc_0/1/2; call getLoadEnumerator`；IL_0155 `stsfld currentLoader`；IL_0156 `ret`。EH：Catch try `[73..129)` handler `[129..146)`；Finally try `[73..146)` handler `[146..151)`；创建点不在受保护区 | 回调线程；D2 S2 tid=1 | **是（唯一创建/注册点）**：P3/D3 注入在 IL_0154 后把 factory 返回值收入局部 V7，先读 epoch/mode，再传 `LoadEnumeratorCreated`，原 `stsfld` 写同一 V7 |
| 工厂 | `static IEnumerator<int> SaveGame::getLoadEnumerator(string, bool, bool)`，12 IL，0 EH | IL_0000–0001 `ldc.i4.0; newobj <getLoadEnumerator>d__123::.ctor(int)`；IL_0003–0010 写 `file/loadEmergencySave/loadBackupSave`；IL_0011 `ret` | 调用线程 | **创建实际枚举器对象**；每次调用返回新的状态机实例 |
| 异步读档任务 | `SaveGame/<getLoadEnumerator>d__123::MoveNext()`，instance bool，1994 IL，71 locals，17 EH | IL_0068–0090 创建 `DisplayClass123_1` 与 `Task(new Action(DisplayClass123_1::<getLoadEnumerator>b__1))` 存入本枚举器字段 `<readSaveTask>5__3`；IL_0095 `ModHooks.StartTask(task,"Load_ReadSave")`（返回值 pop）；IL_0121–0131 读失败设置 mode 9 并 `ret false`；IL_0226–0231 本地联机分支直接 `ldsfld Game1.game1; ldc.i4.1; callvirt loadForNewGame(true)`；IL_0233–0249 普通分支用缓存 `<>c::<>9__123_2` `new Task(Action)` 存入 `<readSaveTask>5__3` 并 `StartTask(...,"Load_LoadForNewGame")`；IL_0252–0259 yield 24；IL_0275–0288 fault 日志后 `throw`；IL_1848–1849 `ldc.i4.3; call set_gameMode(3)`（成功交接，归零 ticks）；IL_1910–1913 读 CancelToTitle 时 ExitToTitle；IL_1981–1993 yield 100 后最终 `ret` | `MoveNext` 在游戏循环线程；两个 `Task` 的工作线程由 `Task` 调度（D2 entry 记录 tid=14，mainTid=1） | 枚举器对象本身由工厂创建；普通路径的 `<>c::<getLoadEnumerator>b__123_2` **不捕获枚举器、无身份字段**，所以它的 `loadForNewGame` 入口不能反推 attempt；推进点的局部 loader 才拥有推进归属 |
| 任务闭包 | `SaveGame/<>c::<getLoadEnumerator>b__123_2()`（7 IL，0 locals，0 EH）；`<>c` 为缓存单例 | IL_0000–0002 设 InvariantCulture；IL_0003–0005 `ldsfld Game1.game1; callvirt loadForNewGame(true)`；无 `d__123` 参数/闭包引用 | ThreadPool 工作线程（D2 tid=14） | 否（只观察；禁止在 async 线程用全局 currentLoader 推断旧任务身份） |
| 非拥有入口观察 | `instance void Game1::loadForNewGame(bool loadedGame)`，325 IL，14 locals，3 EH | IL_0000 起为实际世界构建；IL_0296–0297 `ldc.i4.1; stsfld hasLoadedGame`；不写 gameMode、不调用 OnDayStarted；凡 `loadForNewGame` 的 8 个调用者都在扫描中（见 §3.2） | 普通读档 Task 工作线程；本地联机分支主线程；新游戏/Intro/TitleMenu 各自调用线程 | **否（明确降级）**：注入只记录 epoch/loadedGame/mode/currentLoader/tid；分类器即使 identity 匹配也只出 `EntryMatchesPending`，不改变 pending、不完成、不创建 |
| 标题模式分派 | `instance void Game1::UpdateTitleScreen(GameTime)`，164 IL，0 EH | IL_0000–0005 `get_gameMode()-6` switch 3 个出口：IL_0007–0009 mode6 → `UpdateTitleScreenDuringLoadingMode`；IL_0010–0013 mode7 → `ldsfld currentLoader; callvirt MoveNext; pop; ret`；IL_0125–0163 其他标题/新游戏逻辑，其中 IL_0145–0149 `generateNewFarm(IsClient); stsfld currentLoader; setGameMode(6)` | 游戏循环主线程 | mode6 走有身份推进点；mode7 分支是旁路盲区；新游戏由 generateNewFarm 自己驱动、未注册 |
| 有效推进/成功边 | `instance void Game1::UpdateTitleScreenDuringLoadingMode()`，32 IL，0 EH | IL_0000–0011 清音乐请求；IL_0012–0013 `ldsfld currentLoader; brfalse END`；IL_0014–0015 `ldsfld currentLoader; callvirt IEnumerator::MoveNext()`；IL_0016 `brtrue END`；失败 IL_0017–0018 `ldnull; stsfld currentLoader`；IL_0019–0023 若 mode==3 再 setGameMode(3)+fade；IL_0031 ret | 游戏循环主线程；D2 推进 tid=1 | **是（推进/完成拥有者）**：注入把 IL_0012 装入局部 L，`MoveNext` 改调局部 L（IL_0014 变 `ldloc L`），返回后在同一调用帧用同一 L + 当前 mode + `hasLoadedGame` 调 `LoadAdvanced`；不重读全局。只有该 L 的 identity 与活动 attempt 相同、moved/mode3/loaded 真、主线程、同 epoch 才可完成 |
| 日初始化辅助 | `static void Game1::OnDayStarted()`，114 IL，3 EH，唯一正常 ret IL_0113 | 主调用点 `Game1::_update` IL_1502–1506（`gameMode==3 && gameModeTicks==1`）；另一调用点 `set_activeClickableMenu` IL_0046 | 主线程（静态；D3 要测）；D2 S2 day edge tid=1 | **否**：注入保留为 `DayCompleted` 观察，读 mode/hasLoadedGame/currentLoader；分类器只记 `DayEdgeAfterCompletion/CannotComplete`，绝不完成装载；跨日/菜单关闭都可能触发 |
| 循环 | `Game1::_update(GameTime)`（Call UpdateTitleScreen IL_1434；mode6 跳过 IL_1463–1465；mode3/ticks==1 → OnDayStarted IL_1500–1506）；`instance void GameRunner::Update(GameTime)`，319 IL，3 EH | GameRunner.Update 是 Phase2.0 Tick 注入点（方法头一条 `Bootstrap.Tick()`）；只作游戏循环线程参照，不读取/推断加载 attempt | 主线程 | 否（Tick 仅设 mainTid/观察世界） |
| Reset | `instance void Game1::ResetGameStateOnTitleScreen()`，instance void，543 IL，1 EH；调用者由 IL_0000 注入 | IL_0000 前 ResetBegan；IL_0006–0007 `ldc.i4.0; stsfld SaveGame.CancelToTitle`；IL_0025–0026 `set_gameMode(0)`；IL_0087–0088 `ldnull; stsfld Game1.currentLoader`；IL_0192–0193 `ldc.i4.0; stsfld hasLoadedGame`；唯一正常 ret IL_0542 前 ResetCompleted（原 EH 半开边界随钩子移动） | 标题/退出路径主线程（未测全部） | **不直接拥有 attempt**：Reset 方法没有 attempt 参数；D3 读取器在同一目标锁的顺序上，仅把 Reset 时仍为非终态的活动 attempt 置 CANCELLED/SUPERSEDED 规则；已完成/失败终态不变；ResetBegan→ResetCompleted 窗口内创建记 UNKNOWN，不误删之后新尝试 |
| 失败/错误处理 | `static void SaveGame::HandleLoadError(string,bool,bool,bool)`，91 IL，1 EH；`MoveNext` 内 fault/exception 分支 | `HandleLoadError` IL_0064 调 `getLoadEnumerator`，但全模块扫描 **0 个调用者**（死代码），不写 `currentLoader`；真正的失败边是 `MoveNext` IL_0124 `set_gameMode(9)` + `ret false`（fault 时 IL_0288 `throw` 跳出，推进钩子不执行） | 失败边在 MoveNext 驱动线程；异常路径不执行正常 ret | 失败/异常不产生成功；若 mode9/`!moved`，分类器进入 FAILED 并清 pending；`HandleLoadError` 不注册 attempt |
| 新游戏 | `static IEnumerator<int> Utility::generateNewFarm(bool)`（allocates `<generateNewFarm>d__340`）；`Utility/<generateNewFarm>d__340::MoveNext()` | `UpdateTitleScreen` IL_0146 调 `generateNewFarm` 后 `stsfld currentLoader`；nested MoveNext IL_0027 读 `loadForNewGame` 字段，IL_0030 `ldc.i4.0`，IL_0031 `loadForNewGame(false)`，IL_0042 `set_gameMode(6)` | 标题/新游戏主线程与 nested iterator 驱动 | **不在本阶段归属范围（UNKNOWN）**：没有 `getLoadEnumerator` 创建钩子身份；`loadForNewGame(false)` 只得到非拥有 NewGameEntry；后续若推进 generateNewFarm 枚举器，没有注册 identity → 不能完成任何读档 attempt |
| Mode 7 | `Game1::UpdateTitleScreen` IL_0010–0013 | `ldsfld currentLoader; callvirt MoveNext; pop; ret`，绕过 `UpdateTitleScreenDuringLoadingMode`；不调用 `LoadAdvanced`，不读取 moved/loaded 结果 | 主线程（若被驱动） | **盲区**：本阶段不改 `UpdateTitleScreen` 的 mode7 分支（避免扩大注入面）；S7 轨迹无 Advance 时校验器只给 `INCONCLUSIVE`，绝不根据 Tick 全局 mode 采样补完成 |

### 3.1 所有关键成员引用扫描（原始程序集）

| 成员 / 调用 | 核查结果 |
| --- | --- |
| `SaveGame::getLoadEnumerator` 调用点 | **2**：`LoadAfterPermissionCheck` IL_0154（真实普通读档创建）；`HandleLoadError` IL_0064（0 调用者的错误路径，且不写 currentLoader） |
| `Game1::currentLoader` 全部引用 | **11**：`emergencyBackup` Ldsfld×3 + Stsfld IL_0009；`UpdateTitleScreen` Ldsfld IL_0010 + Stsfld IL_0147（新游戏 generateNewFarm）；`UpdateTitleScreenDuringLoadingMode` Ldsfld IL_0012/0014 + Stsfld IL_0018（失败清理）；`ResetGameStateOnTitleScreen` Stsfld IL_0088（置 null）；`LoadAfterPermissionCheck` Stsfld IL_0155（真实创建） |
| `Game1::hasLoadedGame` 全部写入 | **2**：`loadForNewGame` IL_0296–0297 写 true；`ResetGameStateOnTitleScreen` IL_0192–0193 写 false；其余 3 处仅读（OnLocationChanged/Farmer.Equip/Building.Update） |
| `Game1::_gameMode` 原始写入 | 仅 `set_gameMode(Byte)`（属性 setter，36 IL，写 `_gameMode` IL_0032，写 `gameModeTicks=0` IL_0033–0034；相同值早退）与 `setGameMode(Byte)`（52 IL，无条件写 `_gameMode` IL_0008，不改 ticks）。`set_gameMode` 调用点 17 个，包括 LoadAfterPermissionCheck IL_0038、MoveNext IL_0124/IL_1849、Reset IL_0026、Program.handleException IL_0006/0094；`setGameMode` 调用点 12 个（标题/退出/AfterLoadContent/UpdateTitleScreen×3/DuringLoadingMode IL_0023/onFadeToBlackComplete/DebugCommands/TitleMenu×3） |
| `SaveGame::CancelToTitle` 写入 | **1**：`ResetGameStateOnTitleScreen` IL_0007 写 false；其余为读点（MoveNext 8 处，getSaveEnumerator 6 处），模块内没有置 true 的写者；外部反射/Mod 置 true 的绕过路径按 UNKNOWN，不伪造完成 |
| `loadForNewGame(bool)` 8 个调用者 | `LoadNewGameFromCharacterCustomization` IL_0002；`SaveGame/<>c::<getLoadEnumerator>b__123_2` IL_0005；`SaveGame/<getLoadEnumerator>d__123::MoveNext` IL_0231；`Utility/<generateNewFarm>d__340::MoveNext` IL_0031；`Intro::tick` IL_0107；`FarmhandMenu/FarmhandSlot::Activate` IL_0006；`TitleMenu::receiveKeyPress` IL_0080；`TitleMenu::createdNewCharacter` IL_0021 — 说明它被读档/新游戏/教学/联机混用，绝不能单独当读档完成 |
| `OnDayStarted` 调用者 | 2：`Game1::_update` IL_1506（换日/读档后）；`Game1::set_activeClickableMenu` IL_0046（菜单关闭路径）— 所以日边只能辅助，不能单独归属读档 |

### 3.2 线程关系（静态 vs 已观测）

- **创建**：`SaveGame.Load` 经权限回调进入 `LoadAfterPermissionCheck`，创建和 `stsfld currentLoader` 在同一线程；
  D2 S2 轨迹观测 tid=1（mainTid=1），但权限回调在其它路径的线程仍未在本轮真机验证。
- **推进/完成**：`GameRunner.Update → Game1._update → UpdateTitleScreen → UpdateTitleScreenDuringLoadingMode → MoveNext`
  在游戏循环线程；D2 S2 的 586 条 InProgress 与 CompletionAccepted 记录 tid=1。完成钩子与 `MoveNext` 返回处于
  同一方法/同一帧/同一局部 loader，中间只有无重入的计数/读取指令（mode/hasLoadedGame）。
- **异步 loadForNewGame**：`<>c::<getLoadEnumerator>b__123_2` 不捕获 d__123；Task 的 `loadForNewGame(true)` 在
  D2 S2 为 tid=14。该入口持久观察只记 `moved=0, loaded=1, identity=currentLoader`，不改变状态机；旧任务
  迟到时即便读到新 currentLoader，也不可能完成或覆盖新 attempt。
- **完成候选的线程权威**：D3 `DiagnosticTrace` 要求 `MainThreadId != 0` 且 Advance/Completion 的 tid 等于
  mainTid；否则 `WrongThreadAdvance` 且不完成。D2 旧轨迹没有这个校验，D3 schema 2 才加入；真实 D3 跨线程
  证据仍为 `NOT_RUN`。

---

## 4. 身份归属设计（选择与比较）

### 4.1 方案比较

| 方案 | 结论 | 原因 |
| --- | --- | --- |
| 只比较全局 `Game1.currentLoader` / 枚举器引用来猜旧 Task | **拒绝** | P3 反例：A 延迟到 t3 时读到的已是 B 的 `currentLoader`；旧任务与新尝试无因果链；D2 S2 的 entry/advance 证明全局观察不能代替局部传递 |
| 给编译器生成的 `d__123` 强加 attempt 字段或改 async 闭包 | **不采用** | 需要改更多游戏状态机/闭包方法，扩大注入面；对 1.6.15.24354 的私有 state machine 形状绑定过深，超出本阶段最小诊断修复 |
| **创建点局部身份 + 有界强引用对象身份表 + 分类器状态机** | **采用** | 创建钩子在 `getLoadEnumerator` 返回后、原 `stsfld` 前把同一局部对象传入；目标桥只传输该引用；`DiagnosticRingReader` 用 `ReferenceEquals`（无哈希/无弱引用）映射匿名 key；分类器在创建时一次性绑定 attemptId 与 identityKey；推进/Reset/跨日均按这个绑定解释 |
| 任务/线程局部传入 | 不可用 | `loadForNewGame` 在独立 `Task` 闭包上、无参数；强行把 `AsyncLocal`/桌面 API 带入裁剪 MonoVM 风险高且没有现成目标引用 |

### 4.2 对象身份、生命周期、并发、容量

- **不混淆**：身份是 `getLoadEnumerator` 返回的真实对象引用；读取器只用 `ReferenceEquals` 比较，
  不把 `GetHashCode`、`ToString`、类型名、地址或存档名当身份；匿名 key 单调分配且**不重用**。
- **释放后残留**：读取器最多持有 255 个强引用直到进程结束（只诊断窗口），对象不会在表内被回收重用；
  目标环槽位被覆盖时旧引用才释放，但读取器若尚未分配过 key，其 `Dropped>0` 会使证据 FAIL；若已分配 key，
  读取器仍持强引用，旧对象不可能以新地址/新引用重新变成“新 attempt”。不依赖 `ConditionalWeakTable`/弱引用。
- **并发创建/推进**：目标桥 `Record` 使用目标模块已有的 `System.Threading.Monitor::Enter(Object, Boolean&)`
  与 `Monitor::Exit(Object)` 串行化整个“读 Seq→写 Ring/Identities→Seq+1”；读取器在 `SyncRoot` 同一监视器下
  读取 Seq+最多 32 槽并复制事件，避免撕裂；单消费者分类器按序处理。合成并发夹具 4 线程写入后 seq=17、
  identityCount=4、dropped=0、RecordFaults=0。
- **表容量/耗尽**：对象身份表固定 255；满后 `IdentityExhausted++` 并返回 key 0，不淘汰、不回绕、不复用。
  attempt 表固定 254（id 1..254）；耗尽时新创建拒绝、现有 pending 置 UNKNOWN、状态机停止成功判定，
  校验器心跳 `identityExhausted>0` 或 `AttemptIdentityExhausted` 直接 FAIL。
- **旧引用不能重新获得身份**：同一 identityKey 再次 creation → `DuplicateCreation`，保留原 attempt 状态；
  终态（COMPLETED/CANCELLED/SUPERSEDED/FAILED/UNKNOWN）永不回到 pending，旧 advance 只能是 Foreign/无 pending。
- **并发表实现不是桌面 API 假设**：目标桥和方法成员引用全部复用/针对目标程序集已验证的 BCL 引用，
  没有 `Interlocked`、没有 `System.Linq`、没有 `FileInfo/DirectoryInfo`、没有反射目标内部状态。

### 4.3 `loadForNewGame(bool)` 的最终角色

分类器 `WorldLoading` 只产生观察记录：

- `loadedGame=false` → `NewGameEntry|NotLoadAttempt`，不创建/不取消/不消费；
- `loadedGame=true` 且当前 loader 注册且与活动 pending/epoch 相同 → `EntryMatchesPending`，**只是非拥有观察**；
  不改 pending、不改状态、不产生完成；
- loader 身份不匹配/未知 → `EntryIdentityMismatch/EntryWithoutPending/EntryUnknownIdentity`，记录失败证据；
- 该入口不创建 attempt、不覆盖 pending、不替换枚举器身份、不单独认定普通读档成功；新游戏归属不在本阶段解决。

---

## 5. 状态机

### 5.1 状态与合法转换

| 状态 | 含义 | 合法进入 | 合法离开 | 终态 |
| --- | --- | --- | --- | --- |
| `NONE` | 全局控制记录（Reset/NewGameEntry 等无 attempt） | — | — | — |
| `CREATED` | 已接收创建事件、尚未注册 identity 的瞬态 | 新 creation 分配 attemptId | 同一创建处理内完成绑定 → `REGISTERED` 或 Reset 窗口 → `UNKNOWN` | 否 |
| `REGISTERED` | identity 已绑定、拥有活动 pending | `AttemptCreated`（仅新 identity/新 attemptId、Reset 外） | 首次有效 Advance → `ADVANCING`；直接成功边 → `ADVANCING→COMPLETED`；title mode0 → `CANCELLED`；失败/异常 → `FAILED`；新 creation → `SUPERSEDED`；Reset → `CANCELLED` | 否 |
| `ADVANCING` | 已由本身份推进且仍非终态 | 首次 `moved=true, mode=6`；完成边先经过 ADVANCING | 可继续同 mode6（重复 InProgress）；成功边 → `COMPLETED`；mode0 → `CANCELLED`；`!moved`/错误 mode → `FAILED/UNKNOWN`；Reset → `CANCELLED`；新创建 → `SUPERSEDED` | 否 |
| `COMPLETED` | 本身份恰一次成功完成 | 仅活动 attempt、`moved=1, mode=3, loaded=1`、主线程、epoch 同创建 | 无（终态）；后续 Advance → `DuplicateCompletion/AdvanceAfterCompletion`；Reset 不改状态；日边仅辅助 | **是** |
| `CANCELLED` | 被 Reset/title-mode 取消 | 只对活动非终态 | 无（终态）；后续 Advance 拒绝 | **是** |
| `SUPERSEDED` | 被更新的创建替换 | 创建 B 时仅前一个仍活动非终态 A | 无（终态）；A 迟到不能完成/消费/覆盖 B | **是** |
| `FAILED` | 观察到的失败/结束边 | `!moved`、mode9、mode3 无 loaded 等 | 无（终态）；重载需新 identity/新 attemptId | **是** |
| `UNKNOWN` | 证据不足/错误/未观测或 Reset 窗口 | identity 缺失/耗尽、Reset 窗口创建、未知 mode、跨 epoch 等 | 无（终态）；不会自动补全，不能产生成功 | **是** |

严格不变量：

1. 每个有效 attemptId 只绑定一个 identityKey；identityKey 永不重新分配给新 attempt。
2. 只有活动状态（REGISTERED/ADVANCING）且 identity、epoch、主线程、形状全部满足才产生 `CompletionAccepted`；
   成功后状态 COMPLETED，第二成功边 `DuplicateCompletion`，接受计数不增。
3. Reset 只置其时仍为非终态的活动 attempt 为 CANCELLED；已完成/失败终态不变；之后创建的新 attempt 不受影响；
   ResetBegan/ResetCompleted 之间创建 → UNKNOWN/FAIL，不活动、不能完成。
4. 旧 A 的所有迟到边只能得到 `ForeignAttempt`/`AdvanceWithoutPending`/`DuplicateCompletion`/`AdvanceAfterCompletion`
   等拒绝；不能修改 B 的 pending、identity、状态或完成计数。
5. 丢失 identity（key0/未知 key）与容量耗尽不生成成功；校验器将身份不匹配、重复 creation、错误线程、overflow/耗尽、
   未知状态和缺失 ResetCompleted/心跳都判 FAIL；S7 无覆盖路径仅 INCONCLUSIVE。

### 5.2 关键记录与 schema 2

- `R|seq|kind|attempt|epoch|tid|mainTid|identity|mode|moved|loaded|outcome|refusal|state`（14 字段）。
- `H` schema 2 在旧 12 个计数后追加 `logDropped|recordFaults|duplicateCreations|wrongThreadAdvances|
  staleAdvances|failedAttempts|unknownTransitions`（总计 20 字段）。
- `W|phase|seq|attempt|mode|loaded|playerPresent|locationPresent|year|season|day|mainTid|currentTid`（13 字段）。
- 旧 schema 1 读取/校验语义保持原样（13 字段 R、12 字段 H/W）；旧 D2 trace 仍 FAIL，不静默升级。

---

## 6. 成功边界、Mode 7 与 World Snapshot

### 6.1 完成边界（装载交接）

`UpdateTitleScreenDuringLoadingMode` 的 `MoveNext` 返回后，注入在同一方法/同一帧把局部 loader 交给
`LoadAdvanced(loader, moved, mode, hasLoadedGame)`；分类器要求：

- 该局部 identity 对应活动 pending，且 epoch 与创建时相同；
- 事件发生在已记录的 main thread（mainTid 由首个 Tick 设置；未设则失败）；
- `moved=true, mode=3, hasLoadedGame=true`（mode 由成功路径 `set_gameMode(3)` 在本次 MoveNext 内写入）；
- 本 attempt 尚未 COMPLETED；成功后状态 COMPLETED 且只接受一次。

这只是**装载交接完成**的候选证据，不等于世界初始化完成（`OnDayStarted` 晚一帧，另有菜单关闭调用者），
更不等于公开 `SaveLoaded/WorldReady`。`OnDayStarted` / `DayCompleted` 永远不能直接完成 attempt。

### 6.2 其它边

- 普通跨日：`OnDayStarted` 只在 attempt 已 COMPLETED 后产生 `DayEdgeAfterCompletion`（主线程），不增加完成数；
  未完成时 `DayEdgeCannotComplete`；无 attempt 时 `DayEdgeNoAttempt`；错误线程 `DayEdgeWrongThread` 且失败。
- 取消：mode0/moved=true → `Cancelled`，状态 CANCELLED、pending 清空；`SaveGame.CancelToTitle` 模块内不可置 true，
  外部置 true 的绕过路径未观测，按 UNKNOWN/不完成。
- 重复完成：COMPLETED 后再次成功形状 → `DuplicateCompletion`；非成功推进 → `AdvanceAfterCompletion`。
- 失败/异常：`MoveNext` fault 在 IL_0288 抛出，推进钩子不会执行；mode9/`!moved` 进入 FAILED；之后重载需要新对象。

### 6.3 Mode 7 覆盖范围

`UpdateTitleScreen` IL_0010–0013 的 mode7 分支直接 `currentLoader.MoveNext(); pop; ret`，不经过
`UpdateTitleScreenDuringLoadingMode`，所以 D3 **没有** mode7 推进/结果记录，也没有在 mode7 上新增钩子。
若读档终结落在 mode7，D3 只能由 S7 校验器判 `INCONCLUSIVE`；禁止用 Tick 采样全局 `gameMode` 补造完成事件。
`UnknownAdvanceMode`（若未来出现 mode7 推进记录）也只会转 UNKNOWN/FAIL，不会成功。

### 6.4 World Snapshot（W）与三概念区分

读取器在 completion 后的下一 Tick 写 `after_completion`，在 day edge 后下一 Tick 写 `after_day`。schema 2 追加
`currentTid`（实际 Tick 线程）。只读：`Game1.player`/`currentLocation` 是否存在、`year/season/dayOfMonth` 整数；
**不记录**玩家姓名、农场名、存档路径/名字/正文、私人内容；诊断读取本身不写游戏字段。三个概念：

| 概念 | 证据 | 不能替代 |
| --- | --- | --- |
| 装载交接完成 | 本 attempt 的 `CompletionAccepted`（局部 identity + moved/mode3/loaded + mainTid + epoch） | 世界是否可读/日初始化是否完成 |
| 世界初始化完成 | 主线程 `DayEdgeAfterCompletion`（辅助） | 读档完成唯一性（菜单关闭也能触发 OnDayStarted） |
| 世界已可读取 | 下一 Tick 的 W 快照（playerPresent/locationPresent/日期合法、currentTid） | 历史归属（仍由 completion 的 attempt 关联 W 的 seq/attempt 校验） |

S2 目前只把缺失 `after_completion` 或 player/location/date 不合法列为 warning（不伪造 PASS；D2 曾有 W 正信号）；
D3 设备轨迹需实际检查 W 的 seq/attempt/currentTid 一致性，校验器对错配/重复/非法 currentTid 直接 FAIL。

---

## 7. 修改文件与关键实现

| 文件 | 修改目的与关键点 |
| --- | --- |
| `Tools/prototype/WorldReady/TargetBridgeEmitter.cs` | 修复 `WorldLoading` 打包顺序：`mode=arg2, moved=false, loaded=arg1`；新增静态 `SyncRoot` 与 `RecordFaults`；`Record` 使用 `Monitor.Enter/Exit` + 嵌套 try/catch/finally（RecordFaults 计数、异常不抛给游戏），复用目标已有 MemberRef，不新增 Interlocked；保持原 10 个 bridge 方法与 5 个游戏方法注入面 |
| `Tools/prototype/WorldReady/DiagnosticRingReader.cs` | 明确有界强引用身份表（255）、单调不重用 key、耗尽返回 0；更新锁定快照/无 TraceBusy 说明（逻辑保持引用相等） |
| `Tools/prototype/WorldReady/DiagnosticTrace.cs` | 加入 `AttemptState` 与有界 attempt/identity 映射表（254/255）、严格状态机、创建/推进/完成/取消/失败/UNKNOWN 转换、主线程与 epoch 栅栏、重复 creation/旧身份拒绝、Reset 有序归属与非终态取消；保留旧分类属性并新增诊断记录 `State` |
| `Mod/Phase22.Diagnostics/DiagnosticEntry.cs` | 改为 schema 2 读取器：读取 `SyncRoot`/`RecordFaults`，在同一 Monitor 下排空；固定 4096 记录缓冲、最多 2 个 W 快照、饱和计数、日志溢出 `logDropped`、异常隔离、60 Tick 节流/重要事件即时 Flush；R 追加 state，W 追加 currentTid，H 追加故障/状态计数；不接触公开存档事件/存档内容 |
| `Tools/check_phase22_trace.py` | 双 schema 解析/校验：schema 1 完全保留原规则；schema 2 独立重建 attempt 状态机，检查归属/旧 A、跨 epoch、错误线程、重复/未知/失败边、W currentTid、全部 overflow/fault 计数与场景 S1–S7；自测 52 项（含旧 schema 11 项与 D2 bug 负向） |
| `Tools/tests/PrototypeTests/Program.cs` | 扩展至 124 检查：原协调器/合成注入保留；新增有界状态机 20+ 项（`stale_load_attempt_cannot_steal_new_attempt`、重复服用/admission、Reset/later-B、Reset 窗口 UNKNOWN、旧 A 迟到、新游戏非拥有、跨 epoch/错误线程、Mode7 盲区、失败重载、UNKNOWN 不补全、容量耗尽、身份表满不重用）、合成目标桥 `WorldLoading` 两种 bool 打包、Monitor 并发写串行化 |
| `Tools/tests/PrototypeTests/TargetCheck.cs` | 静态校验新增 `SyncRoot`/`RecordFaults` 字段；精确检查目标 IL 的 `WorldLoading` 六个参数压栈顺序；检查 `Record` 使用 Monitor Enter/Exit + catch/finally 且无 Interlocked；在 D3 最终 DLL 上复验 |
| `Tools/tests/InjectorTests/Program.cs` | 增加输入/输出程序集名称+版本保持同一身份检查（30/30） |
| `.github/workflows/ci.yml` | 更新 PrototypeTests 步骤为 Release 构建+执行；保留载荷 Loader、InjectorTests、轨迹 self-test、离线/安全/隐私门禁；新增条件 `target-assembly diagnostic static rewrite`：仅在 `STARDEW_REFS_DIR` 存在真实 `StardewValley.dll` 时执行 `--target`，否则明确 `SKIPPED`（无假程序集/设备/凭据） |
| `Tools/README.md` / `README.md` / `docs/architecture/phase2.2-save-event-contract-decision.md` | 按实际实现、测试计数、D3 状态、schema 2、Mode7/W 边界更新；明确公开事件仍 HOLD/未实现 |
| `docs/audit/phase2.2-report.md` | 仅将历史第 421 行备份路径脱敏为 `%USERPROFILE%\...`，修复基线 CI 隐私失败；不改写历史结论 |
| `docs/audit/phase2.2-b2-report.md` | 本报告（新增） |

未修改：`Mod/ModFramework.Runtime` 公共 API/事件调度器、`IModEvents`/`IModContext`、Framework API `1.1.0`、
`AssemblyVersion 1.0.0.0`、Loader 语义、ARM64 Loader/部署脚本、`final/` 发布副本、`Mod/ExampleMod`、Gradle 接入逻辑。
无 commit/push；新增 D3 APK/程序集只存在 `.tmp`（gitignore），不会进入仓库或普通发布包。

---

## 8. MonoVM 兼容性验证（编译/静态，不是 D3 运行时）

1. 目标原始 `StardewValley.dll` 的 BCL 成员引用中已存在
   `System.Threading.Monitor::Enter(System.Object, System.Boolean&)`（MemberRef 0xAD）与
   `System.Threading.Monitor::Exit(System.Object)`（MemberRef 0xB5），scope `System.Threading, Version=8.0.0.0`；
   游戏自身的 lock 代码同源依赖它们。D1 缺失的是 `System.Threading.Interlocked`（System.Runtime 门面找不到），
   本轮新增目标桥代码**没有 Interlocked**，TargetCheck 扫描 `Record` 的校准为 0。
2. 用 65 个 Android 引用程序集编译 `Mod/Phase22.Diagnostics`（命令见 §10）成功，0 warnings/0 errors；
   其 `Phase22.Diagnostics.dll` 的 Monitor Enter/Exit MemberRef scope 为 `System.Private.CoreLib, Version=8.0.0.0`，
   而 Android 65 refs 中 `System.Private.CoreLib.dll` 类型表实测包含 `System.Threading.Monitor` 的
   `Enter(Object)`、`Enter(Object, Boolean&)`、`Exit(Object)`；该 mod 无 `Interlocked` MemberRef。
3. D3 最终 APK 解出的 `StardewValley.dll`：`WorldReadyBridge` 字段多了 `SyncRoot`/`RecordFaults`；`Record` 的 IL
   `ins=94, maxstack=3, locals=5, eh=2`，含 `Monitor::Enter`、`Monitor::Exit`、catch/finally；`WorldLoading`
   已按正确顺序打包。`TargetCheck --verify-target` 在最终 DLL 上 `RESULT: PASS`。
4. 仍不能替代 `DEVICE_RUNTIME`：Monitor 在 D3 实际 MonoVM 调度下是否零异常（尤其跨线程 worker entry 与主线程
   advance/读取器 Tick 的锁交互）必须由 B3 真机轨迹证实；本轮没有执行 D3，没有把编译/静态兼容写成真机通过。

---

## 9. 主机与合成测试结果（全部本轮实跑）

| 命令（实际） | 退出码 | 结果 | 证据/日志 |
| --- | ---: | --- | --- |
| `dotnet build Tools/tests/PrototypeTests/... -c Release --artifacts-path .tmp/phase2.2-b2/work/prototype-artifacts` + `dotnet .../Phase21.PrototypeTests.dll` | 0 | **124 checks, 124 passed, 0 failed** | `.tmp/phase2.2-b2/logs/prototype-tests-final.log` |
| `dotnet build Tools/tests/InjectorTests/... --artifacts-path .tmp/phase2.2-b2/work/injector-artifacts` + `dotnet .../InjectorTests.dll` | 0 | **30 checks, 30 passed, 0 failed** | `.tmp/phase2.2-b2/logs/injector-tests.log` |
| `python Tools/check_phase22_trace.py --self-test` | 0 | **52 checks, 52 passed, 0 failed** | `.tmp/phase2.2-b2/logs/trace-selftest.log` |
| `dotnet build Mod/Phase22.Diagnostics -c Release --artifacts-path .tmp/.../diagnostics-artifacts -p:AndroidRefsDir=<65>` | 0 | **PASS**, 0 warnings/0 errors | `.tmp/phase2.2-b2/work/diagnostics-artifacts/.../Phase22.Diagnostics.dll` |
| `python Tools/tests/test_ci_offline.py` | 0 | **13/13**, 0 failed | `.tmp/phase2.2-b2/logs/test_ci_offline.log` |
| `python Tools/tests/test_modded_build.py` | 0 | **55/55** | `.tmp/phase2.2-b2/logs/test_modded_build.log` |
| `python Tools/tests/test_apk_admission.py` | 0 | **16/16** | `.tmp/phase2.2-b2/logs/test_apk_admission.log` |
| `python Tools/tests/test_p114_probe.py` | 0 | **46/46** | `.tmp/phase2.2-b2/logs/test_p114_probe.log` |
| `python Tools/privacy-scan.py` | 0 | `RESULT: OK`（0 unresolved） | `.tmp/phase2.2-b2/logs/privacy-scan.log` |
| `python Tools/tests/test_mod_pipeline.py --dotnet <SDK> --refs .tmp/phase2.2-b2/refs` | 0 | **39/39**（含真实目标注入/容器/Loader 契约） | `.tmp/phase2.2-b2/logs/test_mod_pipeline.log` |
| `python Tools/tests/test_loader.py --dotnet <SDK> --artifacts ... --refs .tmp/phase2.2-b2/refs` | 0 | 驱动 **53/53**；host **552/552**；0 failures | `.tmp/phase2.2-b2/logs/test_loader.log` |
| 目标静态改写：`dotnet .../Phase21.PrototypeTests.dll --target .tmp/phase2.2-b2/refs/StardewValley.dll ...` | 0 | `RESULT: PASS`；changed_methods=5，added_methods=10，removed=0；input hash不变；AssemblyRef不变 | `TargetCheck` / D3 构建日志 |

PrototypeTests 覆盖的 18 类要求（逐项映射）：

1. 单次正常创建/推进/完成（`diagnostic_trace_success_once`、`synthetic_ring_reader_end_to_end`）。
2. A 创建后 B 创建（`identity_ownership` B supersedes A，见 `stale_load_attempt_cannot_steal_new_attempt` 构造）。
3. A 延迟、B 已开始（同一用例 A 先推进 mode6 后迟到，B 后创建并完成）。
4. A 不能消费 B pending（`stale_entry_cannot_consume_new_pending`、`stale_load_attempt_cannot_steal_new_attempt`）。
5. A 不能覆盖 B（同上，B pending=2/state COMPLETED，A=SUPERSEDED）。
6. A Reset 后 B 创建（`reset_does_not_cancel_later_attempt`；另 `creation_during_reset_is_unknown_not_success`）。
7. B 完成后 A 迟到（`completed_b_then_late_a_remains_foreign`）。
8. 同档第二次加载（`reload_and_switch_completion_matches_completed_identities`；校验器 schema2 S5）。
9. 不同存档切换（同用例/独立 identity；旧 completed 不能改新）。
10. 重复完成（`diagnostic_trace_duplicate_completion`、第二个 `CompletionAccepted` 校验器负向）。
11. 取消后再次推进（`cancelled_attempt_cannot_complete_later`、`diagnostic_trace_reset_cancels_pending`）。
12. 异常后重新加载（`failed_attempt_reload_gets_new_identity`、`diagnostic_trace_exception_no_completion`）。
13. 身份注册表容量耗尽（`diagnostic_trace_identity_exhaustion`、`identity_registry_capacity_exhaustion_never_reuses`；枚举化 254/255）。
14. 对象身份丢失（`unknown_or_lost_identity_never_completes`、`identity_registry_capacity_exhaustion_never_reuses` 的 null/overflow）。
15. 错误处理路径（`failed_attempt_reload_gets_new_identity`、`diagnostic_trace_exception_no_completion`；`HandleLoadError` 0 caller 静态证据）。
16. 未知路径（`unknown_advance_mode_and_invalid_signal_never_succeed`、`AdvanceFromUnknownState`、`InvalidKind`）。
17. Mode 7（`mode7_unobserved_path_is_not_completion` + S7 校验器 `INCONCLUSIVE`）。
18. 多线程创建与推进（`synthetic_target_bridge_concurrent_writes_serialized`：4 线程真实执行 Monitor 串行化，17 事件、0 dropped、0 RecordFaults；另有 `wrong_thread_and_cross_epoch_are_fenced`）。

额外状态机断言：`completion_requires_loaded_flag`、`duplicate_creation_cannot_rekey_identity`、`new_game_entry_does_not_clear_load_pending`、`completion_without_main_thread_reference_refused`、`reload_and_switch_completion_matches_completed_identities` 的完成数=COMPLETED 槽位数=1:1。

### 9.1 InjectorTests 覆盖（30 项）

`SingleReturn/MultipleReturns/BranchStraightToRet/RetInsideCatchIsNotNormalCompletion/HandlerBoundaryMovesWithTheHook/EntryHook/WrongSignatureRejected/AmbiguousOverloadRejected/PartialPatchDetected/CompletionRejectsEdgeBypassingHook/WrongHookOverloadRejected/ShortBranchesAreWidened` 及新增 `single_input_output_assembly_identity_matches`。覆盖目标精确匹配、错误/歧义重载拒绝、分支/EH 边界、短分支拓宽、部分注入/绕过拒绝、输入输出程序集名称/版本一致。重复注入拒绝与模式化目标桥由 PrototypeTests `synthetic_double_inject_rejected` 等覆盖；`TargetCheck` 在真实程序集上再验证 5 changed/10 added/0 removed。

### 9.2 合成轨迹与 target-bridge 闭环

- `synthetic_target_bridge_packing`：真实写出/重新加载目标桥，调用 `WorldLoading(loadedGame=true)` 得到 `kind=3, mode=6, moved=0, loaded=1, epoch=1`；`false` 得到 `moved=0, loaded=0`；`LoadAdvanced` 为 `mode=3,moved=1,loaded=1`；`Seq=5`、identity 引用同一、`RecordFaults=0`。
- `synthetic_target_bridge_concurrent_writes_serialized`：4 个真实线程同时调 `LoadAdvanced`，加主线程创建共 17 条，读取器解码 17 条连续 seq、4 个 identity key（创建对象 key 出现 5 次=1+4，其他各4）、0 dropped、0 fault。
- `synthetic_ring_reader_end_to_end`：真实目标环→共享 `DiagnosticRingReader`→`DiagnosticTrace`：Reset→ResetCompleted→AttemptCreated→CompletionAccepted，1 次完成；写 40 条重置后 `dropped=8`、只取最新 32 条，证明溢出不是静默跳过。
- 合成夹具不是游戏 `Game1/SaveGame`，不执行真实游戏方法；以上为 `SYNTHETIC_EXEC`，不当作 `DEVICE_RUNTIME`。

### 9.3 历史 D2 负向复现

- `python Tools/check_phase22_trace.py --trace .tmp/phase2.2-b/03-S2/phase22-trace-S2c.txt --scenario S2`：exit 1，`status=FAIL`，592 records；`FAIL S2 expected 1 matching entry, got 0`；counts 仍含 `AttemptCreated=1, CompletionAccepted=1, InProgress=586, NewGameEntry=1, DayEdgeAfterCompletion=1`。
- 从 `.tmp/phase2.2-a/outputs/app-diagnostic-debug.apk` 解出 D2（SHA `423FA7…BA157`）目标 DLL SHA `C26D27C9…BB`、MVID `9e761a93-cc4c-46a8-8c7c-eb3dcc04920d`；`WorldLoading` IL 复现错位参数，且 bridge 字段没有 `SyncRoot/RecordFaults`。D2 不被重标为通过。

---

## 10. CI 结果与门禁

| 项 | 实际结果 |
| --- | --- |
| 开工 HEAD 远端 Run `51614842925` | `dotnet` success、`powershell` success、`offline checks` **failure**（`offline suite`/`privacy_scan`）；历史证据，不计本轮 |
| 本地修复后离线套件 | `test_ci_offline.py` **13/13 PASS**、`privacy-scan.py RESULT: OK`、`modded-build 55/55`、`apk_admission 16/16`、`p114 46/46`、`check_phase22_trace --self-test 52/52` |
| 本轮改动远端 CI | **NOT_RUN**（未 commit/push；不伪造 Actions 结果） |
| CI 源码关键主机门禁 | `.github/workflows/ci.yml`：`dotnet-tools` 中构建并运行 `InjectorTests`（30）、Release 构建并运行 `PrototypeTests`（124）、Loader host（无 refs 仍执行并显式 SKIP 需游戏程序集子项）、Compat 探针；`offline-checks` 中 trace self-test（52）、offline/modded/apk/p114/privacy；`powershell-gates` 保留三个 fake-adb/deploy 套件 |
| 目标 DLL `--target` 的 CI 分支 | 新增条件步骤：仅当 `STARDEW_REFS_DIR` 指向真实 65 程序集提取且含 `StardewValley.dll` 时执行；否则打印 **`SKIPPED: target-assembly diagnostic static rewrite needs STARDEW_REFS_DIR...`**，不以无效替代程序集冒充；该条件步骤的 GitHub 远端执行也是 NOT_RUN |
| 依赖设备/ADB/Root/私人凭据 | 无；CI 不连接设备、不上传 artifact、不读取 secrets |

`test_ci_offline.py` 的 13 项中 `ci_workflow_static` 使用本机 PyYAML/行级检查验证新工作流结构（triggers/permissions/timeouts/pinned actions）；本轮实际日志为 13/13、0 skipped（PowerShell 5.1 主机可用）。本轮未运行 45 分钟级本地 PowerShell deploy fake-adb 全套（未改部署脚本；CI 源码保留并在开工 HEAD 已 success）；最终交付不把本轮未跑的套件写成通过。

---

## 11. D3 诊断 APK 构建（条件允许：已执行；仅本地）

### 11.1 构建命令与输入隔离

```powershell
$dotnet = 'D:\Download\DSH\tasks\20261106-p115-recursive-deploy-a1\work\dotnet\dotnet.exe'
$keystore = (Resolve-Path .work\debug.keystore).Path
.\gradlew.bat :app:assembleDiagnosticDebug `
  "-Pdotnet=$dotnet" "-Ppython=python" "-Pkeystore=$keystore"
```

- 工作目录：`.tmp/build-diagnostic`（独立于 A `.tmp/build`、B `.tmp/build-loader-only`、C `.tmp/build-modded`）；原始输入 blob 哈希前后不变。
- Gradle **8.10.2**，Android build-tools 35.0.0（Gradle 内 `aapt2/zipalign/apksigner`），构建耗时 **3m14s**，`BUILD SUCCESSFUL`。
- 完整日志 `.tmp/phase2.2-b2/logs/d3-gradle.log`；机器可读构建/反验摘要 `.tmp/phase2.2-b2/outputs/D3-BUILD-REPORT.json`、`.tmp/phase2.2-b2/logs/d3-apk-verify.json`；构建 manifest `.tmp/build-diagnostic/modded-build-manifest.json`（本阶段 59 checks passed, 0 failed）。
- 产物稳定副本：`.tmp/phase2.2-b2/outputs/app-diagnostic-d3.apk`（gitignored，仅诊断候选，不是 `final/` 发布包）。

### 11.2 D3 身份

| 维度 | 实测 |
| --- | --- |
| D3 APK | 389,565,596 B；SHA-256 `9103A0F141C41C15C1855642BA03D6383D89D1BFC053C094AC2EB02203574AD5` |
| 包 / 版本 | `com.chucklefish.stardewvalley` / versionCode **239** / versionName **1.6.15.0** |
| 签名者（SHA-256 cert） | `858ef62d7bb63bfea0cf2868e3548ce92d72669b43728330e34ba6afecfae5ff`（= 既有 B/C/D2 测试 keystore；与 A baseline 不同，A 不可原位升级） |
| 最终 `StardewValley.dll`（从 D3 APK 解出） | **9,265,152 B**；SHA-256 `99C17CBD40FD744A43DBE0640619EFA2D61835479A50E34C68331A435BA90AB2`；MVID **`e500eebe-2598-421b-ad6f-6577cfe953a2`** |
| 游戏程序集身份 | `StardewValley, Version=1.6.15.24354`（与原始一致）；changed_methods **5**；added_methods **10**；removed **0**；原始输入哈希在改写前后不变 |
| Bootstrap / 事件钩子 | `present` / `GameLaunched` 每个正常 ret 1 处、`Tick` 方法头 1 处、`hook-is-first=yes`（ModInjector verify OK） |
| 诊断桥字段 | 新增 `SyncRoot`、`RecordFaults`；仍恰好 10 个 bridge 方法；`Record` 使用 Monitor Enter/Exit + catch/finally；`WorldLoading` IL 已正确打包 `loaded=arg1`、`moved=false` |
| 诊断读取器 | `Mod/Phase22.Diagnostics.dll` 编译自 Android 65 refs：**25,600 B** / SHA-256 `3C2FE5C228B4A4FD8F5215CC6BDD14DFED087C51B603B185052FA1D425B31C8E`；schema 2；固定 4096 记录/255 身份/254 attempt/32 环；Monitor MemberRefs scope `System.Private.CoreLib`，无 Interlocked |
| A/B/C 隔离 | 既有 A baseline `7BB90968…AB72`、B loader-only `039E637D…A7A9`、C event `5E93C165…0D89` 均 `bridge=absent`，诊断桥仅在 D3 存在；A/B/C/D3 输出路径/workdir 互不混用 |
| 未做 | 未安装到设备、未启动、未部署读取器、未读写 Saves；D3 不是发布 APK |

### 11.3 最终 APK 静态反验（FINAL_APK）

命令：

```powershell
python Tools/verify_diagnostic_apk.py `
  --candidate app/build/outputs/apk/diagnostic/app-diagnostic-debug.apk `
  --baseline app/build/outputs/apk/debug/app-debug.apk `
  --loader-only app/build/outputs/apk/loader-only/app-loader-only-debug.apk `
  --event app/build/outputs/apk/modded/app-modded-debug.apk `
  --dotnet <SDK> --report .tmp/phase2.2-b2/logs/d3-apk-verify.json `
  --work .tmp/phase2.2-b2/work/d3-verify
```

结果：**16 passed, 0 failed**。关键输出：

```text
candidate sha256=9103a0f1…74ad5 bytes=389,565,596
          package=com.chucklefish.stardewvalley versionCode=239 versionName=1.6.15.0
          signer=858ef62d…fe5ff mvid=e500eebe-2598-421b-ad6f-6577cfe953a2 bridge=present
          verify=PASS
baseline    sha256=7bb90968…ab72 bytes=388,967,580 mvid=573bf1e5…f677 bridge=absent verify=FAIL
loader-only sha256=039e637d…a7a9 bytes=389,561,500 mvid=309afc31…a8c4 bridge=absent verify=FAIL
event       sha256=5e93c165…0d89 bytes=389,561,500 mvid=428d8cca…8268 bridge=absent verify=FAIL
candidate_creation_calls 1 ; candidate_advance_calls 1 ; candidate_completion_calls 1
candidate_signer_matches_event 858ef62d… vs 858ef62d…
```

反验从最终 APK 的 `assemblies/assemblies.blob` 解出 65 个程序集，再对解出的 `StardewValley.dll` 跑
`--inspect-target/--verify-target`，不是只读构建 manifest。A/B/C 的 `verify=FAIL` 是“bridge type missing”的预期拒绝，
不是失败候选；D3 `verify=PASS` 证明桥存在且静态形状正确。`verify_diagnostic_apk.py` 的 16 项全部通过；
`TargetCheck` 的 packing/serialization 检查随 D3 verify 执行并在最终 DLL 上 PASS。**该反验不证明 D3 在真机运行正确**。

---

## 12. 尚未解决的问题与边界

1. **D3 DEVICE_RUNTIME = NOT_RUN**：没有安装 D3，没有运行 S1–S7；S2 从 D2 FAIL 变为 D3 是否有设备证据尚未知；不能宣布真机 S2 PASS。
2. **Mode 7 仍仪器盲区**：`UpdateTitleScreen` mode7 分支未注入，S7 只有 `INCONCLUSIVE`；需 B3 观察或未来单独评估注入边，不得 Tick 采样补完成。
3. **新游戏/`generateNewFarm` UNKNOWN**：不注册 attempt、不产生完成；`loadForNewGame(false)` 只非拥有观察；新游戏公开事件不在本阶段。
4. **Reset 归属的固有限制**：Reset 方法没有 attempt 参数，无法证明“这个 Reset 属于哪个 Task”；本阶段只按目标 Monitor 的线性化顺序取消当时活动非终态，Reset 窗口内创建记 UNKNOWN，不清空身份表；真实多线程 Reset 竞争需 D3 设备轨迹验证。
5. **entry 观察的非因果性**：`EntryMatchesPending` 只说明进入 `loadForNewGame` 时全局 loader 等于活动 identity；不证明哪一个 Task 调用；旧 A 延迟可观察到 B 的 loader，但状态机不允许它完成/覆盖 B。文档/校验器已明示，不把它当 Task 归属或成功唯一依据。
6. **D3 实际 MonoVM 运行时/调度/锁/线程**：Monitor 仅编译/目标引用/最终 IL 静态验证；D3 实跑、AOT/JIT、跨线程争用、是否影响帧时间未测。
7. **诊断长时/容量**：目标环 32、reader 记录 4096、identity 255、attempt 254；S2 约 600 条/次，4096 可容纳数个加载，但长会话/多场景 overflow 会令证据 FAIL（设计如此）；设备 I/O 节流与真实文件大小未测。
8. **CI 远端未跑**：改动未 commit/push，Actions 新步骤没有在 GitHub runner 上真实执行；只验证本地离线与源码静态。CI 无真实游戏 refs 时目标 `--target` 明确 SKIPPED，这是规范允许的边界，不等同通过。
9. **范围**：只验证 1.6.15.24354 / versionCode239；不推出其它版本/OEM/Android 11+；不开放 SaveLoaded/WorldReady/DayStarted，不改公共 API。
10. **历史产物**：D1/D2 APK/轨迹、旧 `.tmp` 保留未删；未改 `final/` 发布副本；D3 只在 `.tmp/phase2.2-b2/outputs` 作为诊断候选。

---

## 13. 下一阶段建议（Phase 2.2-B3，需单独授权）

具备进入 **B3 真机验收准备** 的条件：D3 已构建且最终 APK 静态反验通过；主机/合成/校验器证据完整；原 S2 根因有可复现静态证据。**不具备宣布真机 PASS 或公开事件的条件**。建议 B3：

1. 先只读预检设备/签名/备份，确认 D3 APK SHA-256 与 signer 匹配已装包的测试 keystore（`858ef62d…`）；任何签名/哈希不符即停。
2. 部署新的 schema 2 读取器（`Mod/Phase22.Diagnostics.dll` 25,600 B / `3C2FE5C2…31C8E`）到测试设备 Mods（仅 B3 授权后）；启动后先看 schema 2 header/mainTid/心跳，不读旧存档内容。
3. 按 S1→S2→S3→S4→S5→S6→S7 每个场景独立进程/独立 trace，收集后立即用 schema 2 校验器：
   - S2 必须 1 `AttemptCreated`、1 `EntryMatchesPending`（非拥有观察）、1 `CompletionAccepted`，`loaded=1,moved=1,mode=3`，Completion tid=mainTid，无 Foreign/Duplicate/WrongThread/overflow/fault，W `after_completion`/`after_day` 的 seq/attempt/currentTid 合法；
   - S3 completion 总数不增、day edge 出现；S4 Reset 只取消其时 pending、不误伤后续；S5 两次独立 identity/attempt 完成；S6 取消无完成；S7 无 Advance 时保持 INCONCLUSIVE/UNKNOWN。
4. 任何 `dropped/logDropped/identityExhausted/readErrors/writeErrors/recordFaults/bridgeRefusals>0`、身份不匹配、旧任务迟到未拒绝、Unknown/Reset 窗口误判、Mode7 伪造完成 → 立即停止 S3 之后写操作并保留现场。
5. 只有 D3 的 S2–S5 设备轨迹全部按 schema 2 通过、公开契约决策重新评审通过后，才进入 Phase 2.2-C 的事件契约实现；本阶段不提交/推送/公开发布版本。

---

## 14. 证据位置（均 gitignored，未入库）

```text
.tmp/phase2.2-b2/
  refs/                    65 个原始参考程序集（从仓库 blob 重解）
  logs/                    审计 IL、host/injector/trace/validator/CI 本地日志、D3 Gradle 日志、APK verify JSON
  work/                    AuditProbe、Prototype/Injector/diagnostics 构建产物、D3 verify 解出程序集
  evidence/                D2 APK 解出 DLL、D2 S2 校验 JSON、审计结果
  outputs/
    app-diagnostic-d3.apk  D3 最终诊断 APK（389,565,596 B；9103A0F1…74AD5）
    SHA256SUMS.txt
    D3-BUILD-REPORT.json   机器可读构建/身份摘要
```

D2 历史证据仅在已有 `.tmp/phase2.2-a`、`.tmp/phase2.2-b` 中只读复核；未修改/删除。

---

## 15. 最终原则核对

- **一次加载尝试只能完成自己，不能完成其他尝试**：由创建点局部 identity → 有界强引用表 → 单调 attempt 绑定 →
  只接受活动状态/本 identity/同 epoch/主线程/成功形状/一次完成的状态机保证；旧 A 迟到测试在宿主模型/合成执行
  和校验器中均为拒绝；但真机 D3 尚未运行，阶段结论保持 **HOLD（设备）**，不是真机 PASS。
- 不公开 `SaveLoaded`/`WorldReady`/`DayStarted`；不改 `IModEvents`/`IModContext`；Framework API 仍 `1.1.0`；
  AssemblyVersion 仍 `1.0.0.0`；无 Harmony/Detour/游戏玩法改动；无设备状态修改；无 commit/push。
- 主机/合成/最终 APK 证据只证明相应层级；D3 安装与 S1–S7 属于下一阶段单独授权。
