# Phase 2.2-B 设备验收运行手册（未执行）

| 项 | 值 |
| --- | --- |
| 状态 | **NOT_RUN / 等待逐项授权** |
| 目标设备 | V1963A / Android 10 / API 29（经核对后的第一台设备） |
| 候选 | `D = app-diagnostic-debug.apk`，SHA-256 `76F6AD87AAC8F89B1871E46CC2D412E09FB71FD2CAFCBA3CE0C6A08B478CB0D6` |
| 读取器 | `Phase22.Diagnostics` + `ModFramework.Runtime.dll`，见 `.tmp/phase2.2-a/diagnostic-mods/` |
| 校验器 | `Tools/check_phase22_trace.py` |
| 前置 | 设备授权、项目外 Saves/Mods 备份、installed APK 签名准入、回退路径已证明 |

> 本文件只描述操作，**没有执行**。设备连接/读取、停止进程、备份、安装/部署、进入/创建存档是不同授权；
> 任一步没有明确授权或证据不成立，就停在该步，不进入下一步。

---

## 0. 操作顺序

```text
A 只读预检
  -> B 停止进程 + 项目外备份 + 逐文件哈希
  -> C 安装 D + 部署读取器 + 证明设备字节
  -> D 启动、S1…S7 每个场景一次进程/一次 trace
  -> E 停止、校验 trace、按需回退
```

**不要**把 A/B/C/D 合并成一次“脚本全跑”。每一步都要留下独立证据；C 之后如果候选身份、备份或轨迹不符，
停止后续写入。

---

## 1. A：只读预检（不改变设备）

```powershell
$adb = "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe"
& $adb devices -l
& $adb -s <serial> shell getprop ro.product.model
& $adb -s <serial> shell getprop ro.build.version.sdk
& $adb -s <serial> shell pm path com.chucklefish.stardewvalley
& $adb -s <serial> shell sha256sum <base.apk>
& $adb -s <serial> shell dumpsys package com.chucklefish.stardewvalley | Select-String versionCode
```

证据：

- `serial`、model、SDK、package、versionCode、installed base.apk 的**完整 64-hex** SHA-256；
- 如果 `pm path` 返回多条（split）→ 按现有门禁 **拒绝**，不安装；
- 把 installed base.apk 拉到 `.tmp/phase2.2-b/installed-before.apk`，用 `apksigner verify --print-certs`
  记录 signer；候选 signer 必须与 installed 一致才可原位升级；
- 记录当前进程：`adb shell pidof com.chucklefish.stardewvalley`（可为空）；
- 记录 Saves/Mods 文件集与目录 mtime（只读）。

**A 的退出条件**：设备型号/SDK 与预期一致；installed 签名可读；候选签名与 installed 一致；
split 不存在。任一不成立 → 停，不执行 B。

---

## 2. B：停止进程 + 项目外备份

> 需要单独授权“停止进程/写备份”。备份目录必须在项目外，建议
> `%USERPROFILE%\Documents\StardewValley-TestBackups\V1963A\<timestamp>\`。

```powershell
& $adb -s <serial> shell am force-stop com.chucklefish.stardewvalley
& $adb -s <serial> shell pidof com.chucklefish.stardewvalley   # 期望空
```

备份对象：

```text
/sdcard/Android/data/com.chucklefish.stardewvalley/files/Saves
/sdcard/Android/data/com.chucklefish.stardewvalley/files/Mods
/sdcard/Android/data/com.chucklefish.stardewvalley/files/.mods-deploy   # 若存在
```

```powershell
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backup = "$env:USERPROFILE\Documents\StardewValley-TestBackups\V1963A\$stamp"
New-Item -ItemType Directory -Force $backup | Out-Null
& $adb -s <serial> pull /sdcard/Android/data/com.chucklefish.stardewvalley/files/Saves "$backup\Saves"
& $adb -s <serial> pull /sdcard/Android/data/com.chucklefish.stardewvalley/files/Mods "$backup\Mods"
# .mods-deploy 存在时同样 pull
```

逐文件核对：

- 设备侧与主机侧的文件数、每文件 SHA-256 必须一致；
- 目录 mtime 记录前后值；
- 备份清单写 `MANIFEST.json`（相对路径 + bytes + sha256），用 `Tools/validate-test-backup.py --root <backup>`
  复核；
- **不能证明备份一致 → 停**，不得安装/部署/进入存档。

同时保存回退 APK：

```powershell
Copy-Item .tmp\phase2.2-b\installed-before.apk "$backup\installed-before.apk"
```

---

## 3. C：安装 D + 部署读取器

> 需要单独授权“安装/部署”。不要卸载、不要 `pm clear`、不要扩大 Android 11+ apply。

### 3.1 安装

```powershell
pwsh -NoProfile -File Tools/deploy-apk-safe.ps1 `
    -Serial <serial> `
    -ApkPath .tmp\phase2.2-a\outputs\app-diagnostic-debug.apk `
    -InstallApproved
```

安装后必须用**普通 shell**（不是 `su`）证明：

```powershell
& $adb -s <serial> shell pm path com.chucklefish.stardewvalley
& $adb -s <serial> shell sha256sum <base.apk>
```

