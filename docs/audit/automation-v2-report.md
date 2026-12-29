# MuMu 自动化控制层 v2 审计与真机验收报告（2026-12-26）

## 1. 范围与结论

- 目标：Stardew Valley Android 1.6.15.0 / versionCode 239 / `StardewValley` 1.6.15.24354，
  Android MonoVM（MuMu VM index 0：V2309A / Android 12 / x86_64 Houdini）。
- 现有 `Mod/MuMu.Automation`（v1.0.0，状态/8 个动作）与 `Tools/mumu_control.py` 被审计、扩展并重构为 **v2.0.0 / protocol
  `mumu-automation/2`**；不再重复实现已有功能，不修改 `ModFramework.Runtime` 的公共 API/Loader/事件调度器，不新增 APK 注入点。
- 结论：
  - 主机：AndroidRefsDir 构建 0 warning / 0 error；合成主机测试 **164/164**；真实 1.6.15.24354 程序集反射契约 **131/131**；
    fake-adb 协议/CLI 测试 **23/23**；CI 离线 13/13；隐私扫描 OK。全部真实执行。
  - MuMu 真机（已获用户明确授权部署与实测）：C 普通事件版 APK 原位覆盖诊断版 D 成功；Saves/Mods 先备份；`MuMu.Automation`
    2.0.0 经真实 Loader 初始化并由宿主通过 adb 文件 IPC 驱动；真实完成状态读取、空间/时间/资产/背包操作、Hoe 耕地、WateringCan
    浇水、`walk_to`、`interact` 拾取 Twig→Wood、Town 对 Alex 对话并关闭；消息往返 0.27–0.59s，健康计数全 0，磁盘存档哈希全程未变。
  - **保留/限制**：MuMu 上直接 `SaveGame.Load` 多次出现加载停滞（mode=6 loading 后 Tick 停住，托管线程等 futex）；一次等待标题较久的
    新进程加载成功并完成全部验收。根因未定位，列为环境级稳定性保留；不能把 `load_save` 当 100% 可靠存档写入路径。
    `plant/harvest/consume/answer_dialogue/advance_dialogue` 等仅有主机合成验证，未真机验证（详见 §7）。

## 2. 现有项目审计结论

- `Mod/ModFramework.Runtime`：Loader 通过 manifest 发现/依赖/身份预检/快照后 `Assembly.LoadFrom`，提供 `IModContext`
  （`Log/Events/ModDirectory/ModVersion/GameVersion`）与 `IModEvents.OnTick/OnGameLaunched`；`EventDispatcher` 保证顺序、快照、
  异常隔离、非重入、会话提交/回滚。v2 自动化仅作为普通 mod 订阅 `OnTick`，在 `Initialize` 不访问游戏对象（只建目录/读 id 环/写能力表/订阅）。
- `Mod/MuMu.Automation` 既有 v1：`MiniJson`（无 System.Text.Json/LINQ）、`GameBridge`（反射读 Game1/Farmer/GameLocation + 8 个动作）、
  `AutomationEntry`（每 6 Tick 轮询命令、每 15 Tick 写状态、单 `last-command-id.txt`）。
- 既有宿主 `Tools/mumu_control.py`：adb `exec-out cat` 读、`shell cat > tmp && mv` 原子写；无截图/坐标/OCR。既有 39 项合成测试
  与 11 项 fake-adb 测试为基线。
