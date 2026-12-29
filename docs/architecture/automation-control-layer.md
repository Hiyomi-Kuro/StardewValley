# MuMu 自动化控制层（Host ↔ 游戏进程）

> **v3 更新注记（2026-12-26）**：本文保留 v2（Mod 2.0.0 / 协议 `mumu-automation/2`，主机原 23 项测试）的架构与验收历史。
> v3 在不改协议/动作集的前提下将 Mod 升至 **2.1.0**：`load_save` 在 `SaveGame.Load` 前清除已知 `TitleMenu`；
> 主机 `Tools/mumu_control.py` 新增 Tick 停滞/进程失联检测与显式 `restart_game()`，当前主机测试 **28/28**、Mod 合成 **165/165**。
> 真机 A/B 表明清理菜单并未根治 MuMu 上异步加载的间歇 Tick 停滞；当前主机 Agent/架构/限制以
> [`automation-agent-v3.md`](../architecture/automation-agent-v3.md) 与 [`automation-v3-report.md`](../audit/automation-v3-report.md) 为准。

- 状态：**实现完成并经主机测试 + MuMu VM0 真机运行验收（限实际执行路径；存档加载存在环境稳定性保留，见 §6）**
- 适用：Stardew Valley Android **1.6.15.0 / versionCode 239 / StardewValley 1.6.15.24354**
- 组件：
  - `Mod/MuMu.Automation`（普通 manifest mod，Loader + `Tick` 事件，版本 2.0.0）
  - `Tools/mumu_control.py`（主机 CLI / 可复用 Python API，协议 `mumu-automation/2`）
  - `Tools/tests/AutomationTests`（合成 StardewValley 类型 + 真实 mod 的 164 项主机测试）
  - `Tools/tests/AutomationContractTests`（加载真实 1.6.15.24354 `StardewValley.dll` 元数据的 131 项反射契约测试）
  - `Tools/tests/test_mumu_control.py`（fake-adb 的 23 项协议/CLI 测试）

## 1. 架构：为什么是 Mod + 文件 IPC

现有工程已在 `MainActivity.OnCreatePartTwo` 注入 `ModFramework.Bootstrap`，Loader 从
`/sdcard/Android/data/com.chucklefish.stardewvalley/files/Mods` 加载 manifest mod，并提供
`IModContext.Events.OnTick`（框架 API 1.1.0）。自动化控制层复用这条已验证的链路：

1. **状态读取**：在游戏循环线程的 `Tick` 回调里，通过 `GameBinding`（精确名称/签名反射，首次绑定后缓存）
   读取真实 `Game1` 静态成员、`Farmer`、`Inventory`、`GameLocation`、`LocationWeather`、`Farm`、
   `FarmAnimal`、`Building`、`NPC`、`Quest`、`Event`、`DialogueBox`、`Crop`、`HoeDirt`、`Tree` 等对象。
   不读取截图、OCR、存档正文、玩家名或存档路径。
2. **高层动作**：在同一线程调用真实游戏 API 或写入真实公开字段/属性：
   - `Game1.pressActionButton(default,default,default)` 推进对话；`GameLocation.answerDialogue(Response)` + `DialogueBox.tryOutro()` 选择选项
   - `Game1.tryToCheckAt(Vector2,Farmer)` 交互/拾取；`NPC.checkAction(Farmer,GameLocation)` 对话
   - `Tool.DoFunction(location, pixelX, pixelY, 1, farmer)` 使用 Hoe/Pickaxe/Axe/WateringCan
   - `Utility.tryToPlaceItem` 种植；`HoeDirt.performUseAction(Vector2)` 收获
   - `Farmer.eatObject` + 调用方扣减堆叠 + 等 `isEating=false` 完成进食
   - `new PathFindController(...)` 赋给 `Character.controller`，由 `Farmer.Update` 真实驱动寻路行走
   - `Game1.warpFarmer`、`Game1.exitActiveMenu`/`DialogueBox.closeDialogue`、`SaveGame.Load`、`Game1.ExitToTitle`
