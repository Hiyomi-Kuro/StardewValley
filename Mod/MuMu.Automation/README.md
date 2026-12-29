# MuMu.Automation 2.1.0

普通 manifest mod（`schemaVersion 1`，id `MuMu.Automation`，框架 API `>=1.1.0`），在
**游戏进程内**通过反射读取真实状态并执行高层动作。宿主只通过 adb 读写该 mod 自己包目录下的
`ipc/` 文件和启动 Activity；**不使用截图、OCR、坐标点击、模板匹配或触摸注入**。

- 目标版本固定：Stardew Valley Android **1.6.15.0**（StardewValley **1.6.15.24354**，versionCode 239）。
- 不修改 `ModFramework.Runtime` 公共 API / Loader / 事件调度器；只订阅既有 `IModEvents.OnTick`。
- 所有游戏对象访问和修改都发生在 `OnTick` 回调（游戏循环线程）里；`Initialize` 只建目录、读已执行 id 环、写能力表并订阅 Tick。
- 协议：`mumu-automation/2`，状态/结果 `schema: 2`（仍接受 schema 1 命令）。2.1.0 只修正 `load_save` 的标题菜单生命周期并提升版本号，动作数量/参数/协议不扩展。

## 构建

```powershell
$dotnet = 'D:\Download\DSH\tasks\20261106-p115-recursive-deploy-a1\work\dotnet\dotnet.exe'  # 或 Tools/find-dotnet.ps1
$refs = (Resolve-Path .tmp\phase2.2-b2\refs).Path                                           # 65 个 Android 游戏程序集
& $dotnet build Mod/MuMu.Automation -c Release "-p:AndroidRefsDir=$refs" -o .tmp\automation-v2-build
```

必须带 `-p:AndroidRefsDir=<65 refs>` 编译（`Mod/Directory.Build.props` 会让本工程只引用裁剪后的 Android 参考程序集，
从而在编译期验证 `File.Move(..., overwrite)` 等 BCL 成员确实存在）。编译结果应 0 warning / 0 error。
部署只需要：

- `manifest.json`
- `MuMu.Automation.dll`
- 根 Mods 目录已有的 `ModFramework.Runtime.dll`（1.1.0，130560 B）；**不要**把 Runtime 再放进 `MuMu.Automation/`。

真实 1.6.15.24354 程序集反射契约由 `Tools/tests/AutomationContractTests` 验证（加载真实 `StardewValley.dll`
元数据并调用本 mod 的 `GameBinding.EnsureBound()`，核对每个绑定的类型/成员/签名和动态成员名）。
最近一次结果：**131/131 PASS**；合成主机测试 **165/165 PASS**。

## 部署到 MuMu（测试 VM）

前提：已获授权的测试设备/VM；目标包为带 Loader + Tick 的普通事件版 **C**（`assembleModdedDebug`），
**不要**用诊断版 D 作为正常运行时基础（Phase 2.2-B3 已记录诊断兼容性 HOLD 与 Saving 卡住现象）。

1. 备份设备 `files/Mods` 与 `files/Saves` 并逐文件记录 SHA-256；不要 `pm clear`/卸载。
2. 把旧 `Mods` 改名保留（如 `Mods.pre-automation-20261226`），新建 `Mods/`：
   ```text
   Mods/ModFramework.Runtime.dll
   Mods/MuMu.Automation/manifest.json
   Mods/MuMu.Automation/MuMu.Automation.dll
   ```
3. 启动游戏（`am start -W -n com.chucklefish.stardewvalley/.MainActivity`，无任何 input 事件；`mumu_control.py launch`）。
4. 核对设备 `Mods/loader-report.txt`：`mods-initialized=1`、`assembly-load=MuMu.Automation`、`events=ready`、
   `snapshot=sha256:<dll 的 SHA-256>`；随后宿主读取 `state.json`：`bound=true, coreReady=true, missing=[], featureMissing=[]`。

## 主机控制

`Tools/mumu_control.py`（只使用 `adb devices`、`adb exec-out cat`、`adb shell "cat > tmp && mv"` 和 `adb shell am start`）：