- 审计发现并修复/扩展的点：
  1. 状态只覆盖基础字段，缺背包/装备/技能/天气/时间细节/NPC/任务/事件/菜单/农场/建筑/动物/地图/地块/对象读取。
  2. 单 `last-command-id.txt` 只能防“紧邻重复”，A→B→A 会重放 A；v2 改为 64 项持久化 id 环 + 16 条结果缓存 + 冲突检测。
  3. 结果没有协议版本、完成 Tick、能力表、快照版本；v2 补齐 `schema/protocol/duplicate/startedTick/capabilities/sessionId`。
  4. 写状态/结果是直接覆盖；v2 全部 `tmp + File.Move(..., overwrite:true)` 原子替换。
  5. 旧版 `state.json` 每 15 Tick 写而结果即时；宿主若立即读 state 会拿到上一拍。v2 在 `result.state` 内嵌完成时新快照。
  6. 旧 `load_save` 未在真机跑过；真机发现直接 `SaveGame.Load` 完成后 `TitleMenu` 仍是活跃菜单，需要 `close_menu` 清理；
     还发现旧进程残留 `command.json` 会被新进程当成新命令执行（尤其强停后）→ 增加 `session` 作用域与 `STALE_SESSION`。
  7. 旧 `GameLocation.Objects` 不能被当作 `KeyValuePair` 直接枚举（`OverlaidDictionary` 迭代的是层字典，真实键值流在 `Pairs`）；
     NetDictionary 系列同理。v2 `EnumeratePairs` 显式读取 `Pairs`，主机模型也照此建模。

## 3. 实现概览

### 3.1 新增/重写文件

| 文件 | 说明 |
| --- | --- |
| `Mod/MuMu.Automation/Protocol.cs` | 协议常量、错误码、`ActionOutcome`、`ActionDescriptor/ActionRegistration`、`PendingOperation`、`ArgReader` |
| `Mod/MuMu.Automation/GameBinding.cs` | 65 refs 兼容的反射绑定层：类型/字段/属性/方法/构造器精确签名解析；`ReadMember/Unwrap/EnumeratePairs/EnumerateObjects`；NetField 拆包；`FeatureMissing` 追踪 |
| `Mod/MuMu.Automation/GameBridge.cs` | 动作注册表、参数白名单、能力表 JSON、统一 `Execute`、核心前置校验 |
| `Mod/MuMu.Automation/GameBridge.State.cs` | schema 2 状态快照、物品/装备/角色/任务/事件/菜单详情、`get_*` 只读动作、对象/地块/农田序列化 |
| `Mod/MuMu.Automation/GameBridge.Actions.cs` | 时间/金钱/体力/背包/对话/NPC/工具/种植/收获/交互/寻路；异步 `walk_to`/`consume` |
| `Mod/MuMu.Automation/AutomationEntry.cs` | IPC 轮询、原子写、64 项 id 环、16 条结果缓存、session 校验、活动操作状态机、健康计数、`sessionId`/capabilities 写入 |
| `Tools/mumu_control.py` | 协议 v2 客户端：session 字段、能力读取、命令 id 重试、`wait_for_state`、`launch_game`、`load_save` 帮助函数、CLI `capabilities/launch/load-save` |
| `Mod/MuMu.Automation/manifest.json`、`MuMu.Automation.csproj` | 版本 2.0.0 |
| `Mod/MuMu.Automation/README.md`、`docs/architecture/automation-control-layer.md`、本报告 | 文档 |
| `Tools/tests/AutomationTests/*` | 合成 StardewValley 模型扩展（Inventory、Tool 子类、World/Quest/NPC/Dialogue/PathFind 等）与 164 项主机测试 |
| `Tools/tests/AutomationContractTests/*` | 新：加载真实 `StardewValley.dll` 元数据验证 131 项绑定/动态成员 |
| `Tools/tests/test_mumu_control.py` | 23 项 fake-adb 协议/CLI/能力/启动/超时/帮助函数测试 |
| `.github/workflows/ci.yml`、`Tools/tests/run-all.ps1` | 纳入 AutomationTests / AutomationContractTests（有 refs 时）/ mumu_control 测试 |

### 3.2 反射契约（先核对真实元数据）

