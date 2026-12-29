# 星露谷物语（Android）· 可构建工程 + Mod Framework

## 目录

```
settings.gradle.kts / build.gradle.kts / gradle.properties
gradle/wrapper/…、gradlew、gradlew.bat        Gradle 8.10.2 wrapper
signing/debug.keystore                       公开的 debug 签名密钥（仅调试/测试，禁止用于发布）
app/                                          唯一的模块：内容 + 构建逻辑
  build.gradle.kts                             assembleDebug（JavaExec）
  apktool.yml                                  apktool 元数据（versionCode/Name、doNotCompress）
  src/main/
    AndroidManifest.xml                        文本清单 ← 补丁作用点
    res/                                       资源
    assets/Content/…                           343.8 MB 游戏资源（>100 MB 的 music.xwb 以 .partNNN 分片存放）
    jniLibs/arm64-v8a/…                        41.8 MB 原生库（Mono + AOT）
    prebuilt/classes{,2}.dex                   Java 层预编译 dex（原样，不反编译）
    apkroot/assemblies/…                       要放到 APK 根目录的文件（.NET 程序集等）
    kotlin/com/kaori/svpatch/                  构建逻辑（Kotlin，约 400 行，不进 APK）
Mod/                                          Mod Framework 的 C# 工程（.NET 8）
  ModFramework.Runtime/                       在游戏进程内跑的框架：契约 + Manifest + 依赖 + Loader
  ExampleMod.HelloWorld/                      参考 mod（manifest.json + IModEntry 实现）
  Phase22.Diagnostics/                        Phase 2.2-B2 只读生命周期轨迹读取器（schema 2、有界状态机；普通 manifest mod；默认不部署）
  MuMu.Automation/                            MuMu 自动化控制 mod（反射读 Game1/Farmer 真实状态 + 文件 IPC 动作桥；不截图/不点坐标）
  P114.RuntimeProbe/                          Phase 1.1.4 的运行时诊断 mod（普通 manifest mod；默认不部署）
  P114.RuntimeProbe.Dependency/               上面的私有依赖 fixture（无 manifest.json）
  P114.RuntimeProbe.Fixtures/                 Assembly.LoadFrom 研究用 fixture（参数化构建）
  MonoRuntimeProbe*/                          Phase 0 的运行时探针（安全入口 RunSafe；Loader 不再自动调用）
Tools/                                        构建期工具与测试
  ModInjector/                                IL 注入：把 Bootstrap 合并进 StardewValley.dll
  AssemblyStore/                              assemblies.blob 的提取 / 原位替换 / 校验
  find-dotnet.ps1                             发现可用的 .NET SDK（不写死用户路径）
  deploy-apk-safe.ps1                         非破坏性部署门禁（默认只读；安装/推送需显式批准）
  deploy-mods-safe.ps1                        无 Root Mods 部署（inspect/plan/deploy/verify/rollback；默认 dry-run）
  verify_diagnostic_apk.py                    从最终 APK 反验诊断环与 A/B/C 隔离（只读）
  check_phase22_trace.py                      S1–S7 设备轨迹校验器（只读；--self-test 可离线跑）
  validate-test-backup.py                     只读复核设备备份（size + SHA-256 + 计数）
  mumu_control.py                             MuMu 自动化主机 CLI / Python API（仅 adb 文件 IPC；state/ping/action）
  mumu_agent.py                               v4 主机端自主 Agent CLI 入口（运行于游戏主线程之外）
  stardew_agent/                              v4 Agent 包：丰富 WorldModel/动态任务规划/验收登记/长期记忆/报告与单测说明
  tests/                                      离线测试套件（见下）
final/                                        稳定交付副本（APK 本体被 .gitignore 忽略，只入库说明与校验和）
docs/
  modding/                                    Manifest 规范、写一个 mod
  architecture/                               Phase 1 运行时约束与 Loader 设计
  audit/                                      阶段报告、证据索引、ADR、可行性分析
```

| 目录 | 内容 | 原因 |
| --- | --- | --- |
| `prebuilt/` | `classes*.dex` | 这些是原版 Java 层字节码，没有源码可编译；AGP 不接受预编译 dex 输入 |
| `apkroot/` | `assemblies/*.blob`、`rc.bin` | .NET Android 运行时要求它们位于 APK **根目录**，AGP 不支持向根目录放任意文件 |

超过 GitHub 单文件 100 MB 限制的资源按原位置切分（如 `assets/Content/XACT/music.xwb.part000`），
构建时自动拼接回原文件并校验 SHA-256，分片不会进 APK。

构建时由 `app/src/main/kotlin` 里的构建逻辑把 `app/src/main` 的内容映射成 apktool 的布局，再打包：

```
AndroidManifest.xml → decoded/AndroidManifest.xml
res/                → decoded/res/
assets/             → decoded/assets/
jniLibs/            → decoded/lib/
prebuilt/*.dex      → decoded/classes*.dex
apkroot/            → decoded/unknown/    （apktool 会把 unknown/ 的内容放到 APK 根）
apktool.yml         → decoded/apktool.yml
```

### 当前功能边界（务必先看）

