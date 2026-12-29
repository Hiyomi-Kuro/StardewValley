# Tools

构建期工具。全部离线可跑，不依赖设备。

| 工具 | 语言 | 作用 |
| --- | --- | --- |
| `ModInjector` | C# / net8.0 / Mono.Cecil | 把 Bootstrap 合并进 `StardewValley.dll`，并在指定的 `MainActivity` 方法首行插入调用 |
| `AssemblyStore` | Python 3（无第三方依赖） | 读写 `assemblies.blob`（XABA v1 + XALZ/LZ4），把改好的程序集**原位替换**回去 |
| `deploy-apk-safe.ps1` | PowerShell（ASCII） | **部署入口**：默认只读；安装需 `-InstallApproved`、推送需 `-PushModsApproved`；推送**递归**还原完整 Mods 目录树并逐文件校验远端 SHA-256；已存在相同内容跳过、不同内容 fail-closed（除非 `-OverwriteModsApproved`）；签名不一致/不可读时 fail-closed，**任何路径都不卸载、不清数据** |
| `deploy-apk.ps1` | PowerShell（ASCII） | **已弃用/危险**：Phase 0 的"构建 → 卸载重装 → 用设备端 sha256 证明装的是这个包"。卸载会删存档；现在不传 `-LegacyDestructiveInstall` 就只构建、不碰设备 |
| `device-precheck.ps1` | PowerShell（ASCII） | E0 只读设备预检（ABI/API/包信息/APK 哈希/残留文件），默认不改设备；`-ResolveAdbOnly` 只做 adb 定位自检；`-HashFiles` 接受重复参数或逗号分隔列表 |
| `find-dotnet.ps1` | PowerShell（ASCII） | 发现可用的 .NET SDK（`-Dotnet` → `$env:STARDEW_DOTNET` → `.tmp/*/dotnet` → `PATH`），要求 `--list-sdks` 非空 |
| `validate-test-backup.py` | Python 3 | **只读**复核设备备份：按 `MANIFEST.json` 重算 size + SHA-256、校验文件数与总字节；不连设备、不写备份 |
| `verify_diagnostic_apk.py` | Python 3 | **只读**从 A/B/C/D 最终 APK 解出程序集，反验诊断环存在/缺失、包名/versionCode/versionName 与签名；不装设备 |
| `check_phase22_trace.py` | Python 3 | **只读**校验 Phase 2.2 设备轨迹（S1–S7）：schema 2 校验显式状态列、归属/旧尝试迟到/跨 epoch、错误线程、W 快照与 `currentTid`、缓冲区/故障计数；schema 1 保留原语义。`--self-test` 52 项合成用例，不连设备 |
| `mumu_control.py` | Python 3 | **MuMu 自动化主机控制**：通过 adb 读写 mod IPC 文件（不截图/不点坐标）查询真实状态、发送高层动作、等待匹配结果；含 Tick 停滞/进程失联检测与显式安全重启 |
| `mumu_agent.py` + `stardew_agent/` | Python 3 | **v4 通用主机端自主 Agent**：沿用 v3 的 GameObserver/ActionExecutor/StateVerifier/RecoveryManager/AgentController 并升级 WorldModel/TaskPlanner；动态任务发现/评分/解释、农场/资源/NPC/地图探索、长期目标与 provenance 分离记忆；保留 v3 `farm_daily`，详见 `stardew_agent/README.md` |
| `tests/test_mumu_control.py` | Python 3 | `mumu_control.py` + fake adb/模拟等待离线自测（28 项：协议/状态/能力/原子写/超时/退出码/load_save/Tick stall/process lost/显式重启/幂等重试） |
| `tests/test_stardew_agent.py` | Python 3 | v3 Agent 34 项 unittest（保留兼容回归：解析/能力策略/规划/验证/失败重规划/体力 defer/菜单恢复/Tick stall/进程失联/中断恢复/报告/同 id 重试） |
| `tests/test_stardew_agent_v4.py` | Python 3 | v4 Agent 25 项 unittest/integration（WorldModel provenance/unknown/stale/不可达/增量截断、动态评分解释、多任务、路径与 Hoe 失败重规划、资源不足、隐藏 Litter 局部扫描、地图/ NPC、中断恢复、长期记忆/目标） |
| `tests/AutomationTests/` | C# 控制台 | `MuMu.Automation` 的宿主模型测试（165 项：合成 `StardewValley` 类型 + 真实 mod，覆盖状态/动作/幂等/参数校验/load_save 预清 TitleMenu），不需要设备 |
| `tests/test_mod_pipeline.py` | Python 3 | 注入器 + 容器的离线回归（39 项，含负向用例；**需要游戏程序集**） |
| `tests/LoaderContract/` | C# 桌面宿主 | 验证 `Loader.Start()` 返回契约（成功返回 null + 落盘报告） |
| `tests/ModFramework.Tests/` | C# 控制台 | Loader 的单元 + 宿主 + P114 探针测试（552 项），不需要设备 |
| `tests/PrototypeTests/` | C# 控制台 | Phase 2.1/2.2 原型：协调器模型 + 合成 Cecil 注入 + 诊断环/有界身份状态机/并发写序列化（124 项），不需要设备 |
| `tests/CompatHarness/` | C# 控制台 | host-only 1.1.0→1.2.0 接口二进制兼容探针（旧 OnTick 仍可调用），不发布 |
| `tests/FixtureMods/` | C# | 测试用 mod 包（一个 dll 内含 8 种入口形态 + 一个私有依赖 dll） |
| `tests/fixtures/manifests/` | JSON | 25 个 manifest 夹具 + `index.json` 期望表 |
| `tests/test_loader.py` | Python 3 | 构建并运行 Loader 测试（含 P114 探针包；`--refs` 时 P114 也强制用 `AndroidRefsDir` 构建） |
| `tests/InjectorTests/` | C# 控制台 | 生产 `ModInjector` 合成夹具（30 项：返回边、分支/EH 边界、短分支、目标精确匹配、部分/绕过拒绝、输出身份保持），不需要设备 |
| `tests/test_ci_offline.py` | Python 3 | CI 可跑的 13 项检查（语法/编码/夹具/schema/隐私/CI 结构） |
| `tests/test_p114_probe.py` | Python 3 | P114 静态安全审计（46 项：默认探针路径无原生代码、T11/T12 已编译隔离、部署脚本无卸载路径） |
| `tests/test_device_precheck.ps1` | PowerShell | adb 解析自测（10 项，不连设备） |
| `tests/test_deploy_safe.ps1` | PowerShell | 部署门禁 fake adb 自测（101 项，不连设备）。fake adb **模拟设备文件系统**：断言远端目录树、每个文件 SHA-256、覆盖保护、staging 清理、UID/GID 校验、失败路径，并断言危险命令未被调用 |
| `tests/run-all.ps1` | PowerShell | 一键跑全部本地套件并输出汇总表 |
| `tests/toolchain.py` | Python 3 | 两个 Python 驱动共用的 SDK 发现（不写死用户目录） |
| `privacy-scan.py` | Python 3 | 隐私/秘密扫描（用户目录、token、私钥、设备序列号） |