```powershell
python Tools/mumu_control.py --serial 127.0.0.1:16384 state
python Tools/mumu_control.py --serial 127.0.0.1:16384 capabilities
python Tools/mumu_control.py --serial 127.0.0.1:16384 ping
python Tools/mumu_control.py --serial 127.0.0.1:16384 launch
python Tools/mumu_control.py --serial 127.0.0.1:16384 load-save AutoTestFarm_20261226
python Tools/mumu_control.py --serial 127.0.0.1:16384 action set_time --arg time=600
python Tools/mumu_control.py --serial 127.0.0.1:16384 action add_money --arg delta=100 --command-id my-id-1
```

作为 Python 模块：

```python
from Tools.mumu_control import MuMuControl, ControlTimeout
control = MuMuControl(serial="127.0.0.1:16384")
state = control.read_state()                  # 最近一次 state.json（注意写入节流，见下）
caps = control.read_capabilities()            # capabilities.json；protocol 必须匹配
control.launch_game()
control.load_save("AutoTestFarm_20261226")    # 等稳定标题 -> 2.1.0 load_save(先清 TitleMenu) -> 等真实世界（仍受 Tick 守卫保护）
res = control.action("walk_to", {"x": 70, "y": 20})   # 默认超时：walk_to 30s、consume 15s、load_save 90s、其它 10s
fresh = control.wait_for_state(lambda s: s["player"]["tileX"] == 70, min_snapshot=state["snapshotVersion"] + 1)
```

- **新鲜度**：`state.json` 每 15 个 Tick 写一次（结果里的 `state` 是完成时的新快照），所以紧跟在动作后的
  `read_state()` 可能是上一拍。验证使用 `result.state`（`res["state"]`）或 `wait_for_state(..., min_snapshot=...)`。
- **幂等命令 id**：每次 `action` 生成唯一 id；传输超时抛出的 `ControlTimeout.command_id` 可用于同 id 重试。
  重复 id 不会第二次执行（包括 `add_money` 这类非幂等动作）。
- **session 作用域**：宿主每次都从 `state.json` 取 `sessionId` 写进 `command.session`；mod 只执行 session 相同的命令。
  旧会话残留的 `command.json` 会收到 `STALE_SESSION`，不会在新进程中误执行。
- **load_save 是异步的**：`action("load_save", {"save": name})` 只返回请求已受理（`requested:true, async:true`）。
  必须等真实状态 `mode=3, hasLoadedGame=true, world.locationPresent=true, player.present=true`。直接 `SaveGame.Load`
  在 1.6.15.0 上完成后 `Game1.activeClickableMenu` 仍是 `TitleMenu`，还需调用一次 `close_menu` 清掉它。
   `load_save`/`load-save` 帮助函数已封装：等标题稳定（`loaderPresent=false`、`TitleMenu` 活跃、tick 在增长并保持
   300 tick）→ 发命令 → 等世界就绪。2.1.0 在 `SaveGame.Load` **之前**用 `Game1.exitActiveMenu` 清掉已知的
   `TitleMenu`（复刻正常 `LoadGameMenu.SaveFileSlot.Activate` 的生命周期）；若仍遇旧版 mod 残留标题菜单，
   宿主保留一次 `close_menu` 后向兼容。**注意：2.1.0 的清理没有消除 MuMu/Houdini 上异步加载的间歇 Tick 停滞，
   仍不能把 `load_save` 视作可靠存档加载；主机 `TickMonitor` 会在约8s内报 `TickStallError`。**
  它对 `STALE_SESSION` / 瞬时 `PRECONDITION_FAILED(loaderPresent=true)` 自动重试（最多 3 次）。
- `launch` 只执行 `adb shell am start -W -n <pkg>/<activity>`，不会 force-stop、卸载或输入触摸。

## IPC 协议（`ipc/`）