`AutomationContractTests` 通过 `AssemblyLoadContext` 解析真实 65 个 Android 参考程序集，加载真实 `StardewValley.dll`
（`1.6.15.24354`，MVID `573bf1e5-3245-46d6-925a-1c3713afb677`），构造内部 `GameBridge` 并调用 `EnsureBound()`：
- `coreReady=true`、`missing=[]`、`featureMissing=[]`；
- 所有绑定的 `FieldInfo/PropertyInfo/MethodInfo/ConstructorInfo` 均声明于真实 `StardewValley`（或 `MonoGame.Framework`）程序集；
- 131 项包括：类型解析（Game1/Farmer/GameLocation/SaveGame/PathFindController/NPC/Farm/DialogueBox/Event/Crop/HoeDirt/
  LocationWeather/Utility/Response/Tool/Object/WateringCan）、核心/扩展成员精确签名、动态成员名（Farmer 状态/背包/装备/技能、
  Item/Tool/Object、Character/NPC/Friendship、Quest、Event、DialogueBox/Response、LocationWeather、GameLocation、
  Building/FarmAnimal、HoeDirt/Crop/Tree、PathFindController、WorldDate、Map Layer）、`Pairs` 属性、`tryOutro` 私有方法、
  capabilities JSON 可解析（supported=29，unsupported=9）。
- 关键签名核对结果示例：`Game1.pressActionButton(KeyboardState,MouseState,GamePadState)`、`Game1.tryToCheckAt(Vector2,Farmer)`、
  `Farmer.eatObject(Object,bool)`、`Farmer.GetToolLocation(bool)`、`Tool.DoFunction(GameLocation,int,int,int,Farmer)`、
  `Utility.tryToPlaceItem(GameLocation,Object,int,int)`、`HoeDirt.canPlantThisSeedHere(string,bool)`、`HoeDirt.performUseAction(Vector2)`、
  `PathFindController(Character,GameLocation,Point,int)`、`PathFindController.isPlayerPresent()`、`GameLocation.answerDialogue(Response)`、
  `DialogueBox.closeDialogue()`、`DialogueBox.tryOutro()`、`NPC.checkAction(Farmer,GameLocation)`、`SaveGame.Load(string,bool,bool)`、
  `Game1.warpFarmer(string,int,int,bool,bool)`、`Game1.ExitToTitle(Action)`、`Game1.exitActiveMenu()`、`Game1.getFarm()`。

## 4. 构建与主机测试结果（全部真实执行于本机）

| 项 | 命令 | 结果 |
| --- | --- | --- |
| Mod 构建（Android 裁剪程序集） | `dotnet build Mod/MuMu.Automation -c Release -p:AndroidRefsDir=<65 refs>` | **0 warning / 0 error**；DLL 126,976 B / SHA-256 `ef6a5aa17e2cad48cc3e05b2af9b103cba1fabd35c1d02df24688119aaf1032a` |
| 合成主机测试 | `dotnet build Tools/tests/AutomationTests ...; AutomationTests.exe` | **164/164 PASS** |
| 真实程序集反射契约 | `AutomationContractTests.exe <refs>` | **131/131 PASS** |
| fake-adb 宿主测试 | `python Tools/tests/test_mumu_control.py` | **23/23 PASS** |
| CI 离线/隐私 | `python Tools/tests/test_ci_offline.py` / `python Tools/privacy-scan.py` | **13/13 PASS** / **RESULT: OK** |

主机测试覆盖：状态全段/字段类型、版本与会话、能力表、所有只读动作、时间/金钱/体力回读、背包选格/交换/消耗（立即与延迟
`isEating` 异步两种路径）、工具、种植（成功/季节拒绝/非种子/无土/已占用/放置失败）、收获（成熟/未熟/无作物/拒绝）、交互拾取、
NPC 对话/选项/拒绝/关闭/推进、`walk_to`（成功异步、已到达、NO_PATH、LIMIT_EXCEEDED、ACTION_TIMEOUT、中断、菜单/控制器前置）、
`load_save` 异步接受→模拟加载完成→残留 TitleMenu 清理、`exit_to_title`、UNSUPPORTED、未知参数、坏 JSON/坏 schema/超大命令、
同 id 重放/冲突/空闲轮询、跨实例重启（持久化 id 环）、STALE_SESSION 不执行不入环、schema1 旧命令兼容。