**部署入口只有 `deploy-apk-safe.ps1`。** 默认运行不会写设备：

```powershell
pwsh -NoProfile -File Tools/deploy-apk-safe.ps1                 # 只读预检 + 打印将要执行的命令
pwsh -NoProfile -File Tools/deploy-apk-safe.ps1 -InstallApproved # 同签名覆盖安装（需批准）
pwsh -NoProfile -File Tools/deploy-apk-safe.ps1 -PushModsApproved -Serial <serial> -ModsSourceDirectory <完整 Mods 根目录>
```

`-ModsSourceDirectory` 指的是**完整的 Mods 根目录**（不是某个 Mod 的子目录）。脚本会：
递归枚举全部普通文件 → 按相对路径推到唯一 staging 目录 → **全部**远端 SHA-256 校验通过后
才复制到 `/data/data/<pkg>/files/Mods` → 再次逐文件校验并检查属主/权限 → 清理 staging。
目标已存在同路径文件时：内容相同跳过，内容不同 fail-closed（`-OverwriteModsApproved` 才覆盖）。
它绝不清空或替换整个 Mods 目录，也不会删掉别的 Mod。

它守住的是 Phase 0 那条教训的反面：**不要为了"证明装的是哪个包"而卸载玩家游戏**。
已安装包与本地 APK 摘要一致时根本不需要重装；签名无法证明时脚本停下来要人工核验，
而不是"卸载重装试试"。