| 文件 | 方向 | 说明 |
| --- | --- | --- |
| `command.json` | 宿主 → mod | `{"schema":2,"protocol":"mumu-automation/2","session":"<sessionId>","id":"<唯一id>","action":"...","args":{...}}`；`id` 1..128 字符 `[A-Za-z0-9._:-]`；≤32 KiB |
| `result.json` | mod → 宿主 | `{"schema":2,"protocol","id","action","ok","code","message","data","duplicate","startedTick","tick","completedAt","state":{...}}` |
| `state.json` | mod → 宿主 | 最近真实状态快照（schema 2，见下） |
| `capabilities.json` | mod → 宿主 | 静态能力表：`schema, protocol, mod, modVersion, gameVersion, supportedCount, unsupportedCount, actions[], unsupported{}` |
| `executed-ids.txt` | mod 内部 | 最近 64 个已**开始执行**的命令 id（最新在前），跨进程重启防重放；`ping` 初始也会落盘 |

- 所有状态/结果/能力/id 环都用 `*.tmp` + `File.Move(tmp, final, overwrite:true)` 原子替换。
- 命令轮询每 4 个 Tick；状态每 15 个 Tick；结果/命令响应立即写（写失败保留内存中的 `_pendingResult` 重试，不会重放动作）。
- 命令字段 `session` 可省略（兼容手工/旧客户端），但本仓库宿主始终携带。
- `args` 必须是 JSON 对象；未知参数键在进入 handler 前以 `BAD_ARGUMENT` 拒绝。
- **幂等**：新 id 在**执行任何副作用之前**先插入 id 环并原子写盘；写盘失败则不执行并返回 `PERSIST_FAILED`。
  重复 id：命中内存中最近 16 条结果缓存且 action 相同 → 重新写回原结果（`duplicate` 仍为原值）；action 不同 →
  `DUPLICATE_CONFLICT`；更老无缓存 → `ok=true, code=DUPLICATE_IGNORED, data.duplicate=true, executed=false`。
  `lastResultId/lastResultAction` 相同的轮询直接跳过，不重复写文件、不虚增 `duplicateCommands`。
- 稳定错误码：`OK`、`DUPLICATE_IGNORED`、`DUPLICATE_CONFLICT`、`STALE_SESSION`、`BAD_REQUEST`、`BAD_ARGUMENT`、
  `UNKNOWN_ACTION`、`PRECONDITION_FAILED`、`UNSUPPORTED`、`GAME_NOT_READY`、`BRIDGE_INCOMPLETE`、`ACTION_FAILED`、
  `ACTION_TIMEOUT`、`NOT_FOUND`、`NO_PATH`、`LIMIT_EXCEEDED`、`PERSIST_FAILED`。
- 异步动作用 `startedTick < tick` 表示跨 Tick 完成；只允许一个活动操作，期间不取新命令（新命令文件等到结束后再处理）。
- 单条命令 ≤32 KiB，JSON 深度 ≤8、重复键拒绝；无 `System.Text.Json`/LINQ/Interlocked。

## 状态快照（`state.json` / `result.state`，schema 2）

顶层：`schema, protocol, snapshotVersion, sessionId, mod, modVersion, tick, updatedAt, gameVersion, bound, coreReady,
missing[], featureMissing[], commandErrors, tickFaults, writeErrors, duplicateCommands, lastCommandId, lastError,
capabilities{supportedCount,unsupportedCount,supported[],unsupported[]}, game, world, player, characters[], quests[],
event, activeMenuDetail`。

- `game`：`mode, modeName, hasLoadedGame, isTimePaused, paused, newDay, exitToTitle, isSaving, inEvent, isChatting,
  dialogueUp, isQuestion, activeMenu, activeMenuType, currentMinigame, loaderPresent`。
- `world`：`locationPresent, location, locationType, outdoors, isFarm, isGreenhouse, year, season, seasonName,
  dayOfMonth, dayOfWeek, timeOfDay, clock, weather, weatherForTomorrow, isRaining, isSnowing, isLightning,
  isDebrisWeather, isGreenRain, farm{present,buildings,animalsOnFarm}, map{width,height}|null`。
- `player`：`present, x, y, tileX, tileY, facing, money, health, maxHealth, stamina, maxStamina, canMove, usingTool,
  isEating, exhausted, isInBed, activeSlot, activeItem{...}|null, skills{farming,mining,fishing,foraging,combat,luck},
  dailyLuck, houseUpgradeLevel, deepestMineLevel, inventory{available,size,items[{slot, itemId, qualifiedItemId,
  name, displayName, stack, quality, category, type, isTool, tool?{upgradeLevel,attachmentSlots,efficient,instantUse,
  waterLeft?,isBottomless?}}]}, equipment{hat,boots,leftRing,rightRing,shirt,pants}`。