## 5. MuMu 部署记录（用户授权：部署并实测，保留 C + MuMu.Automation 便于复测）

- 授权时间：2026-12-26（用户选择“授权部署并实测（推荐）”）。
- 设备：MuMu VM index 0，V2309A，Android 12，x86_64（Houdini 翻译），adb `127.0.0.1:16384`。
- 备份（主机，项目内 `.tmp/automation-v2-evidence/mumu/pre/`）：
  - Mods：7 文件（Runtime 130,560 B `ac1800a3…`；Phase22.Diagnostics manifest/dll/trace；loader report/log；.staging 内诊断 dll）——
    逐文件 SHA-256 见 `pre/MANIFEST.sha256`。
  - Saves：4 文件（B3Farm_457885503 3,403,491 B `4f5687d1…`、`_old`、SaveGameInfo 等），哈希见 `pre/MANIFEST.sha256`。
  - 旧 Mods 设备侧改名保留：`files/Mods.pre-automation-20261226`（未删除）。
- 安装：
  - 安装前设备 base.apk SHA-256 `9103a0f141c41c15c1855642ba03d6383d89d1bfc053c094ac2eb02203574ad5` = 本地 D 诊断版
    `app/build/outputs/apk/diagnostic/app-diagnostic-debug.apk`（不符合正常运行时基础，替换）。
  - 目标 C：`app/build/outputs/apk/modded/app-modded-debug.apk`，SHA-256 `5e93c165e75d0404d293f506965dbf56ca4c4544be0f70d45913712e0c560d89`，
    signer `858ef62d7bb63bfea0cf2868e3548ce92d72669b43728330e34ba6afecfae5ff`（与设备已装 D 相同）。
  - `adb -s 127.0.0.1:16384 install -r app-modded-debug.apk` → exit 0 / Success；安装后设备 base.apk SHA-256 = C 哈希；
    未卸载、未 `pm clear`；Saves 4 文件哈希与备份完全一致。
- 部署（测试 Mods 集）：`ModFramework.Runtime.dll`（来自设备备份，`ac1800a3…`）+ `MuMu.Automation/manifest.json`（`88f01114…`）
  + `MuMu.Automation/MuMu.Automation.dll`（`ef6a5aa1…`，最终 AndroidRefsDir 构建）。设备 `sha256sum` 三者一致。
- Loader（C 无诊断钩子，最终一次启动 `device-loader-report.txt`）：`mods-discovered=1, mods-initialized=1, mods-failed=0,
  framework-version=1.1.0, events=ready, event-session=1, event-subscriptions=1, event-mods=1,
  assembly-load=MuMu.Automation snapshot=sha256:ef6a5aa1…`。
- 新增专用测试副本：`files/Saves/AutoTestFarm_20261226/` 由宿主机从备份的 B3Farm 存档复制（主数据/old/SaveGameInfo/old
  命名同步为 AutoTestFarm_20261226），4 文件哈希与原存档相同；原 `B3Farm_457885503` 保持原样。

## 6. 真机验收实际结果

命令通过 `Tools/mumu_control.py`（session 作用域协议）经 adb 文件 IPC 发送，mod 在 `OnTick` 中执行；状态来自真实
`state.json`/`result.state`。原始 JSON/日志保留在 `.tmp/automation-v2-evidence/mumu/`（`device-*`, `acceptance-part*-log/results.json`,
`60-final-state.json`, `61-final-save-hashes.txt` 等）。