旧的 `Tools/deploy-apk.ps1` 保留只为审计历史构建链路：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Tools/deploy-apk.ps1 -Restore   # 只还原仓库 blob
# 不允许：不传 -LegacyDestructiveInstall 时它会拒绝继续（退出码 2）
```

> **Phase 0.5 布局变更**：`.tmp/phase0/` 已清空。旧脚本仍用 `.tmp/phase0.5/`：
> `out/assemblies.original.blob`（原始 blob 备份）、`artifacts/`（构建产物）。缺任何一个都会直接报缺什么，
> 不再静默失败。默认 `-HookMethod OnCreate` 是 Phase 0 实际验证过的那一版；ADR 的首选注入点是
> `OnCreatePartTwo`，用 `-HookMethod OnCreatePartTwo` 切换。
> 私有 SDK 与 refs 目录不再假设固定路径：`Tools/find-dotnet.ps1` 与
> `python Tools/tests/test_loader.py --refs <dir>` 都接受显式路径。

---

## ModInjector

```powershell
# 构建（$dotnet 来自 `pwsh -File Tools/find-dotnet.ps1`，必须是带 SDK 的主机）
$dotnet = (pwsh -NoProfile -File Tools/find-dotnet.ps1).Trim()
& $dotnet build Tools\ModInjector\ModInjector.csproj -c Release --artifacts-path .tmp\p114\injector

# 注入
& $dotnet <out>/ModInjector.dll patch <in.dll> <out.dll> `
    [--hook-method OnCreatePartTwo] [--loader-api loadfrom|load] [--refs-dir <dir>] [--mode append] [--no-catch]

# 校验（不看写入方，重新读文件；会打印实际注入的加载 API）
& $dotnet <out>/ModInjector.dll verify <out.dll>
```

注入的 `Bootstrap.Start()` 实际 IL 语义（`Program.EmitBootstrap`，**不是**"失败就 return"）：

```csharp
// stage-1..4 各自抛带阶段号的异常；stage-5 把非 null 的 Loader 返回值当异常抛出。
try {
    if (!File.Exists(modsDir + "/ModFramework.Runtime.dll")) throw new Exception("stage-1:file-missing");
    var asm = Assembly.LoadFrom(path);                       // 默认；load(byte[]) 在本运行时不存在
    if (asm == null) throw new Exception("stage-2:assembly-null");
    var t = asm.GetType("ModFramework.Runtime.Loader");
    if (t == null) throw new Exception("stage-3:type-null");
    var m = t.GetMethod("Start");
    if (m == null) throw new Exception("stage-4:method-null");
    var report = (string)m.Invoke(null, null);
    if (report != null) throw new Exception(report);          // Loader 约定：成功返回 null
} catch (Exception) { /* 默认吞掉：模组问题不能阻止游戏启动 */ }
```

要点：

- **默认 `--loader-api loadfrom`**。`Assembly.Load(byte[])` 在本 APK 的裁剪运行时里不存在
  （JIT 阶段 `MissingMethodException`），旧默认值会让默认构建**静默不加载模组**；
  `--loader-api load` 只用于复现该历史失败。
- **失败语义**：默认吞异常（游戏照常启动，但阶段异常不进 logcat）；
  诊断用 `--no-catch`（catch 里 `rethrow`，以 `JavaProxyThrowable` 进 logcat）。
  `Loader.Start()` 自己会把报告写到 `loader-report.txt`，所以默认构建也有磁盘证据。
- 幂等：已存在 `ModFramework.Bootstrap` 时只检查/补插 hook call，不重复注入；
- 强制换新 MVID（否则 AOT 镜像与缓存会认为程序集没变）；
- 写完立即**重新读回**产物做结构校验（`IlChecks`：类型/调用/分支/leave/栈深）。
- `--refs-dir`：`<in.dll>` 不在其余 64 个程序集旁边时，Cecil 解析自定义特性会失败；
  把提取目录传进来即可。

## AssemblyStore

```powershell
python Tools/AssemblyStore/store.py list     <blob> [--manifest <m>] [--blob-id <id>]
python Tools/AssemblyStore/store.py extract  <blob> <outdir> [--manifest <m>] [--blob-id <id>]
python Tools/AssemblyStore/store.py selftest <blob>            # LZ4 编解码往返
python Tools/AssemblyStore/store.py replace  <blob> <name> <newdll> <outblob> [--manifest <m>]
python Tools/AssemblyStore/store.py verify   <blob> [--manifest <m>] [<name>=<sha256> ...]
```

设计要点（为什么要"原位替换"而不是"新增条目"）：

`assemblies.blob` = `header(20)` + `entry_count×24 条目表` + `gap(实测 total_count×40 的
hash→(store,index) 映射表)` + 负载。新增条目必须同步改 gap 表和 `libxamarin-app.so` 里的
`assembly_image_cache`；**原位替换**则条目数、gap 表、版本号全不变，只在结构内重算偏移/大小。
详见 `docs/audit/adr-0001-mod-injection.md` §D3。