- `characters`：当前地点 `characters`（上限 32）——`kind`（npc/monster/character）, `name, displayName, x, y,
  tileX, tileY, facing`；NPC 额外 `isVillager, canSocialize, birthday{season,day}, friendship{points,hearts,status,
  giftsThisWeek,giftsToday,talkedToToday,roommateMarriage}|null`。
- `quests`（上限 24）：`id,title,description,objective,questType,moneyReward,daysLeft,completed,accepted,dailyQuest`。
- `event`：`{active:false}` 或 `{active:true,type,id,festivalName,isFestival,isWedding,playerControlSequence,
  currentCommand,commandCount}`。
- `activeMenuDetail`：`null` 或 `{type}`；当菜单是 `StardewValley.Menus.DialogueBox` 时含
  `isQuestion, selectedResponse, dialogueFinished, fullDialogueLength, responses[{key,text}]`。
  （NPC `checkAction` 打开的 DialogueBox 通常走 `characterDialogue`，`fullDialogue` 可为 null、`responses=[]`。）
- `snapshotVersion` 每次生成快照（包括内嵌到结果里的快照）递增；`sessionId` 每次进程启动变化。跨重启请同时用
  `sessionId` 区分，不能拿新旧快照版本号直接比较。

## 动作接口

所有动作通过 `action` 名 + `args` 调用。只读动作不修改游戏状态；下表“真实 API”列均已在 1.6.15.24354 元数据核对。