| 验证项 | 实测结果 |
| --- | --- |
| Agent 连接游戏进程 | `launch` → `state.json` schema2 `sessionId=20261225T174229472Z`，`bound=true,coreReady=true,missing=[],featureMissing=[]`；`ping` `pong=true`，`capabilities` 29/9 |
| 持续读取真实状态 | tick 15495→15570（1.2s），snapshotVersion 每次 state 写 +1；`get_locations`=87、`get_npcs(Town)`=4（Alex/Penny/Vincent/Jas 及坐标/生日）、`get_farm`=4 建筑、`get_tile`/`get_objects` 真实地块与 27 个对象 |
| 时间控制 | `pause_time` → `isTimePaused=true`，1.2s 后 clock 不变；`resume_time` → false；`set_time 1200` → 回读 `clock=12:00`；`set_time 700` → `previous=1200, now=700` |
| 金钱/幂等 | `add_money +123`（id `mumu-idem-add-1`）500→623；同 id 重放返回原结果、money 仍 623；`add_money -123` → 500 |
| 背包 | `select_slot(2)` 后 activeItem WateringCan/activeSlot2；`swap_slots(0,4)` 的 `result.state` 槽0 `(W)47`、槽4 `(T)Axe`，再换恢复；最后 `select_slot(1)` Hoe（首次 load 后第一次 select 的 `data.item` 为 null 是游戏 `_itemStowed` 延迟，后续 state 正确） |
| 场景切换 | `warp(Town 64,64 邻接 Alex)` 成功；`warp(Farm 70,20)` state `location=Farm, tile=(70,20), activeMenu=null`；最后 warp 回 Farm (71,20) |
| 移动（路径） | `walk_to (70,20)→(71,20)` 结果 `arrived=true, from=(70,20), tile=(71,20), pathLength=2, ticks=8`，跨 Tick 完成；早期 v1 逻辑同机实测 2 格路径 `pathLength=3, ticks=21` |
| 工具（耕地/浇水） | Hoe 于 (70,21)：`stamina 270→268`，`get_tile` 出现 `HoeDirt(state=0,watered=false)`；WateringCan 同格：`waterLeft 40→39`, `stamina 268→266`，`get_tile` → `watered=true,state=1`，背包水壶 waterLeft=39 |
| 交互/物品拾取 | `interact` 相邻空地 `handled=false`；在玩家所站 Twig 格 `interact` → `handled=true`，库存由 5 工具变为 6 项，新增 `(O)388 Wood ×1`；`get_objects(radius=1)` 显示该 Twig 消失，余 (70,19) Stone |
| NPC 对话/菜单 | Town (65,64) 邻接 Alex(64,64)，`talk npc=Alex` → `handled=true, dialogueUp=true, activeMenu=StardewValley.Menus.DialogueBox`；`activeMenuDetail` 为 DialogueBox `isQuestion=false,responses=[]`；`close_menu` → `method=DialogueBox.closeDialogue, changed=true`，随后 `dialogueUp=false,activeMenu=null` |
| 连续命令/不重复 | 上述 60+ 条命令顺序执行全部成功；同 id add_money 重放不重复扣加；健康计数 `commandErrors=0,tickFaults=0,writeErrors=0,duplicateCommands=0,lastError=""`；最后 `ping` OK |
| 存档安全 | `B3Farm_457885503` 与 `AutoTestFarm_20261226` 各 4 文件 SHA-256 始终等于备份（`4f5687d1…`, `1ad4da41…`, `a6bd4428…`, `111353d3…`）；未执行 save/sleep/new_game；未卸载/清数据 |

### 6.1 真机发现的协议/行为细节

1. `SaveGame.Load` 完成后标题菜单残留（见 §7）。
2. `set_time`/金钱/交换后立即读 `state.json` 可能仍是上一拍（15 Tick 写一次）；验证必须用 `result.state` 或
   `wait_for_state(min_snapshot=...)`。实测 `set_time 700` 后直接 `read_state` 显示旧 12:00，而 `result.state` 已 07:00。