**`XALZ` 头的第二个 u32 是 `descriptor_index`**（`libxamarin-app.so` 里 16 字节尺寸表的下标），
重建时必须原样保留——写成 0 会触发
`Compressed assembly ... is larger than when the application was built`（Phase 0 的坑）。

已验证（Phase 0.5 重跑，见 `docs/audit/phase0.5-evidence-index.md` §2）：

- LZ4 编码器 58/58 条目往返一致；
- 替换 `StardewValley` 后，57 个条目与原 blob **逐字节相同**，被替换条目**解压后**与补丁文件逐字节相同；
- `entry_count=58` / `total_count=65` / `gap=2600` / `version=1` / 全部 58 个 `descriptor_index` 不变；
- 58 个条目解压后都是合法 PE；`verify` 对错误哈希返回非 0。

已知取舍：自研贪心 LZ4 压缩率约 40%，原厂（LZ4 HC）约 33%；被替换的条目会变大
（`StardewValley` 9,280,000 → 9,261,568 原始字节，存储 3,114,006 → 3,709,295，blob 5,588,326 → 6,183,615）。
体积变化不影响加载（校验用的是 `descriptor_index` 对应的**上限**）。

### 架构存储（`assemblies.arm64_v8a.blob`）

同一个 manifest 里有 65 行，用 `Blob ID` 列区分：`000` = 主存储（58 条），`001` = 架构存储（7 条）。
`store.py` 以前写死 `000`，于是 `extract` 架构 blob 会把 `System.Private.CoreLib`
命名成 `_Microsoft.Android.Resource.Designer`（内容与文件名不符）。
现在按 `entry_count` 自动判定 `Blob ID`，判定不唯一时直接报错；也可用 `--blob-id 001` 显式指定。

## mod-enabled APK 构建（Phase 1.1.7 / 1.1.8）

`Tools/ModInjector` 与 `Tools/AssemblyStore/store.py` 已经由两个脚本接进**正式的** APK 构建入口；
不再需要手工"解包 → patch → replace → 放回 `apkroot`"。

签名 key 必须是**项目外长期密钥库**里的那一份：
`%USERPROFILE%\.android\keystores\StardewValley\`（Phase 1.1.8 起）。不要用 `.work/`、`.tmp/`
或构建输出里的副本——那些位置会被清理，且"唯一副本放在临时目录"本身就是事故来源。

```powershell
# 1) 准备注入后的 blob（只读源树；产物在 .tmp/build-modded）
python Tools/build_modded_apk.py `
    --dotnet <dotnet-8.0.404> `
    --work .tmp/build-modded `
    --out-blob .tmp/build-modded/modded-assemblies.blob `
    --manifest-json .tmp/build-modded/modded-build-manifest.json

# 2) 打包（独立产物；baseline app-debug.apk 不受影响）
.\gradlew.bat :app:assembleModdedDebug `
    "-Pdotnet=<dotnet-8.0.404>" `
    "-Pkeystore=$env:USERPROFILE\.android\keystores\StardewValley\stardewvalley-test-signing.keystore"

# 3) 静态验收 + 签名连续性判定
python Tools/verify_modded_apk.py `
    --candidate app/build/outputs/apk/modded/app-modded-debug.apk `
    --baseline app/build/outputs/apk/debug/app-debug.apk `
    --blob-manifest .tmp/build-modded/modded-build-manifest.json `
    --report .tmp/build-modded/modded-apk-verify.json `
    --keystore "$env:USERPROFILE\.android\keystores\StardewValley\stardewvalley-test-signing.keystore"
```

要点：

| 项 | 行为 |
| --- | --- |
| `assembleDebug` | **baseline**：不注入，仍输出 `app/build/outputs/apk/debug/app-debug.apk` |
| `assembleModdedDebug` | 注入 `Bootstrap.Start()`，输出 `app/build/outputs/apk/modded/app-modded-debug.apk`，work dir `.tmp/build-modded` |
| 源树 | `app/src/main/apkroot` **永远不被写回**；`build_modded_apk.py` 的 `--out-blob` 没有默认值 |
| 注入校验 | hook 必须是首条有效 IL、MVID 必须变、API 必须是 `Assembly.LoadFrom(string)`、烘焙 Mods 根必须是外部路径 |
| 尺寸上限 | patched 解压长度必须 ≤ `libxamarin-app.so` 尺寸表（`descriptor_index=7` → 9,280,000）；超限直接失败，不填充 |
| 签名 | `--require-existing-keystore`：keystore 缺失时**失败**，绝不自动生成新 key（新 key 装不上已装的包） |