| 项 | 状态 |
| --- | --- |
| 支持的游戏版本 | **1.6.15.0**（versionCode 239）。版本绑定：清单/资源/程序集都强相关，不做多版本兼容 |
| 可构建的 APK | ✅ 直达标题界面，无更新/隐私/实名弹窗 |
| Mod Framework：Manifest 发现 / 校验 / 依赖排序 / 加载 / 入口调用 | ✅ **离线实现完成**（2026-11-26 宿主测试 552 项） |
| Mod Framework：Phase 1.1 加固 | ✅ **离线实现完成**：裸 DLL 不执行 · 版本门禁 Fail-Closed · 加载前程序集身份预检 · 日志降级进报告（见 [`docs/audit/phase1.1-report.md`](docs/audit/phase1.1-report.md)） |
| Mod Framework：Phase 1.1.1 预检正确性与安全加固 | ✅ **离线实现完成**：依赖失败不再误伤无关 mod · 内容相等改逐字节判定（去掉 FNV 回退）· 宿主匹配 Fail-Closed · PE/CLI 逐层边界 · 框架版本 Unknown/Invalid 分离 · 报告与日志脱敏（见 [`docs/audit/phase1.1.1-report.md`](docs/audit/phase1.1.1-report.md)） |
| Mod Framework：Phase 1.1.2 程序集加载完整性 | ✅ **离线实现完成**：预检字节写入私有快照并只从快照 `LoadFrom` · 加载前二次校验 · 不动点显式收敛/耗尽（`MF0208`）· ECMA-335 公钥标志与 Blob 形状校验（见 [`docs/audit/phase1.1.2-report.md`](docs/audit/phase1.1.2-report.md)） |
| Mod Framework：Phase 1.1.3 快照去重完整性与指纹抗碰撞 | ✅ **离线实现完成**：fingerprint 只做候选索引（完整字节比较才共享）· 一个键下可存多份不同内容 · 快照完整性用独立 SHA-256（无 SHA-256 → Fail-Closed）· `LoadFrom` 返回身份核对（`MF0210`）（见 [`docs/audit/phase1.1.3-report.md`](docs/audit/phase1.1.3-report.md)） |
| Mod Framework：Phase 1.1.4 运行时表征与非破坏性部署 | ⚠️ **safe-only MonoVM 运行验证已在一台 ARM64 真机通过**：P114 走真实 Loader 链路；无 Root 部署已实测；Harmony / detour 仍未实现（见 [Phase 1.2 报告](docs/audit/phase1.2-arm64-device-acceptance-report.md)） |
| Mod Framework：Phase 1.1.5–1.1.9（部署链路 / MonoVM 表征 / mod-enabled 构建 / CI 收尾） | ⚠️ **Emulator 与一台 ARM64 真机均已实测**：递归 Mods 部署门禁 · assembleModdedDebug 注入构建 · 长期密钥库 · CI 历史 Run #10 为 3/3 绿 · Emulator 14/14、ARM64 14/14；ARM64 结果见 [Phase 1.2 报告](docs/audit/phase1.2-arm64-device-acceptance-report.md) |
| Mod Framework：ARM64 真机验证 | ✅ **PASS（1 台 V1963A / Android 10 / arm64-v8a）**：Loader 1/1 初始化，P114 12/12 探针直接测试 + R-03/R-12 Loader 侧证据，合计 14/14；不代表跨设备兼容（见 [Phase 1.2 报告](docs/audit/phase1.2-arm64-device-acceptance-report.md)） |
| Mod Framework：设备上验证 AssemblyName 元数据读取与 SHA-256 | ✅ **PASS（1 台 ARM64 真机）**：R-01/R-02 SHA-256、R-08 AssemblyName、R-13 DLL load/hash 均通过（见 [Phase 1.2 报告](docs/audit/phase1.2-arm64-device-acceptance-report.md)） |
| 部署工具：无 Root Mods（Phase 1.2.3） | ✅ **真机 PASS（限实际覆盖路径）**：工具 1.2.3 在 V1963A / API 29 上真实执行 inspect → plan → dry-run → apply → verify，并用验收夹具覆盖 ADD + rollback；生产集 11 文件全 SKIP，**REPLACE 与 Android 11+ 未覆盖**（[真机报告](docs/audit/phase1.2.3-device-acceptance-report.md) · [阶段报告](docs/audit/phase1.2.3-report.md)） |
| 事件钩子：`GameLaunched` / `Tick`（Phase 2.0 / 2.0.1） | ✅ **已实现并在一台 ARM64 真机验收**：构建期注入，无 Harmony/NDK；会话替换/回退、重入拒绝、顺序与异常隔离已固定（[事件契约](docs/architecture/phase2-events.md)） |
| 存档生命周期诊断：加载尝试身份归属（Phase 2.2-B3 暂停检查点） | ⚠️ **PARTIAL / HOLD**：固定 D3 在 MuMu `V2309A` / Android 12 / API 32 / `x86_64` 翻译环境真实安装并运行，Loader 与 schema 2 读取器初始化成功；**S1/S2/S3 PASS，S4–S7 NOT_RUN**。启用读取器时新建存档卡在 `Saving…` 的对照问题尚未定位，不能进入 Phase 2.2-C；结果只限该 MuMu，不代表 ARM64 物理机或其它 Android 版本（[B2 报告](docs/audit/phase2.2-b2-report.md) · [B3 暂停检查点](docs/audit/phase2.2-b3-device-acceptance-report.md)） |
| 存档生命周期：`SaveLoaded` / `DayStarted` 公开事件（Phase 2.1 / 2.2） | ⏸️ **未公开**：`IModEvents`/`IModContext` 与 API 1.1.0 未改；诊断 APK 不等于发布包；B3 的 S4/S5 尚未验证且存在诊断兼容性 HOLD，不得据 S2/S3 提前实现公共事件（[Phase 2.2 报告](docs/audit/phase2.2-report.md)） |
| Harmony / 方法补丁 / SMAPI 兼容 | ❌ **未实现**（Phase 2 及以后；当前事件使用构建期 Cecil 注入） |
| 游戏内 Mod 管理器 / 配置 UI / 自动下载 | ❌ **未实现** |
| MuMu 自动化控制层 v2：真实状态读取 + 高层动作（`Mod/MuMu.Automation` + `Tools/mumu_control.py`） | ✅ **主机 164/164 + 真实程序集反射契约 131/131 + fake-adb 23/23；MuMu VM0（V2309A / Android 12）真机验收 PASS（限已执行路径）**：普通 manifest mod 复用 Loader + `Tick`，协议 `mumu-automation/2`（session 作用域、64 项幂等 id 环、能力表、原子写、异步 `walk_to`/`consume`）。真机完成 title→存档加载（宿主流 `load_save` 清残留 TitleMenu）、时间/金钱（同 id 重放不重复）/背包交换、`warp`、Hoe 耕地、WateringCan 浇水、`walk_to`、`interact` 拾取 Twig→Wood、Town NPC `talk` + `close_menu`，健康计数全 0、存档磁盘哈希未变。**保留**：`SaveGame.Load` 在 MuMu 多次出现加载停滞（根因未定位，一次成功验收；`load_save` 非 100% 可靠）；`plant/harvest/consume/answer_dialogue/advance_dialogue` 仅主机合成验证；`fish/attack/sleep/new_game/save_game/craft/shop/place_object/equip_item` 明确 UNSUPPORTED（[报告](docs/audit/automation-v2-report.md) · [控制层说明](docs/architecture/automation-control-layer.md) · [`Mod/MuMu.Automation/README.md`](Mod/MuMu.Automation/README.md)） |
| MuMu 自动化 v3：独立主机端自主 Agent（`Tools/stardew_agent/` + `Tools/mumu_agent.py`） | ✅ **主机 Agent 34/34、控制层 28/28、Mod 合成 165/165、真实反射契约 131/131；MuMu 真机自主完成任务（限已执行路径）**：观察→理解→规划→执行→验证→修正闭环；真实 Agent 在专用存档上检查田块、首选站位 NO_PATH 后自动改选站位、寻路13步、Hoe 生成 HoeDirt、WateringCan 浇水并验证；逐步报告/原始 JSON。主机新增 Tick 停滞/进程失联检测与显式安全恢复。**保留/未验证**：`SaveGame.Load` 在 MuMu 仍间歇 Tick 停滞后被 8s 守卫识别，根因 **HOLD**（2.1.0 对齐正常标题清理但非充分修复；勿用于有价值存档）；`plant/harvest/consume/answer_dialogue/advance_dialogue` 本阶段未真机验收；Agent 默认不把占用格 Litter 计为必做（[v3 报告](docs/audit/automation-v3-report.md) · [Agent 架构](docs/architecture/automation-agent-v3.md) · [Agent 运行说明](Tools/stardew_agent/README.md)） |
| MuMu 自动化 v4：通用自主探索与动态农场经营（`Tools/stardew_agent/`） | ⚠️ **主机 v4 25/25 + v3 兼容 34/34 + 控制层 28/28 + 自动化合成 165/165 + CI 离线 13/13 PASS；真机独立资源动作验收 PASS；完整 `autonomous_day` 真机任务 NOT_RUN（受 `SaveGame.Load` HOLD 阻塞）**：v4 新增 provenance/TTL WorldModel、动态任务评分解释、多任务/路径/Hoe 失败重规划、验收门控、长期目标与三分区记忆；专用存档上单独真机验收 `Axe→Twig`、`Pickaxe→Stone`、`Axe→Weeds`（目标移除+体力变化+Wood/Stone/Fiber 入包），无截图/OCR/触摸/setter。**保留/未验证**：本轮 v4 专用副本重复加载大量出现 TickStall/Timeout，完整真机自主多任务未跑成，不用手工探查冒充 Agent PASS；`SaveGame.Load` HOLD；sleep/save_game/craft/shop 等 UNSUPPORTED；harvest/plant/consume/answer_dialogue/advance_dialogue 仅合成/默认 NOT_RUN；完整原始失败证据、边界见 [v4 报告](docs/audit/automation-v4-report.md) · [v4 Agent 架构](docs/architecture/automation-agent-v4.md) |