3. `get_tile.object` 用 `GameLocation.getObjectAt(x,y,false)`，对 Farm 上可通行的 Litter（Twig/Stone/Weeds）返回 null；
   `get_objects` 直接枚举 `Objects.Pairs` 能看到它们（实测 27 个对象）。需要排查 Litter 用 `get_objects`。
4. `Farmer.CurrentItem` 在刚加载/刚选栏位同一 Tick 可能因 `_itemStowed=true` 返回 null；后续 Tick 的 state 已正确。
5. `DialogueBox` 经 `NPC.checkAction` 打开时文本在 `characterDialogue`，`fullDialogue` 为 null、responses 为空；
   `talk` 的 `dialogueUp/activeMenu/handled` 仍正确。问题型对话（带 responses）尚未在真实设备出现。

## 7. 未实现、未真机验证与稳定性保留

- 明确 UNSUPPORTED（capabilities 注册）：`fish, attack, sleep, new_game, save_game, craft, shop, place_object, equip_item`。
- 实现但**真机未验证**（仅主机合成测试 164/164）：`plant`、`harvest`、`consume`、`answer_dialogue`、`advance_dialogue`、
  `load_save` 跨进程重启防重放、`get_farm` 动物列表（该存档 0 动物）、`get_npcs includeMonsters` 真 Monster。
- **MuMu 保存加载停滞（未解决根因）**：
  - 现象：`SaveGame.Load` 进入 mode=6 loading 后，多次在约 1–20s 内 Tick 停止（state 不再更新）；进程仍 alive/topResumed，
    屏幕 Awake，权限/磁盘正常；`debuggerd -b` 显示 Mono 线程停在 JIT 地址/futex 等待（无原生崩溃、logcat 无应用异常）。
  - 复现范围：B3Farm 与 AutoTestFarm 副本、B3Farm 原档、旧 DLL（01:00 首次加载成功的同一 DLL `59f7061c…`）与最终 DLL
    (`ef6a5aa1…`) 均出现；MuMu VM 重启后仍出现；把 `load_save` 改为异步/回退同步均出现；不是某个存档或某版代码独有。
  - 成功：01:01 首次与 01:42 一次（标题等到 tick≈1200 后发送）两次加载成功；01:42 这次用最终 DLL 完成 §6 全部验收。
  - 处置：宿主 `load_save` 帮助函数等待稳定标题、`STALE_SESSION`/瞬时 loader 重试、清残留 TitleMenu；遇到 `ControlTimeout`
    或 Tick 停滞建议 `am force-stop` 后重启游戏进程再试，勿在不可丢弃存档上使用。
  - 证据：`12-session2-title-state.json`、`21-load-save-helper.json`、`31.load-save-helper.json`、`40/50-*`、
    `32/33/40/52-after-load-state.json`、`backtrace-6430.txt`、`load-pid-logcat.txt`、`53-load-monitor-result.json`。
- 会话作用域（`STALE_SESSION`）与幂等环跨重启仅主机合成验证；真机验证了同进程同 id 重放不重复执行；未在真机做跨重启重放。
- 未改用 TCP/Socket：文件 IPC 实测往返 0.27–0.59s 足够；且未验证 MonoVM 裁剪 BCL 的 Socket API，避免引入新依赖。

## 8. 清理约定执行

- 开发期临时工具 `.tmp/apitool`、`.tmp/loadtest`、`.tmp/audit` 等及不需要的中间输出移至 `.tmp/clean/`（不直接删除）。
- 保留：源码、`Mod/MuMu.Automation` 构建产物 `.tmp/automation-v2-build/`、测试套件、`.tmp/automation-v2-evidence/mumu/` 真机证据、
  `.tmp/clean` 既有历史清理物。设备端：旧 Mods 备份 `Mods.pre-automation-20261226`、旧 IPC `.pre-*` 文件、Saves 原测试档与
  AutoTestFarm 副本均保留；不删除用户文件。