`verify_modded_apk.py` 的最后一项是**安装准入**判定：候选 signer 必须与 baseline（= 已安装包）完全一致，
否则状态为 `UPDATE_INCOMPATIBLE_RISK`（退出码仍为 0——那是门禁 BLOCKED，不是构建失败）。
signer 不一致时的合法路径只有"备份校验后卸载重装"，见 `docs/audit/phase1.1.8-report.md`。

### 交付副本与备份复核

- 验收过的候选包复制到 `final/`（稳定路径），并写 `final/SHA256SUMS.txt` 与 `final/DELIVERY.md`；
  APK 本体被 `*.apk` 规则忽略，只入库说明与校验和。每次重建 MVID 都会变，所以**以校验和为准**。
- 装机前的项目外备份用 `python Tools/validate-test-backup.py --root <备份根>` 复核：
  只读、逐文件重算 size + SHA-256、校验文件数与总字节，不连设备。

## 离线回归

一键跑全部（需要 65 个程序集；没有则相关套件标 SKIPPED）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\tests\run-all.ps1 -Refs .tmp\p113\refs
```

| 套件 | 命令 | 项数 | 需要游戏程序集 |
| --- | --- | --- | --- |
| CI 离线检查 | `python Tools/tests/test_ci_offline.py` | 13 | ❌ |
| mod-enabled 构建静态检查 | `python Tools/tests/test_modded_build.py` | 55 | ❌ |
| P114 静态安全审计 | `python Tools/tests/test_p114_probe.py` | 46 | ❌ |
| 隐私扫描 | `python Tools/privacy-scan.py` | — | ❌ |
| adb 解析自测 | `powershell -File Tools/tests/test_device_precheck.ps1` | 10 | ❌ |
| 部署门禁 fake adb 自测 | `powershell -File Tools/tests/test_deploy_safe.ps1` | 101 | ❌ |
| Loader 单元 + 宿主 + P114 探针 | `python Tools/tests/test_loader.py [--refs <dir>]` | 53 驱动 + 552 内部 | 示例 mod 部分需要 |
| 注入 / 容器 / Loader 契约 | `python Tools/tests/test_mod_pipeline.py --refs <dir>` | 39 | ✅ |
| 生产 Injector 合成夹具 | `dotnet .../InjectorTests.dll` | 30 | ❌ |
| Phase 2.1/2.2 原型与状态机 | `dotnet .../Phase21.PrototypeTests.dll` | 124 | ❌（目标改写另需 `--target` 与真实 refs） |
| Phase 2.2 轨迹校验器自测 | `python Tools/check_phase22_trace.py --self-test` | 52 | ❌ |
| MuMu 控制层 fake-adb/等待保护 | `python Tools/tests/test_mumu_control.py` | 28 | ❌ |
| v3 主机端自主 Agent 兼容回归 | `python Tools/tests/test_stardew_agent.py` | 34 | ❌ |
| v4 主机端自主 Agent | `python Tools/tests/test_stardew_agent_v4.py` | 25 | ❌ |
| MuMu.Automation 合成主机 | `dotnet Tools/tests/AutomationTests` | 165 | ❌ |
| MuMu.Automation 真实反射契约 | `dotnet Tools/tests/AutomationContractTests -- <refs>` | 131 | ✅ |
| E0 只读预检 | `powershell -File Tools/device-precheck.ps1` | — | ❌（需要设备） |

自主 Agent 运行（需已启动游戏且位于可操作世界；只读/结构化动作，无截图或坐标点击）：

```powershell
python Tools/mumu_agent.py --adb "D:\Program Files\MuMuPlayer\nx_main\adb.exe" `
    --serial 127.0.0.1:16384 inspect
python Tools/mumu_agent.py --adb "D:\Program Files\MuMuPlayer\nx_main\adb.exe" `
    --serial 127.0.0.1:16384 run --task farm_daily --clear-litter 0 --till 1 --water 1 `
    --work-x 70 --work-y 21 --scan-radius 8 --max-steps 80 --timeout 120 `
    --report-dir .tmp\agent-runs\farm-daily