> 当前已在一台 ARM64 物理设备上完成 safe-only Loader、运行时探针与无 Root 部署工具验收（探针合并口径 14/14；工具限实际执行的 SKIP/ADD/rollback 路径）。这只证明 V1963A / Android 10 的测试结果，**不代表所有 ARM64 设备兼容**；也未验证实际存档写入、长时间游玩或第三方 SMAPI Mod。详见 [Phase 1.2 报告](docs/audit/phase1.2-arm64-device-acceptance-report.md) 与 [Phase 1.2.3 真机报告](docs/audit/phase1.2.3-device-acceptance-report.md)。
> `IModEntry.Initialize` 已在真机被 Loader 调用；部署工具的 REPLACE 切换、Android 11+ 与其它 OEM 仍未验证。
> .NET mod dll 在游戏进程内以完整权限执行，manifest 校验**不是**安全沙箱。

### Loader 的硬语义（Phase 1.1 / 1.1.1）

| 语义 | 含义 |
| --- | --- |
| 只有 manifest 包会执行 | Mods 根目录下的裸 DLL（含历史遗留的 `MonoRuntimeProbe.dll`）不会被加载；报告固定写 `probe=not-run-by-loader`。探针改为显式诊断启动，见 [`Mod/MonoRuntimeProbe/README.md`](Mod/MonoRuntimeProbe/README.md) |
| 版本门禁 Fail-Closed | `gameVersion`/`frameworkVersion` 只有 `"*"` 才免除校验；显式范围遇到版本未知/无法解析 → 拒绝（`MF0503`/`MF0504`/`MF0505`/`MF0506`），拒绝发生在入口 DLL 加载之前。框架版本读不到时**不再**伪造成 `0.0.0` |
| 加载前身份预检 | 所有 `entryAssembly`/`privateAssemblies` 在**第一次 `Assembly.LoadFrom` 之前**完成元数据读取与冲突判定；同名不同身份/内容 → 双方拒绝（`MF0206`），同身份同内容 → 确定性共享一个代表文件 |
| 依赖失败优先、冲突重算 | 依赖了失败 mod 的下游先被排除，再重新计算冲突；不会把无关健康 mod 一起拒绝（`preflight-rounds=` 可验证收敛） |
| 内容身份 | "内容相同"只由**逐字节比较**决定；SHA-256 仅用于快速否定，FNV/CRC 不再是共享许可。无法比较 → 拒绝（Fail-Closed） |
| 宿主程序集复用 | 必须身份四项（Name/Version/Culture/公钥字节）全等 + 宿主文件可读 + 内容逐字节相同；否则 `MF0207`，不再"复用 + warning" |
| 快照去重不是共享授权 | 只从**快照**加载（Phase 1.1.2）；去重键（`sha256:`，无 SHA-256 时退到 `sha1:`）**只找候选**，命中后必须对当前 claim 自己的字节逐字节比较，`Same` 才共享；一个键下可以有多份不同内容的快照（Phase 1.1.3） |
| 快照完整性独立于去重键 | 加载前用**独立 SHA-256 摘要**校验快照（长度 + 全文件）；运行时没有 SHA-256 → 该 mod `MF0209`，不落盘也不加载，不回退 SHA-1 |
| 加载对象身份核对 | `LoadFrom` / 缓存命中 / 宿主复用返回的 `Assembly` 身份与 claim 预检身份（Name/Version/Culture/公钥 Token）不一致 → `MF0210`，不初始化、不记成功（防御纵深；主防线是"只加载被批准的字节"） |
| 日志降级可见 | `logs/<id>.log` 写不进去时报告记 `log-status=degraded` + 异常类型（不含路径），mod 状态仍是 `Initialized` |
| 报告/日志不含绝对路径 | `locate=` / `mods-root=` / `dir=` 只保留末段或包内相对名；异常消息里的绝对路径脱敏为 `<path>` |