3. **IPC**：mod 在自身包目录 `ipc/` 维护 `command.json`（宿主写）、`result.json`/`state.json`/`capabilities.json`
   （mod 写）、`executed-ids.txt`（mod 内部 id 环）。宿主只用 adb `exec-out cat` 读取、`shell cat > tmp && mv`
   原子写入、`shell am start -W -n ...` 启动 Activity；没有新端口、没有触摸/坐标/OCR、没有新增 APK 注入点。
4. **不修改公共框架**：`Contracts.cs`/`Events.cs`/`EventDispatcher.cs`/`Loader.cs`/`ModInjector` 未改；
   运行时只通过 `IModContext.Events.OnTick` 接入。所有游戏对象访问都发生在 `OnTick` 回调线程。

## 2. 协议 v2（`mumu-automation/2`）

- 命令：`{"schema":2,"protocol":"mumu-automation/2","session":"<sessionId>","id":"<唯一id>","action":"...","args":{...}}`
  - `schema` 接受 1 或 2；`id` 1..128 字符 `[A-Za-z0-9._:-]`；`action` 1..64 字符；`args` 必须为对象（≤32 KiB，深度 ≤8，重复键拒绝）。
  - `session` 可省略（兼容手工/旧客户端）；仓库宿主每次从最新 `state.json` 取 `sessionId` 填入。session 不匹配 →
    不执行、不写 id 环，直接返回 `STALE_SESSION`。这防止崩溃/强停后残留的 `command.json` 在新进程启动时被误执行。
- 结果：`schema:2, protocol, id, action, ok, code, message, data, duplicate, startedTick, tick, completedAt, state`
  （`state` 是完成时的新快照，避免 host 立刻读 `state.json` 读到上一拍节流快照）。
- 错误码：`OK, DUPLICATE_IGNORED, DUPLICATE_CONFLICT, STALE_SESSION, BAD_REQUEST, BAD_ARGUMENT, UNKNOWN_ACTION,
  PRECONDITION_FAILED, UNSUPPORTED, GAME_NOT_READY, BRIDGE_INCOMPLETE, ACTION_FAILED, ACTION_TIMEOUT, NOT_FOUND,
  NO_PATH, LIMIT_EXCEEDED, PERSIST_FAILED`。
- **幂等环**：最多 64 个最近开始执行的 id（`executed-ids.txt`，原子替换）。新 id 在任何副作用**之前**先持久化；
  持久化失败则不执行并返回 `PERSIST_FAILED`。重复 id 命中 16 条内存结果缓存且 action 相同 → 重发原结果；action 不同 →
  `DUPLICATE_CONFLICT`；更老 → `DUPLICATE_IGNORED`（`duplicate=true, executed=false`）。`lastResultId/lastResultAction`
  与当前命令文件一致时轮询直接跳过，不重复写盘、不涨 `duplicateCommands`。
- **原子写**：`*.tmp` + `File.Move(tmp, final, overwrite:true)`；写临时文件/替换失败计数 `writeErrors` 且结果保留在内存重试（不重放动作）。
- 调度：每 4 Tick 读一次 `command.json`，每 15 Tick 写 `state.json`；结果/响应即时写。
- **能力表与扩展**：`ActionDescriptor` 列表生成 `capabilities.json` 和 `state.capabilities`；每个动作声明允许参数键，
  未知键在执行前拒绝；UNSUPPORTED 动作同样注册并带原因。新动作只需注册 descriptor + handler（见 Mod README）。
- 未提供任意代码执行/通用反射调用/文件接口；仅固定动作与 typed args。

## 3. 状态快照与能力