| 动作 | args（全部可选除非标注） | 真实游戏 API / 行为 |
| --- | --- | --- |
| `ping` | – | 返回 `pong,bound,coreReady,schema,protocol`；可在未绑定/标题时探测 |
| `get_capabilities` | – | 返回 `capabilities.json` 同构对象 |
| `get_state` | – | 立即捕获新快照放进 `result.state`（`data.captured=true`） |
| `get_locations` | – | 枚举 `Game1.locations`：`name,type,outdoors,isFarm,isGreenhouse`（≤250，真实存档 87 个） |
| `get_npcs` | `location?`, `includeMonsters?` | 默认当前地点；指定地点用 `Game1.locations`/`getLocationFromName`；≤200 个，含 NPC/怪物与友谊 |
| `get_farm` | – | `Game1.getFarm()`：建筑（`type,x,y,width,height,daysOfConstructionLeft,daysUntilUpgrade,upgradeName,isCabin,indoors,ownerId,runtimeType`）与所有地点 `animals` 去重后的动物（`location,name,displayName,type,displayType,age,health,happiness,fullness,friendship,buildingType,tileX,tileY`） |
| `get_tile` | `x`,`y` **必填** | `inBounds,mapWidth,mapHeight,passable,water,object,terrainFeature,characters`。`passable=location.isTilePassable(Vector2)`，`water=isWaterTile`，`object=getObjectAt(x,y,false)`，`terrainFeature=terrainFeatures[x,y]`（HoeDirt 含 watered/state/fertilizer/crop；Tree 含 growthStage/treeType/health/stump）。注意：`getObjectAt(...,false)` 不含可通行 Litter（树枝/石头/杂草），要看这些用 `get_objects` |
| `get_objects` | `x?`,`y?`,`radius?`(0..32,默认8),`limit?`(1..100,默认40),`terrain?` | 以玩家或 `(x,y)` 为中心，遍历 `Objects.Pairs`；按距离排序截断；`terrain=true` 同时返回附近 terrainFeatures（HoeDirt/Tree/Grass 等） |
| `pause_time` / `resume_time` | – | `Game1.isTimePaused = true/false`（内置 `PauseTime` 调试命令字段） |
| `set_time` | `time` | `time` 为 600..2600 的 10 的倍数；写 `Game1.timeOfDay` 并把 `Game1.outdoorLight = Color.White`；回读校验 |
| `set_money` | `amount` | `Farmer.Money` 0..2147483647；回读校验 |
| `add_money` | `delta` | `Farmer.Money + delta`，夹在 `[0, int.MaxValue]`；回读校验 |
| `set_stamina` | `value` | `Farmer.Stamina`，非负有限数，夹到 `MaxStamina`；回读校验 |
| `warp` | `location,x,y` | `Game1.warpFarmer(location,x,y,false,true)`（淡入淡出）；**异步生效**，用 state 验证到达 |
| `close_menu` | – | `DialogueBox.closeDialogue()`（对话）否则 `Game1.exitActiveMenu()`；返回 `changed,previousMenu,method,currentMenu` |
| `load_save` | `save` | 仅 `mode=0` 且 `currentLoader==null`；若活跃菜单是 `TitleMenu` 先 `Game1.exitActiveMenu()`（意外菜单则拒绝且不调用 Load）；再 `SaveGame.Load(save,false,false)`；返回 `requested:true,async:true,titleMenuDismissed:bool`，按宿主帮助函数等真实世界就绪 |
| `exit_to_title` | – | `Game1.ExitToTitle(null)`（`mode!=0` 时） |
| `select_slot` | `slot` 0..11 | `Farmer.CurrentToolIndex = slot`；回读；返回 `previous,now,item`（刚清 stowed 时 `item` 可能为 null，但紧邻的 `state.player.activeItem` 会正确） |
| `swap_slots` | `from,to` 0..35 | 用 `Inventory` 索引器交换两格（游戏真实 Inventory 对象，随后的 `result.state` 可验证） |
| `consume` | `slot?` 或 `item?`（名字/ItemId/QualifiedItemId）；`timeout_ticks?` 60..3600 默认 900 | `Farmer.eatObject(obj,false)`；只有 `isEating` 变 true 才按游戏调用方逻辑立刻减 1 并进入异步等待，等 `isEating=false` 后回报 `consumed,stackBefore/After,healthBefore/After,staminaBefore/After,ticks`。被 buff/满腹拒绝时立即 `ACTION_FAILED`；超时 `ACTION_TIMEOUT`（此时物品已开始消耗） |
| `use_tool` | `slot?` 或 `tool?`（`hoe/pickaxe/axe/wateringcan` 别名或物品名）；`x?`,`y?` | 仅 Hoe/Pickaxe/Axe/WateringCan；`(x,y)` 必须是正交相邻格，未给则用朝向格；设置 `FacingDirection` 后调用 `Tool.DoFunction(location, tileX*64+32, tileY*64+32, 1, player)`（与 `Farmer.useTool` 相同像素坐标/能量参数）。返回 `slot,tool,tileX,tileY,facing,power,staminaBefore/After,waterLeftBefore/After`。手持工具/进食/菜单/事件中拒绝；武器/钓竿等返回 `UNSUPPORTED` |
| `plant` | `slot?` 0..11；`x,y` **必填** | 要求种子（`Category=-74`）在工具栏、目标在玩家 1 格内、`HoeDirt` 为空且 `canPlantThisSeedHere(itemId,false)=true`；选中种子槽后调 `Utility.tryToPlaceItem(location,seed,x*64+32,y*64+32)`；用 `cropAfter` 与种子堆叠减少验证，未种成返回 `ACTION_FAILED` |
| `harvest` | `x,y` **必填** | 目标 1 格内 HoeDirt 的 `crop` 必须 `ReadyToHarvest`/`fullyGrown`；调 `HoeDirt.performUseAction(Vector2(x,y))`；返回 `harvested,cropBefore,cropAfter`；失败/未熟明确报错 |
| `interact` | `x?`,`y?`（缺省为朝向格） | 目标 1 格内；调 `Game1.tryToCheckAt(Vector2(x,y), player)`（即真实 A 键 action 检查/ModHooks 路径）。返回 `handled,activeMenu,dialogueUp`；`handled=false` 是合法“此处无可交互”结果（`ok=true`）。实测站在 Litter（Twig）上 `interact` 返回 `handled=true` 并拾取到 Wood `(O)388` |
| `talk` | `npc`（Name/displayName） | 要求玩家 `CanMove` 且 NPC 在 1 格内（Chebyshev）；设朝向并调用 `NPC.checkAction(player,location)`；返回 `npc,name,tileX,tileY,handled,activeMenu,dialogueUp` |
| `answer_dialogue` | `index?` 或 `key?` | 活动菜单必须是 `DialogueBox` 且有 `responses[]`；按 index/key 选 `Response`，调用 `GameLocation.answerDialogue(response)`，再把 `selectedResponse=-1` 并调 `DialogueBox.tryOutro()`（复刻 `receiveKeyPress` 的选中后处理）。双方同时给但指向不同 → `BAD_ARGUMENT` |
| `advance_dialogue` | – | 必须存在对话；若问题是未回答的真问题则拒绝（要求用 `answer_dialogue`）；调用 `Game1.pressActionButton(default(KeyboardState),default(MouseState),default(GamePadState))`（游戏自己的 action 按钮处理） |
| `walk_to` | `x,y` **必填**；`max_tiles?` 1..64 默认 40；`timeout_ticks?` 60..14400 默认 3600 | 要求世界可玩、无菜单/事件/使用工具/已有 controller。构造 `new PathFindController(farmer,location,Point(x,y),facing)`，查 `pathToEndPoint.Count` 与 `isPlayerPresent()`，赋给 `Character.controller` 字段；正常 `Farmer.Update` 驱动移动；后续 Tick 状态机在到达/中断/超时后返回 `arrived,tileX,tileY,fromX,fromY,pathLength,ticks`。**异步**动作 |