冲突与版本规则写进 [`docs/modding/manifest-spec.md`](docs/modding/manifest-spec.md) §3.4 / §5。

## 前置条件

| 依赖 | 说明 |
| --- | --- |
| JDK 11+ | `java`、`keytool` 可用 |
| Android SDK `build-tools` | 需要 `aapt2`、`zipalign`、`apksigner`；优先 35.0.0，否则取最高版本 |
| `ANDROID_HOME` | 可不设（依次找 `ANDROID_HOME` → `ANDROID_SDK_ROOT` → `%LOCALAPPDATA%\Android\Sdk`） |
| 网络 | 首次构建下载 Gradle 发行包与 Kotlin/apktool 依赖（之后走缓存） |
| .NET SDK 8+（只有改 `Mod/` 或跑 Loader 测试时需要） | 必须是**带 SDK** 的主机。`pwsh -File Tools/find-dotnet.ps1` 会按 `-Dotnet` → `$env:STARDEW_DOTNET` → `.tmp/*/dotnet/dotnet[.exe]` → `PATH` 的顺序发现它，并要求 `dotnet --list-sdks` 非空（只有运行时不算可用） |
| Python 3.10+（只有跑 `Tools/tests/*.py` 时需要） | 只用标准库（CI 里的 YAML 检查会用到 PyYAML，没有则退化为行级检查） |
| 游戏自带的 65 个程序集（只有编 `Mod/` 与跑完整套件时需要） | 从仓库里的 blob 解出来：见下方"构建" |

wrapper 的 `distributionUrl` 默认指向腾讯镜像（国内 services.gradle.org 常连不上），
网络通畅时可换回官方地址。

## 构建

### APK

```powershell
.\gradlew.bat assembleDebug
```

产物 `app/build/outputs/apk/debug/app-debug.apk` 是 **baseline**：不含任何 Mod 支持代码。
签名默认使用入库的 [`signing/debug.keystore`](signing/debug.keystore)，缺失时会直接失败而不会悄悄生成新 key。
这是 Android 默认 debug 凭据的**公开测试密钥**：别名 `androiddebugkey`，keystore/key 口令均为 `android`，
证书 DER SHA-256 为 `858ef62d7bb63bfea0cf2868e3548ce92d72669b43728330e34ba6afecfae5ff`（与测试设备上的已装 mod 包一致）。
任何拿到仓库的人都能用它签出同签名的 APK，因此它只用于调试/测试，**不要用于正式发布**。

### mod-enabled APK（Phase 1.1.7 / Phase 2.0 / Phase 2.0.1 / Phase 2.2-B2）

要让装机后能加载 `Mods/`，必须显式构建注入版——默认构建**不会**注入。Phase 2.0 起有两个模组构建；Phase 2.2-B2 另有一个**显式诊断**构建：

```powershell
# C：Loader + GameLaunched/Tick 事件钩子（事件版）
.\gradlew.bat :app:assembleModdedDebug "-Pdotnet=<SDK 8.0.404>" `
    "-Ppython=python"

# B：只有 Loader，没有任何事件钩子（事件回退版）
.\gradlew.bat :app:assembleLoaderOnlyDebug "-Pdotnet=<SDK 8.0.404>" `
    "-Ppython=python"

# D：Phase 2.2-B2 诊断版（Loader + 事件钩子 + 存档生命周期只读环）
.\gradlew.bat :app:assembleDiagnosticDebug "-Pdotnet=<SDK 8.0.404>" `
    "-Ppython=python"