设备 SHA-256 必须等于 D 的 `76F6AD87…CB0D6`。`pm path` 多条 → 拒绝，按回退路径处理。

### 3.2 部署读取器

部署集：

```text
.tmp/phase2.2-a/diagnostic-mods/
  ModFramework.Runtime.dll
  Phase22.Diagnostics/Phase22.Diagnostics.dll
  Phase22.Diagnostics/manifest.json
```

```powershell
pwsh -NoProfile -File Tools/deploy-mods-safe.ps1 -Action inspect -Serial <serial>
pwsh -NoProfile -File Tools/deploy-mods-safe.ps1 -Action plan -Serial <serial> `
    -Source .tmp\phase2.2-a\diagnostic-mods
pwsh -NoProfile -File Tools/deploy-mods-safe.ps1 -Action deploy -Serial <serial> `
    -Source .tmp\phase2.2-a\diagnostic-mods -Apply `
    -JsonOut .tmp\phase2.2-b\mods-deploy.json
```

记录 txid、ADD/REPLACE/SKIP、部署前后每个文件的 SHA-256；设备 journal 才是权威状态。

### 3.3 启动

```powershell
& $adb -s <serial> shell monkey -p com.chucklefish.stardewvalley 1
```

启动后先确认标题界面，再检查读取器自己的 trace 是否出现 header（首个 Tick 就会写）：

```powershell
& $adb -s <serial> shell ls -l /sdcard/Android/data/com.chucklefish.stardewvalley/files/Mods/Phase22.Diagnostics/
```

没有 trace / 没有 `mainTid` → 证据不足，停止。

---

## 4. D：S1–S7 场景

每个场景 = **一次 app 运行** = 一次独立 trace。场景之间先 `am force-stop`，再启动；不要在同一进程里
把 S2/S3/S4/S5 混成一个文件。

| # | 操作 | 预期 | 校验命令 |
| --- | --- | --- | --- |
| S1 | 标题停留 ≥30 s，不读档 | 无装载/重置活动；`mainTid` 已设定 | `--scenario S1` |
| S2 | 只打开**新建的隔离档**（不碰既有档） | attempt/entry/completion 各 1，无 foreign/duplicate | `--scenario S2` |
| S3 | S2 后睡一觉跨日 | completion 仍 1；至少 1 个 day edge | `--scenario S3` |
| S4 | 回标题 | reset 入口/出口；reset 后无 completion | `--scenario S4` |
| S5 | 同档重载 | 2 个 attempt、2 个 completion，无 foreign | `--scenario S5` |
| S6 | 仅在能安全重复触发取消时 | 取消/重置，0 completion | `--scenario S6` |
| S7 | 诊断性观察 mode 7 | 无 Advance 只能标 INCONCLUSIVE，不得声称成功 | `--scenario S7` |

采集：

```powershell
$traceDir = .tmp\phase2.2-b\S2
New-Item -ItemType Directory -Force $traceDir | Out-Null
& $adb -s <serial> pull `
  /sdcard/Android/data/com.chucklefish.stardewvalley/files/Mods/Phase22.Diagnostics/phase22-trace.txt `
  "$traceDir\phase22-trace.txt"
python Tools/check_phase22_trace.py --trace "$traceDir\phase22-trace.txt" --scenario S2 `
  --json-out "$traceDir\S2.json"
```

同时保存：截图（标题/读档后）、`logcat -d` 中 Loader/trace 相关行、进程 pid、Saves 前后文件集与哈希。
不要把存档名、角色名、路径或存档内容写进报告。

---

## 5. 停止条件

出现任一条件，立即停止后续写入：

- installed/候选签名不一致，或安装后设备 SHA-256 ≠ D；
- 备份文件集/哈希不一致，或回退 APK 不可用；
- 非测试数据变化（Saves 集合/mtime 变化但不在预期场景内）；
- 崩溃、ANR、错线程、归属不明（Foreign/NoPending/UnknownIdentity）；
- 预期 1 次 completion 却出现 0/2 次；
- trace 序列缺口、`dropped>0`、`identityExhausted>0`、`readErrors>0`、`writeErrors>0`；
- 读取器未产生 header 或 `mainTid=0`。

停止后：

1. `am force-stop`；
2. 保留现场（trace、logcat、截图、Saves 清单）；
3. 按已授权回退路径：`deploy-mods-safe.ps1 rollback -TxId <txid> -Apply`；必要时安装
   `installed-before.apk`（同签名原位覆盖）；只有明确授权才恢复 Saves；
4. 报告回退前后 APK/Mods/Saves 哈希与实际结果；无法回退时保留现场并写阻塞原因。

---

## 6. 证据命名

```text
.tmp/phase2.2-b/
  00-precheck/            devices, pm-path, sha256, signer, package
  01-backup/              manifest, both-side hashes, backup root path
  02-install/             before/after hash, signer, pm path, deploy txid
  03-S1/ … 03-S7/         phase22-trace.txt, validator JSON, screenshots, logcat
  04-rollback/            before/after hashes, journal, result
```

`phase2.2-b` 目录在 `.tmp/` 下（gitignore）。只有脱敏后的阶段报告进入 `docs/audit/`。