### 异步操作状态机

- `walk_to`：每 Tick 由 mod 检查玩家 `TilePoint` 和 `Character.controller`；到达即成功并清 controller；
  controller 被游戏清空但未到达 → `ACTION_FAILED`（`arrived=false`）；`NO_PATH` 在建 controller 后发现路径为空；
  `LIMIT_EXCEEDED` 表示路径长度 > `max_tiles`；`ACTION_TIMEOUT` 清掉自己的 controller 后返回。
- `consume`：`eatObject` 使 `isEating=true` 后纳入活动操作；每 Tick 等 `isEating=false`，完成时重新读
  `inventory/health/stamina` 生成结果；超时返回 `ACTION_TIMEOUT`（物品已扣减，数据里带 `consumed`）。
- 活动操作进行中不读取新的 `command.json`；完成后下一轮轮询再取下一条命令（严格串行）。

## 明确 UNSUPPORTED（注册在表中，返回 `UNSUPPORTED` 和原因）

| 名称 | 原因 |
| --- | --- |
| `fish` | 抛竿/咬钩/钓鱼小游戏需要时序敏感的输入环自动化，未在 1.6.15.0 验证到可靠的纯 API 实现 |
| `attack` | 近战挥砍受动画/鼠标点击门控（`didPlayerJustLeftClick`），战斗目标选择不是确定性 API；`use_tool` 有意排除武器 |
| `sleep` | `Game1.NewDay` 依赖床/事件/淡入淡出上下文，直接调不等价，可能卡住或写档 |
| `new_game` | 建人/农场初始化是 UI 状态机，且本构建历史上出现过 Saving 卡住，不实现 |
| `save_game` | 写存档需要独立备份/校验协议；当前只提供 `load_save`/`exit_to_title` |
| `craft` | CraftingMenu 状态机未实现 |
| `shop` | ShopMenu 购买流程未实现 |
| `place_object` | 非种子物品/家具放置依赖鼠标/tap 状态，未实现；只支持种子 `plant` |
| `equip_item` | 装备穿脱流经菜单，未验证；装备只读在 `player.equipment` |

此外不提供通用 `eval`、任意反射调用、任意文件读写、截图/坐标/OCR、**睡眠跨日**、**新建存档**或 Android 11+ 部署门禁放宽。

## 扩展机制

动作注册集中在 `GameBridge.RegisterActions()`：每个能力是一条 `ActionDescriptor`（`name, category, summary,
allowedArgs, supported, unsupportedReason`）+（可选）handler 委托。新增动作只需：