```

需要与其它已安装测试包保持签名一致时，可追加 `"-Pkeystore=<对应密钥库>"` 显式覆盖默认的入库 debug 密钥。

| 产物 | 路径 | 工作目录 | 事件钩子 | 诊断钩子 |
| --- | --- | --- | --- | --- |
| A 原始基线 | `app/build/outputs/apk/debug/app-debug.apk` | `.tmp/build` | 无 | 无 |
| B Loader-only | `app/build/outputs/apk/loader-only/app-loader-only-debug.apk` | `.tmp/build-loader-only` | **无** | 无 |
| C Loader + events | `app/build/outputs/apk/modded/app-modded-debug.apk` | `.tmp/build-modded` | 有 | 无 |
| D Loader + events + 诊断 | `app/build/outputs/apk/diagnostic/app-diagnostic-debug.apk` | `.tmp/build-diagnostic` | 有 | **有**（仅显式任务） |

Gradle 任务自己调用 `Tools/build_modded_apk.py`，**不要**先手工跑一遍再跑 Gradle（会得到两套 blob/manifest 哈希）。
事件/诊断开关贯通 Gradle → `build_modded_apk.py --event-hooks` / `--diagnostic-hooks` →
`ModInjector` / `Phase21.PrototypeTests --target` → 构建 manifest → `verify_modded_apk.py` /
`verify_diagnostic_apk.py`；A/B/C/D 的输出与工作目录互相隔离。诊断版只在创建/推进/完成边记录
匿名事件环（32 条，目标桥用 MonoVM 已有的 `Monitor` 串行写），不调用公开存档事件；它**不是**
`SaveLoaded` 的实现。D3 仍是诊断候选，不得当作普通发布 APK。

诊断包同时需要一个只读读取器 `Mod/Phase22.Diagnostics`（普通 manifest mod，编译到 Android refs），
它只订阅 `Tick`、在目标桥 `SyncRoot` 下读取注入环，运行有界身份状态机并写自己的 schema 2
`phase22-trace.txt`（固定 4096 条记录缓冲、显式溢出/故障计数、节流写盘），不记录存档名/路径/内容。构建：

```powershell
dotnet build Mod/Phase22.Diagnostics -c Release -p:AndroidRefsDir=<65 refs>
```

默认与 `assembleDebug` 共用入库的 [`signing/debug.keystore`](signing/debug.keystore)（signer `858ef62d…`，与测试设备已装包一致）。
若目标设备上安装的包由其它密钥签名，用 `-Pkeystore` 指向**与该已安装包签名一致的长期密钥库**；不要把唯一副本放在会随清理消失的 `.tmp/` 或 `app/build` 里。
构建**不会**自动生成新 key：新 key 装不上已装的包，密钥缺失时脚本会直接拒绝。

最终校验（从**最终 APK 解出的程序集**验证“应有/应无”，不只相信构建 manifest）：

```powershell
python Tools/verify_modded_apk.py --candidate app/build/outputs/apk/modded/app-modded-debug.apk `
    --baseline app/build/outputs/apk/debug/app-debug.apk `
    --blob-manifest .tmp/build-modded/modded-build-manifest.json `
    --installed-apk <从设备拉回的 base.apk> `
    --report .tmp/verify-modded.json --dotnet <SDK>
```

`--baseline` 只用于“除 blob 外内容未变”的证明；**升级准入**看的是 candidate 与
**installed**（设备实际包）的签名。没有 installed 证据时报告 `NOT_VERIFIED`（UNKNOWN），
不会拿 baseline 冒充设备；多 signer/签名轮换未实现时明确拒绝。详见
[`docs/architecture/phase2.0.1-build-install.md`](docs/architecture/phase2.0.1-build-install.md)。

诊断候选从**最终 APK 解出的程序集**反验“诊断环存在 / A/B/C 不存在”，并核对包名、versionCode、
versionName 与签名：

```powershell
python Tools/verify_diagnostic_apk.py `
    --candidate app/build/outputs/apk/diagnostic/app-diagnostic-debug.apk `
    --baseline app/build/outputs/apk/debug/app-debug.apk `
    --loader-only app/build/outputs/apk/loader-only/app-loader-only-debug.apk `
    --event app/build/outputs/apk/modded/app-modded-debug.apk `
    --dotnet <SDK> --report .tmp/phase2.2-b2/logs/d3-apk-verify.json
```

该脚本不安装、不接触设备；设备运行时证据仍为 **NOT_RUN**，不能由它冒充。

最近一次验收过的交付副本放在 `final/`（`StardewValley-1.6.15.0-modded-test-debug.apk` +
`SHA256SUMS.txt` + `DELIVERY.md`）。APK 本体被 `*.apk` 规则忽略，只入库说明与校验和；
每次重新构建都会变（MVID 随机），所以**以 `final/SHA256SUMS.txt` 为准**。

签名准入：candidate 的 signer 与**设备上的 installed** 完全一致才能 `adb install -r` 原位升级；
不一致时不会静默卸载，只能在 Saves/Mods 已备份并逐文件校验后，由用户显式授权对指定测试机卸载重装
（卸载本身会删应用数据）。安装后必须用普通 `adb shell pm path` + `sha256sum` 证明设备字节。
详见 [构建/安装验证](docs/architecture/phase2.0.1-build-install.md) 与
[Phase 2.0.1 报告](docs/audit/phase2.0.1-report.md)；事件契约见
[`docs/architecture/phase2-events.md`](docs/architecture/phase2-events.md)。

### Mod Framework（C#）

用**游戏自带的程序集**当参考程序集编译，否则"用了运行时被裁掉的 BCL 成员"只会在设备上炸：

```powershell
# 0) 找到可用的 SDK（打印路径；找不到时退出码 1）
$dotnet = (pwsh -NoProfile -File Tools/find-dotnet.ps1).Trim()

# 1) 解出 65 个程序集（只需一次；.tmp/ 已 gitignore）
python Tools/AssemblyStore/store.py extract app/src/main/apkroot/assemblies/assemblies.blob .tmp/p113/refs --manifest app/src/main/apkroot/assemblies/assemblies.manifest
python Tools/AssemblyStore/store.py extract app/src/main/apkroot/assemblies/assemblies.arm64_v8a.blob .tmp/p113/refs --manifest app/src/main/apkroot/assemblies/assemblies.manifest

# 2) 编框架、示例 mod 与诊断 mod（AndroidRefsDir 必须是绝对路径）
$refs = (Resolve-Path .tmp/p113/refs).Path
& $dotnet build Mod/ModFramework.Runtime   -c Release -p:AndroidRefsDir=$refs
& $dotnet build Mod/ExampleMod.HelloWorld  -c Release -p:AndroidRefsDir=$refs
& $dotnet build Mod/P114.RuntimeProbe      -c Release -p:AndroidRefsDir=$refs
```

`Mod/ExampleMod.HelloWorld` 的输出目录**本身就是一个合法的 mod 包**
（`manifest.json` + `ExampleMod.HelloWorld.dll`）。怎么装到设备、怎么看日志见
[`docs/modding/creating-a-mod.md`](docs/modding/creating-a-mod.md)。