`schema:2` 状态含：`snapshotVersion, sessionId, tick, updatedAt`；健康计数
`commandErrors,tickFaults,writeErrors,duplicateCommands,lastError,lastCommandId`；`missing/featureMissing`；
`game`（模式/加载/暂停/事件/菜单/对话/minigame/loader）；`world`（地点/室内外/日期/季节/时钟/天气/农场摘要/地图尺寸）；
`player`（位置/瓦片/朝向/金钱/生命/体力/技能/状态/当前栏位与物品/完整背包/装备）；`characters`（当前地点 NPC/怪物 + 友谊）；
`quests`；`event`；`activeMenuDetail`（含 DialogueBox 问题与 responses）。

按需只读动作：`get_locations`、`get_npcs(location?,includeMonsters?)`、`get_farm`（建筑 + 所有地点动物去重）、
`get_tile(x,y)`、`get_objects(x?,y?,radius?,limit?,terrain?)`、`get_state`、`get_capabilities`。

真实 1.6.15.24354 程序集契约（`AutomationContractTests`）验证了所有 `GameBinding` 字段（类型/成员/签名）+ 所有
`ReadMember` 动态成员名 + `Pairs` 属性（`Objects`/`terrainFeatures`/`animals`/`friendshipData`）+ 地图 Layer 尺寸属性。
本次 131/131 PASS；`state.json` 在设备上 `missing=[] featureMissing=[]`。

## 4. 动作层与安全边界

- 同步动作：时间/金钱/体力（回读校验）、warp、菜单关闭、背包选格/交换、对话回答/推进、交互、NPC 对话、工具使用、种植、收获、读接口。
- 异步动作（`AdvanceOperation`）：
  - `walk_to`：PathFindController；到达/中断/超时结果带真实 `tileX,tileY,ticks,pathLength`。
  - `consume`：`eatObject` 后若 `isEating`，立刻按游戏调用方规则减 1 并等动画结束，回报前后 stack/health/stamina；超时回报 `ACTION_TIMEOUT` 且数据标明已消耗。
- UNSUPPORTED（9 项）：`fish, attack, sleep, new_game, save_game, craft, shop, place_object, equip_item`（原因见 capabilities）。
- 约束：只接受枚举动作；参数做范围/安全名校验（`touch`/路径分隔/`..`/控制字符拒绝）；`load_save` 只接收存档文件夹名，
  不读取存档内容；不修改 `Saves` 下已有文件。

## 5. 主机端

`Tools/mumu_control.py` 提供 `MuMuControl`：`read_state, read_capabilities, read_result, ping, action,
wait_result, wait_for_state, launch_game, load_save`；CLI 子命令 `state, capabilities, ping, launch, load-save, action`。
默认超时：`ping/get_capabilities/get_state 5s, walk_to 30s, consume 15s, load_save 90s, 其它 10s`（可 `--timeout` 覆盖）。
`ControlTimeout.command_id` 用于同 id 安全重试。

**`load_save` 经验证的真实流程**（见 §6）：直接 `SaveGame.Load` 是异步的，且完成后 `TitleMenu` 仍是
`activeClickableMenu`。宿主 `load_save` 帮助函数：
1. 等 `mode=0 + activeMenu=TitleMenu + loaderPresent=false + tick 在同一 session 持续增长`，并再等 `settle_ticks`（默认 300）；
2. 发送 `load_save`；对 `STALE_SESSION` 或瞬时 `PRECONDITION_FAILED(loaderPresent=true)` 重试最多 3 次；
3. 等真实 `mode=3, hasLoadedGame=true, locationPresent=true, player.present=true`；
4. 若 `activeMenu` 仍以 `TitleMenu` 结尾，调用一次 `close_menu` 并等菜单离开标题；返回 `{ok,stage,title,load,dismiss,state}`。

## 6. 验证与真实设备结果

### 6.1 本机（全部真实执行）