```

`--work-x/--work-y` 是可选的已确认可耕目标田块；Agent 仍会 `get_tile`、计算相邻站位、真实 `walk_to`/Hoe/WateringCan 并用 `get_tile` 回读验证。完整参数、报告文件与安全策略见 [`stardew_agent/README.md`](stardew_agent/README.md) 和 `docs/architecture/automation-agent-v3.md`。

### 自主游戏 Agent v4（通用动态任务）

v4 不指定工作坐标或固定路线；在已加载的专用测试存档上示例：

```powershell
python Tools/mumu_agent.py --adb "D:\Program Files\MuMuPlayer\nx_main\adb.exe" `
    --serial 127.0.0.1:16384 run --task autonomous_day --till 3 --water 3 --max-resource 3 `
    --map-probe-budget 12 --scan-radius 8 --max-steps 100 --timeout 60 --max-replans 20 `
    --min-stamina-reserve 8 --work-end 18:00 --memory .tmp\agent-runs\v4\memory.json `
    --report-dir .tmp\agent-runs\v4
```

`save_game/sleep` 仍 UNSUPPORTED；`plant/harvest/consume/answer_dialogue/advance_dialogue` 等未真机验收动作默认只在 NOT_RUN 报告，不进入自主执行。真机运行/原始证据见 [`docs/audit/automation-v4-report.md`](docs/audit/automation-v4-report.md)，架构见 [`docs/architecture/automation-agent-v4.md`](docs/architecture/automation-agent-v4.md)。

`test_mod_pipeline.py` 覆盖：默认加载 API 必须是 `loadfrom`（负向对照 `--loader-api load` 可复现
`load(byte[])`）、注入后结构校验、MVID 变更、幂等重跑、容器原位替换的全部不变量、
`verify` 的负向用例、`Loader.Start()` 成功返回 null 且落盘报告、
以及"Runtime 仍能用 Android 参考程序集编译"。

`test_loader.py` 覆盖：SemVer / 版本范围 / JSON / 25 个 manifest 夹具 / 发现 / 依赖图（含环与确定性）/
状态机 / 错误码 / 11 种 mod 包形态的端到端 / 重复运行 / 重入 / 私有依赖解析 / 示例 mod 全链路，
并在 Phase 1.1.4 起构建 P114 探针包、用真实 Loader 跑 R-01…R-14。

`test_p114_probe.py` 只读源码，拦住两类回归：默认探针路径里出现 P/Invoke/mprotect/detour/unsafe，
以及部署脚本里出现可执行的 `uninstall` / `pm clear` / `force-stop`。

### 编码事故的防线

`Tools/`、`Mod/` 里的源文件**不要**用 `Get-Content` / `Set-Content` 往返（会把中文注释变成乱码，
甚至把下一行代码并进注释）。需要改就用编辑工具或 Python 显式 UTF-8。
CI 现在会拦住新的乱码：`test_ci_offline.py` 检查私用区字符与 24 个已知 mojibake 记号，
并检查所有会被发布的文本文件都是合法 UTF-8。

## 完整链路（E1 需要，尚未在真机执行）

```text
python Tools/build_modded_apk.py        # extract blob → ModInjector patch/verify → store.py replace
   → gradlew assembleModdedDebug        # apktool + zipalign + apksigner（独立产物）
   → verify_modded_apk.py               # 条目逐 CRC 比对 + 签名连续性判定
   → deploy-apk-safe.ps1（默认只读；-InstallApproved 同签名覆盖；-PushModsApproved 放 Mods）
   → 启动 → 取 loader.log / loader-report.txt / probe-output/phase1.1.4.txt
```

> Phase 1.1.7 起**没有**"把 blob 放回 `app/src/main/apkroot` 再 `assembleDebug`"这一步：
> 那会让 baseline 构建意外带上注入。注入只走 `assembleModdedDebug` 的独立输入。

> Phase 1.1.4 起**没有** `adb uninstall` 这一步。旧的 `deploy-apk.ps1` 之所以要先卸载，
> 是因为它假设每次都是"自签名包换掉官方包"；那会删存档。现在的门禁要求"能证明签名一致才覆盖"，
> 证明不了就停下来让人判断。

Phase 0.5 已经把 `.tmp/phase0.5/out/` 里的测试包准备好（`sv.full.dll`、`assemblies.full.blob`、
`mods/*.dll`），但**没有**装机、**没有**构建 APK——见 `docs/audit/phase0.5-report.md` §7。
Phase 1.1.4 的 E0 复跑与"停在哪一步"见 `docs/audit/phase1.1.4-report.md` §7 / §11。