部署到设备**只走非破坏性门禁**（默认只读；安装需 `-InstallApproved`；签名不符直接停）：

```powershell
pwsh -NoProfile -File Tools/deploy-apk-safe.ps1                          # 只读预检 + 打印计划
pwsh -NoProfile -File Tools/deploy-apk-safe.ps1 -Serial <serial>         # 仍然只读
```

> 旧的 `Tools/deploy-apk.ps1` 会先 `adb uninstall`（**删存档**）。它现在默认拒绝执行；
> 即使传 `-LegacyDestructiveInstall`，还必须给 `-SavesBackupRoot <非空备份目录>` 与
> `-SavesBackupConfirmed`，否则不写设备。新增改动不要再依赖它。

### 无 Root Mods 部署（Phase 1.2.2 实现，Phase 1.2.3 真机验收）

`Tools/deploy-mods-safe.ps1` 负责**把 `Mods/` 放到游戏的应用专属外部目录**，不装 APK、不用 Root。
它和上面的 `deploy-apk-safe.ps1` 是两条独立链路：

| | `deploy-apk-safe.ps1` | `deploy-mods-safe.ps1` |
| --- | --- | --- |
| 目标 | 安装/替换 APK；Mods 推送写 `/data/data/<pkg>/files/Mods` | 只写 `files/Mods` 与 `files/.mods-deploy/<txid>` |
| 需要 Root | Mods 推送需要（`su -c` + chown） | **不需要** |
| 是否会装 APK | 会（`-InstallApproved`） | **从不** |

```powershell
# 1) 只读：设备 / 包 / 进程 / Mods / 未完成事务
pwsh -NoProfile -File Tools/deploy-mods-safe.ps1 -Action inspect -Serial <serial>

# 2) 只读：校验源树并输出逐文件计划（ADD / REPLACE / SKIP + SHA-256）
pwsh -NoProfile -File Tools/deploy-mods-safe.ps1 -Action plan -Serial <serial> -Source <完整 Mods 根>

# 3) dry-run：与 plan 等价，不写设备
pwsh -NoProfile -File Tools/deploy-mods-safe.ps1 -Action deploy -Serial <serial> -Source <完整 Mods 根>

# 4) 实际写入：必须同时给 -Apply 与显式 -Serial；有冲突还要逐个 -Overwrite
pwsh -NoProfile -File Tools/deploy-mods-safe.ps1 -Action deploy -Serial <serial> `
    -Source <完整 Mods 根> -Apply [-Overwrite "<相对路径>"]