| 检查 | 结果 |
| --- | --- |
| `dotnet build Mod/MuMu.Automation -c Release -p:AndroidRefsDir=<65 refs>` | **PASS，0 warning / 0 error**；DLL 126,976 B / SHA-256 `ef6a5aa1…f1032a` |
| `Tools/tests/AutomationTests`（合成 StardewValley + 真实 mod IPC 状态机） | **164/164 PASS** |
| `Tools/tests/AutomationContractTests`（真实 `StardewValley.dll` 元数据反射契约） | **131/131 PASS** |
| `Tools/tests/test_mumu_control.py`（fake adb 协议/CLI/帮助函数） | **23/23 PASS** |
| `Tools/tests/test_ci_offline.py` / `privacy-scan.py` | 13/13 PASS / RESULT: OK |

### 6.2 MuMu 真机（VM index 0 / V2309A / Android 12 / x86_64 Houdini / adb 127.0.0.1:16384）

授权：用户明确选择“授权部署并实测（保留 C + MuMu.Automation 便于复测）”。执行前备份 `Mods` 7 文件、`Saves` 4 文件到
`.tmp/automation-v2-evidence/mumu/pre/` 并记录 SHA-256；旧 `Mods` 在设备上改名保留为 `Mods.pre-automation-20261226`；
Saves 中保留原专用测试存档 `B3Farm_457885503`，并新增一份同内容专用副本 `AutoTestFarm_20261226`（4 文件哈希与原存档一致）。

- 安装：`app-modded-debug.apk`（C：Loader+events，无诊断钩子）SHA-256 `5e93c165…` signer `858ef62d…`；`adb install -r` 成功，
  设备 base.apk SHA-256 与 C 一致；**未卸载、未 `pm clear`**；安装后 Saves hashes 与备份一致。
- 部署：Runtime 130560 B `ac1800a3…` + MuMu.Automation 126976 B `ef6a5aa1…` + manifest `88f01114…`；设备 `sha256sum` 与主机一致。
  Loader 报告：`mods-initialized=1`、`assembly-load=MuMu.Automation snapshot=sha256:ef6a5aa1…`、`events=ready`。
- 连接/状态：`launch` 后 ~4–10s 读到实时 `state.json`（schema2，sessionId，tick 增长）；`bound=true,coreReady=true,missing=[],featureMissing=[]`；
  `ping` 返回 `pong=true`；`capabilities` 29 supported / 9 unsupported。`get_locations` 87 项、`get_farm` 4 建筑、`get_npcs(Town)` 4 NPC。
- 真实动作与状态变化（证据详见 `.tmp/automation-v2-evidence/mumu/acceptance-part{1,2,3,4}-*.json` 与 `5x/6x-*.json`）：
  - `close_menu` 清掉直接加载后残留的 `TitleMenu`（`changed=true, method=Game1.exitActiveMenu`），世界进入可操作 `mode=3, activeMenu=null`。
  - `select_slot`：槽 1 Hoe / 槽 2 WateringCan 生效（后续 `state.player.activeItem` 显示对应工具；首次刚加载返回的 `data.item` 可能为 null 是游戏 `_itemStowed` 延迟清除，紧邻 state 已正确）。
  - `pause_time`: `isTimePaused=true`，1.2s 后 clock 不变；`resume_time`: false；`set_time 1200` 回读 `clock=12:00`、`previous=630`；`set_time 700` 回读 `previous=1200, now=700`。
  - `add_money +123`（`--command-id mumu-idem-add-1`）money 500→623；同 id 同 action 重放返回原结果，money 保持 623；`-123` 回 500。
  - `swap_slots(0,4)` 的 `result.state` 显示槽 0 `(W)47`、槽 4 `(T)Axe`；再反向交换恢复。
  - `warp`（FarmHouse→Farm）：state location FarmHouse→Farm、tile (70,20)。
  - `get_tile` 邻居显示 passable/object/terrainFeature；`use_tool` Hoe 于 (70,21)：`stamina 270→268`，随后 `get_tile` 出现 `terrainFeature.kind=HoeDirt, watered=false, state=0`。
  - `use_tool` WateringCan 同格：`waterLeft 40→39`、`stamina 268→266`，`get_tile` 该格 `watered=true,state=1`；背包水壶 `waterLeft=39`。
  - `walk_to` 从 (70,20)→(71,20)：`arrived=true,pathLength=2,ticks=8`，inline state 与后续 state 到 (71,20)。
  - `interact` 对相邻空土返回 `handled=false`；在玩家所站 Twig 格调用返回 `handled=true`，背包从 5 件工具变为 6 项，新增 `(O)388 Wood ×1`，`get_objects(radius=1)` 中 Twig 消失（仅余 (70,19) Stone）。
  - `talk`：warp 到 Town (65,64) 邻接 Alex(64,64)，`talk npc=Alex` 返回 handled=true、activeMenu=DialogueBox、dialogueUp=true；`close_menu` 调 `DialogueBox.closeDialogue` 后 menu=null、dialogueUp=false；最后 warp 回 Farm (71,20)。
  - 终态：`Farm (71,20)`，mode playing，menu null，money 500，stamina 264，inventory 6 项；`commandErrors=tickFaults=writeErrors=duplicateCommands=0, lastError=""`；tick 15495→15570 持续增长；Saves 内 `B3Farm_457885503` 与 `AutoTestFarm_20261226` 各 4 文件 SHA-256 与测试前备份逐字节一致（未发生存档写入）。