1. 用 `Register(name, category, summary, allowedArgs, handler)` 注册；参数先用 `ArgReader` 做类型/范围校验，未知键自动拒绝；
2. handler 内只通过 `GameBinding`/缓存成员访问真实游戏对象，所有调用仍在 `OnTick` 线程；新成员加入 `GameBinding.ResolveExtended()` 并写入 `FeatureMissing` 以便契约测试检测；
3. 需要跨 Tick 的动作返回 `ActionOutcome.Started(new PendingOperation{ Action="...", DeadlineTick=... })`，在 `AdvanceOperation` 里处理；
4. `capabilities.json` 与 `state.capabilities` 自动从注册表生成，无需另改宿主。

宿主 `mumu_control.py` 通过协议字段和 `capabilities.json` 发现能力；新增动作可直接 `action("name", {...})` 调用。

## 安全边界与已知限制

- mod DLL 在游戏进程内拥有完全权限；manifest 校验不是安全沙箱。只接受固定动作和 typed args，不暴露代码/反射执行面。
- 状态/结果不读取存档正文、存档路径、玩家名或农场名；`load_save` 只把宿主给的文件夹名交给 `SaveGame.Load`。
- **MuMu 真机实测（2026-12-26，VM index 0 / V2309A / Android 12 / x86_64-Houdini）**：
  - C 包（`app-modded-debug.apk`，SHA-256 `5e93c165…`，同签名 `858ef62d…`）`install -r` 覆盖诊断版 D 成功；Saves/Mods 已先备份。
  - Loader 报告 `MuMu.Automation` Initialized、`events=ready`、snapshot 与部署 DLL 哈希一致；`state.json` 全字段绑定
    `bound=true, coreReady=true, missing=[], featureMissing=[]`。
  - v2 历史真机完成：title→世界加载后 `close_menu` 清残留 `TitleMenu`、`select_slot`、`pause/resume`、`set_time` 回读、
    `add_money`（+123 后同 id 重放不重复执行再 -123 回原值）、`swap_slots` 往返（inline state 验证）、`warp` FarmHouse→Farm、
    `get_locations`(87)/`get_npcs`/`get_farm`/`get_tile`/`get_objects`、`walk_to` 到达 (70,20)→(71,20)（pathLength 2, ticks 8）、
    `use_tool` Hoe（生成 HoeDirt，stamina 270→268）、WateringCan（watered=true，waterLeft 40→39，stamina→266）、
    `interact` 在 Twig 所在格拾取 Wood（库存 5→6 项）、Town 对 Alex `talk`（`dialogueUp=true, activeMenu=DialogueBox`）
    并 `close_menu` 关闭。
  - **v3 更新（2.1.0，2026-12-26）**：v2 曾只做事后 `close_menu`；v3 对照真实 1.6.15.24354 发现正常入口
    `LoadGameMenu.SaveFileSlot.Activate` 会立即 `Game1.exitActiveMenu()`，2.1.0 已在对齐读档前清理。但真机 A/B：
    清理后仍多次在 mode6 停滞（冻结 tick 285..2040 不等，标题等待120/300/1200 tick、重启 VM 后仍可复现）；4/17
    清理后加载成功。停滞时托管主循环线程睡眠、ThreadPool worker 空闲、无异常，`debuggerd` 仅能显示 JIT 未知地址。
    因此 **生命周期是触发因素、根因未彻底解决（HOLD）**。主机已加 Tick 停滞/进程失联检测与显式恢复；不要在
    未备份/有价值存档上使用 `load_save`。游戏日推进很快，测试后应及时停止，避免未暂停跨日自动保存。
    本次专用试验副本 `AutoTestFarm_20261226`、原始 `B3Farm_457885503` 哈希不变；误自动保存的另一个测试副本已隔离并从
    v3 基线备份恢复，10/10 Saves 最终与 pre 一致。详见 `docs/audit/automation-v3-report.md`。
  - 未能真机验证：`plant`、`harvest`、`consume`（测试存档无种子/食物）、`answer_dialogue`/`advance_dialogue`
    （真实 NPC 首句无选项）、`load_save` 的跨重启幂等、`get_farm` 中动物（测试存档 0 动物，建筑列表真实）。
    这些仅有主机合成测试（`AutomationTests` 164/164）覆盖，不宣称真机 PASS。