# 5) 校验与回滚（回滚默认也是 dry-run）
pwsh -NoProfile -File Tools/deploy-mods-safe.ps1 -Action verify -Serial <serial> -Source <完整 Mods 根>
pwsh -NoProfile -File Tools/deploy-mods-safe.ps1 -Action rollback -Serial <serial> -TxId <txid> [-Apply]
```

| 行为 | 说明 |
| --- | --- |
| 写入白名单 | 只有 `.../files/Mods/**` 与 `.../files/.mods-deploy/<txid>/**`；不碰 `Saves`、`shared_prefs`、`databases`、`/data/data` |
| 默认模式 | `inspect`/`plan`/`verify` 只读；`deploy`/`rollback` 默认 dry-run |
| 写入授权 | `-Apply` **且** 显式 `-Serial`；单设备自动发现只用于只读命令 |
| 冲突 | 目标存在但内容不同 → 默认拒绝；只有 `-Overwrite` 精确列出的相对路径才允许替换 |
| 事务 | 先写 staging 并逐文件 SHA-256，再逐文件 `mv` 切换；journal 两阶段，**多文件不是原子事务** |
| 失败处置 | 退出码 `2` BLOCKED / `3` REFUSED / `4` FAILED（尽力回滚）/ `5` RECOVERY-REQUIRED（人工处理） |
| 不删除 | 旧版本进 `backup/`、回滚字节进 `rollback/`；工具不自动清理、不删除未知文件 |
| Android 版本 | 只在 Android 10（API 29）有真机证据；**API 30+ 的 apply 直接 fail-closed**（退出码 2），本工具不实现 SAF |
| 机器可读输出 | `-Json`（stdout）、`-JsonOut <file>`、`-ReportOut <file>`；设备端 journal 才是权威状态 |

> **真机状态（Phase 1.2.3）**：在 `6d72…`（V1963A / Android 10 / API 29）上真实执行了 inspect、plan、
> dry-run、`deploy -Apply`、verify，并用验收夹具覆盖 1 个 ADD 与同事务 rollback；生产集 11 文件全 SKIP。
> `REPLACE` 切换、Android 11+、其它设备和断电故障注入仍未验证。证据与限制见
> [`docs/audit/phase1.2.3-device-acceptance-report.md`](docs/audit/phase1.2.3-device-acceptance-report.md)。

### 测试

本地全量（需要上面解出的 65 个程序集）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\tests\run-all.ps1 -Refs .tmp\p113\refs
```

| 套件 | 命令 | 需要游戏程序集 |
| --- | --- | --- |
| CI 离线检查（13 项：Python/PS 语法、UTF-8、mojibake、manifest 夹具、schema、隐私、CI 结构） | `python Tools/tests/test_ci_offline.py` | ❌ |
| P114 静态安全审计（46 项：探针无原生代码、T11/T12 已编译隔离、部署无卸载路径） | `python Tools/tests/test_p114_probe.py` | ❌ |
| 隐私扫描 | `python Tools/privacy-scan.py` | ❌ |
| MuMu.Automation 合成主机测试（165 项：schema2 状态/背包/工具/种植/收获/交互/NPC/对话/walk_to/consume/load_save 预清 TitleMenu/幂等环/STALE_SESSION/协议校验） | `dotnet Tools/tests/AutomationTests` | ❌ |
| MuMu.Automation 真实程序集反射契约（131 项：真实 `StardewValley.dll` 元数据绑定/动态成员/signature） | `dotnet Tools/tests/AutomationContractTests -- <65 refs>` | ✅ |
| MuMu 自动化主机客户端 fake-adb 测试（28 项：协议 v2/session/能力/启动/超时/参数/load_save/Tick 停滞/进程失联/显式重启） | `python Tools/tests/test_mumu_control.py` | ❌ |
| v3 主机端 Agent 单元/集成测试（34 项：状态解析/能力策略/多步任务/失败重规划/菜单恢复/体力 defer/Tick 停滞/进程失联/超时/中断恢复/报告/同 id 重试） | `python Tools/tests/test_stardew_agent.py` | ❌ |
| v4 主机端 Agent 单元/集成测试（25 项：WorldModel provenance/未知/过期/不可达/增量与截断、动态评分解释、多任务、路径/Hoe 失败重规划、资源不足、隐藏 Litter、地图/NPC、中断恢复、长期目标/记忆） | `python Tools/tests/test_stardew_agent_v4.py` | ❌ |
| adb 解析自测（10 项，不连设备） | `powershell -File Tools/tests/test_device_precheck.ps1` | ❌ |
| 部署门禁 fake adb 自测（101 项，不连设备） | `powershell -File Tools/tests/test_deploy_safe.ps1` | ❌ |
| 生产 Injector 合成夹具（30 项：返回/分支/EH/短分支/精确签名/部分注入/输出身份） | `dotnet .../InjectorTests.dll` | ❌ |
| Phase 2.1/2.2 原型与状态机（124 项：协调器、注入、有界身份、A/B 迟到、重复、取消、跨日、并发写） | `dotnet .../Phase21.PrototypeTests.dll` | ❌ |
| Phase 2.2 轨迹校验器自测（52 项：schema 1 兼容 + schema 2 S1–S7、归属/迟到/跨 epoch、缺口/溢出/错误线程/未知状态） | `python Tools/check_phase22_trace.py --self-test` | ❌ |
| 1.1.0→1.2.0 接口二进制兼容（1 项：旧 OnTick 在追加成员后仍可调用） | `dotnet Tools/tests/CompatHarness/bin/Release/net8.0/CompatHarness.dll Tools/tests/CompatConsumer/bin/Release/net8.0/CompatConsumer.dll` | ❌ |
| Loader 单元 + 宿主 + P114 探针（53 项驱动 / 552 项内部） | `python Tools/tests/test_loader.py --refs .tmp/p113/refs` | 示例 mod 与 65 程序集差分需要（缺则 SKIP） |
| 注入 / 容器 / Loader 契约（39 项） | `python Tools/tests/test_mod_pipeline.py --refs .tmp/p113/refs` | ✅ |
| 无 Root Mods 部署 fake-adb 套件（76 项，不连设备、不用 Root） | `powershell -File Tools/tests/test_deploy_mods_safe.ps1` | ❌ |
| E0 只读设备预检 | `powershell -File Tools/device-precheck.ps1` | ❌（需要设备） |
| 备份复核（只读） | `python Tools/validate-test-backup.py --root <backup>` | ❌ |

**CI（`.github/workflows/ci.yml`）只跑不需要游戏程序集的部分**：
`test_ci_offline.py`、`test_modded_build.py`、`test_apk_admission.py`、`test_p114_probe.py`、`privacy-scan.py`、
`check_phase22_trace.py --self-test`、`test_mumu_control.py`、`test_stardew_agent.py`、`AutomationTests`、ModInjector/Runtime/P114/FixtureMod 构建、InjectorTests、
Phase 2.1/2.2 PrototypeTests、`test_loader.py`（无 `--refs`），以及一个 Windows job 跑三个
PowerShell 门禁（`test_device_precheck.ps1`、`test_deploy_safe.ps1`、`test_deploy_mods_safe.ps1`）。
三个门禁全部使用 fake adb，不需要真实设备、ADB server、Root 或任何凭据。
依赖游戏程序集的套件（含 65 程序集的解析差分 `--diff-refs`、目标 DLL 诊断静态改写 `--target`）在 CI 里显式标 **SKIPPED**，不会伪装成通过。
任何 E1/E2 设备证据都没有——那需要一台 ARM64 物理设备。

## 二次开发

### 改 APK 打包行为

补丁是一个接口，加新改动只需实现并注册：

```kotlin
interface ApkPatch {
    val name: String                 // 构建日志里显示
    fun apply(decodedDir: Path)      // 改 .tmp/build/decoded 里的工程树
}
```

常见改法：改 `app/src/main/AndroidManifest.xml`（权限/组件）、替换
`app/src/main/assets/Content` 下的贴图或数据、往 `app/src/main/res` 加资源。
改 dex 级行为需要额外工具，本工程刻意不碰。

### 写一个 mod

- 格式与错误码：[`docs/modding/manifest-spec.md`](docs/modding/manifest-spec.md)
- 从零开始：[`docs/modding/creating-a-mod.md`](docs/modding/creating-a-mod.md)
- 能用哪些 BCL API（重要）：[`docs/architecture/phase1-runtime-constraints.md`](docs/architecture/phase1-runtime-constraints.md)
- 需要"测量运行时"而不是"改玩法"时，看 [`Mod/P114.RuntimeProbe/README.md`](Mod/P114.RuntimeProbe/README.md)：
  它是一个**普通 manifest mod**，演示了 private dependency、只读诊断、以及把报告写到自己包目录的完整做法。

最小可用代码：

```csharp
using ModFramework.Runtime;

public sealed class Entry : IModEntry
{
    public void Initialize(IModContext context)
        => context.Log.Info("hello from " + context.ModId);
}
```

### MuMu 自动化控制层

完整接口、协议 schema 2、部署与动作边界见 [`Mod/MuMu.Automation/README.md`](Mod/MuMu.Automation/README.md)、
[`docs/architecture/automation-control-layer.md`](docs/architecture/automation-control-layer.md) 与
[`docs/audit/automation-v2-report.md`](docs/audit/automation-v2-report.md)。
主机侧只使用 IPC 文件（adb 作通信载体与 `am start` 启动），不解析截图、不点击坐标；所有游戏对象访问在 mod 的 `OnTick` 回调中执行：

```powershell
# 按 Android 运行时形状构建（只需部署 manifest.json + MuMu.Automation.dll，Runtime 留在 Mods 根目录）
dotnet build Mod/MuMu.Automation -c Release "-p:AndroidRefsDir=<65 refs 目录>"

# 主机控制（需要带 Loader + Tick 的普通事件版 APK，如 C；不要用诊断版 D）
python Tools/mumu_control.py --serial <serial> state
python Tools/mumu_control.py --serial <serial> capabilities
python Tools/mumu_control.py --serial <serial> ping
python Tools/mumu_control.py --serial <serial> launch
python Tools/mumu_control.py --serial <serial> load-save <专用测试存档名>
python Tools/mumu_control.py --serial <serial> action pause_time
python Tools/mumu_control.py --serial <serial> action set_time --arg time=600
python Tools/mumu_control.py --serial <serial> action add_money --arg delta=100 --command-id my-id-1
```

也可作为 Python 模块复用：`from Tools.mumu_control import MuMuControl`（`read_state/read_capabilities/action/wait_for_state/
launch_game/load_save`；`ControlTimeout.command_id` 可安全重试）。
`load_save` 必须异步等待，并在直接 `SaveGame.Load` 完成后调用一次 `close_menu` 清除残留 `TitleMenu`（`load-save`/`load_save`
帮助函数已封装）。MuMu 真机验收结果、`SaveGame.Load` 加载停滞保留与仅主机验证的动作清单见上述报告；`plant/harvest/consume`
等未在真机验证的能力不宣称真机 PASS。

### 自主游戏 Agent v4（通用动态任务）

主机端自主 Agent 在 v2 动作/IPC 之上运行（不截图/不 OCR/不触摸、不修改 Mod 通信协议、v4 不需工作坐标或固定路线）。主机测试与真机动作验收通过；完整真机 `autonomous_day` 因存档加载环境 HOLD 记录为 NOT_RUN，详见报告：

```powershell
$adb = 'D:\Program Files\MuMuPlayer\nx_main\adb.exe'
python Tools/mumu_agent.py --adb $adb --serial 127.0.0.1:16384 inspect
python Tools/mumu_agent.py --adb $adb --serial 127.0.0.1:16384 run `
    --task autonomous_day --till 3 --water 3 --max-resource 3 `
    --map-probe-budget 12 --scan-radius 8 --max-steps 100 --timeout 60 `
    --max-replans 20 --min-stamina-reserve 8 --work-end 18:00 `
    --memory .tmp\agent-runs\v4\memory.json --report-dir .tmp\agent-runs\v4

# 旧 v3 固定目标回归路径仍保留（不用于 v4 自主验收）
python Tools/mumu_agent.py --adb $adb --serial 127.0.0.1:16384 run `
    --task farm_daily --clear-litter 0 --till 1 --water 1 --work-x 70 --work-y 21 `
    --scan-radius 8 --max-steps 80 --timeout 120 --max-replans 8 `
    --report-dir .tmp\agent-runs\farm-daily
```

完整模块、`--load-save/--resume/--allow-process-recovery`、报告格式见
[`Tools/stardew_agent/README.md`](Tools/stardew_agent/README.md)，架构见
[`docs/architecture/automation-agent-v4.md`](docs/architecture/automation-agent-v4.md)，真实运行/原始证据/边界见
[`docs/audit/automation-v4-report.md`](docs/audit/automation-v4-report.md)。v3 历史架构与报告
[`automation-agent-v3.md`](docs/architecture/automation-agent-v3.md)、[`automation-v3-report.md`](docs/audit/automation-v3-report.md) 保留。
`MuMu.Automation` 保持 **2.1.0**（协议仍为 2，v4 未改 Mod）：
`load_save` 在调用 `SaveGame.Load` 前清除已识别的 `TitleMenu`；但 MuMu 异步加载仍有环境级间歇停滞，只建议在已备份的专用测试存档上使用，并依赖主机 Tick 守卫快速报错。

### 改 Loader

先读 [`docs/architecture/phase1-loader-design.md`](docs/architecture/phase1-loader-design.md)。
三条硬约束：

1. `Mod/ModFramework.Runtime` 里**不能**用 `System.Linq`、`System.Text.Json`、`FileInfo`/`DirectoryInfo`、
   `Directory.GetFiles`、`Environment.CurrentDirectory`、`Version.TryParse`——运行时没有。
   改完必须用 `-p:AndroidRefsDir=…` 编一遍。
2. 不要给 `Loader` 加第二个叫 `Start` 的方法：Bootstrap 的 IL 用 `Type.GetMethod("Start")`。
3. **不要试图"顺手"用桌面 .NET 的便利 API 读程序集身份**。裁剪后的运行时里：

   | 想用 | 实际 | 替代 |
   | --- | --- | --- |
   | `AssemblyName.GetAssemblyName(path)` | ❌ 被裁掉 | `AssemblyMetadata.cs` 自己读 PE/CLI 元数据 |
   | `AssemblyName.GetPublicKey()` | ❌ 被裁掉（Phase 1.1.1 实测） | `GetPublicKeyToken()`；完整公钥 → Token 由 `PublicKeyToken.cs` 按 ECMA-335 派生 |
   | `SHA256.Create()` / `HashAlgorithm` | ❌ 被裁掉 | `SHA256.HashData(byte[])`（存在）；**没有**弱摘要回退，拿不到就退回逐字节比较 |
   | `FileInfo` / `DirectoryInfo` | ❌ 被裁掉 | `File.OpenRead` + `FileStream.Length` |
   | `Assembly.LoadFrom` | ✅ 存在 | 唯一可用的外部程序集加载方式 |

   这几条不是文档推测：`docs/audit/phase1.1-evidence-index.md` 里有针对游戏 65 个参考程序集的
   编译期证据（含"这些 API 不存在"的对照实验）。