### 6.3 真实设备上暴露的问题与保留

1. **`load_save` 后 TitleMenu 残留**：直接 `SaveGame.Load` 完成后 `activeClickableMenu` 仍为 `TitleMenu`；实测 `close_menu`
   (`Game1.exitActiveMenu`) 可安全清除。宿主帮助函数自动完成。
2. **MuMu 上 `SaveGame.Load` 反复出现加载停滞**：2026-12-26 01:07–01:43 的多次尝试中，直接/同步/异步 `load_save` 均曾出现
   `mode=6 loading` 后 Tick 停住（最后 state 不再更新；`debuggerd -b` 显示 Mono 线程在 futex 等待；进程仍 topResumed、屏幕 Awake、
   磁盘/权限正常；VM 重启、换新存档副本、换回 01:00 首次成功加载的旧 DLL 均仍复现；PIDs/state 快照保留在 `.tmp/automation-v2-evidence/mumu/`）。
   01:42 一次新的启动中（等标题到 tick≈1200 后再发 `load_save`）加载成功并完成全部上述验收；无法从现有证据证明触发条件，
   因此将此列为**环境级稳定性保留**：`load_save` 不等于 100% 可靠，若 `ControlTimeout` 或 Tick 停止应重启游戏进程并重试/换用专用测试存档；
   不在有价值的存档上依赖它。此现象与诊断钩子无关（C 包无诊断钩子；同一行为在旧成功 DLL 上也复现）。
3. **真实设备未测到的动作**：`plant`/`harvest`/`consume`（存档无种子/食物/作物）、`answer_dialogue`/`advance_dialogue`
   （首句无选项）、`load_save` 跨重启防重放、`get_farm` 动物列表（存档 0 动物）。这些由合成主机测试覆盖，文档与 capabilities 不宣称真机 PASS。
4. 测试存档 `B3Farm_457885503` 保持原字节未改写；新增的 `AutoTestFarm_20261226` 为等哈希副本（专用测试副本），也未被写回；
   所有真实动作只影响游戏内存态（未执行 `save_game`/`sleep`/`exit_to_title` 写盘）。

## 7. 性能边界

未改用 TCP/Socket（未验证 MonoVM 裁剪后 System.Net.Sockets 可用性，adb forward/端口也会增加宿主侧配置面）。
文件 IPC 在真实设备上单条命令往返 **0.27–0.59s**（含 adb `exec-out cat` 轮询 0.2s 间隔），`walk_to` 2 格 8 Tick 完成，
`load_save` 成功那次约 10s 量级加载（另加标题等待）；未观察到命令处理引入的明显卡顿（Tick 持续增长、健康计数全 0）。
`get_objects`/`get_farm` 等大集合查询为按需动作，不进入每 15 Tick 的周期快照，避免大农场卡顿。
