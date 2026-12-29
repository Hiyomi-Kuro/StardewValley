# Phase 2.2-C 存档事件契约决策记录（DECISION PENDING）

| 项 | 值 |
| --- | --- |
| 状态 | **DECISION PENDING / 未实现、未公开** |
| 适用版本 | StardewValley 1.6.15.24354 / versionCode 239 |
| 当前证据 | P.3 静态归属 + Phase 2.2-A 合成/最终 APK（D1/D2 历史）+ Phase 2.2-B2 主机/合成与 D3 静态反验 + **Phase 2.2-B3 暂停检查点**：固定 D3 在 MuMu `V2309A` / Android 12 / API 32 / `x86_64` 翻译环境 **S1/S2/S3 PASS，S4–S7 NOT_RUN**；启用读取器新建存档卡死的对照问题未解决，整体 **HOLD** |
| 关联 | [Phase 2.2-B2 报告](../audit/phase2.2-b2-report.md) · [Phase 2.2 报告](../audit/phase2.2-report.md) · [P.3 报告](../audit/phase2.1-p3-end-to-end-attribution-report.md) · [事件契约](phase2-events.md) |

> 本文件只做决策准备，**没有**修改 `IModEvents`、`IModContext`、事件调度器、Bootstrap 或公开 API。
> Phase 2.2-B2 只修复了**诊断仪器**并构建 D3；B3 已取得 D3 的 S2/S3 真机正证据，但 S4/S5
> 尚未运行，且诊断系统存在新建存档卡死风险。不得把任何候选时机写成“已实现”或“已验收”，
> 公开事件仍保持 DECISION PENDING / HOLD。

---

## 1. 要回答的问题

一次普通单机读档成功后，Mod 最早可以在什么时刻安全读取世界？

| 候选 | 观察点 | 能证明 | 不能证明 |
| --- | --- | --- | --- |
| **A. 装载交接** | `UpdateTitleScreenDuringLoadingMode` 推进后：`mode=3 && moved && hasLoadedGame` | 该枚举器自己在同一次 `MoveNext` 内完成成功翻转；identity 可归属 | `OnDayStarted` 尚未执行；NPC/地点/日初始化可能仍在后续 |
| **B. 日初始化完成** | `OnDayStarted()` 唯一正常 `ret` | 日初始化完成，世界字段已就绪 | 一帧之后；identity 已不可达；同一入口也有跨日/菜单关闭调用 |
| **C. 首个 Tick** | `GameRunner.Update` 的 Tick | 游戏循环已进入 | 不知道是哪次尝试；可能早于/晚于完成，且不能归属 |

P.3 的静态结论是：A 的推进点 + `hasLoadedGame` 足以判断“本次装载完成交接”；B 更接近“世界可用”，
但身份在 B 已经不可达，且 B 有第二个调用者。**这正是必须用真机轨迹拆开的地方。**

---

## 2. 设备证据如何决定

先跑 `Tools/check_phase22_trace.py`：

- **D2 旧轨迹（schema 1）**：校验器保留原格式原语义，D2 的 S2 仍为 **FAIL**（`EntryMatchesPending=0`）。
  B2 静态根因是目标桥 `WorldLoading` 把 `loadedGame` 实参压入 `moved` 位、`loaded` 位固定为 false；
  这不是“允许旧 trace 通过”的理由，schema 1 也不会被静默重解释。
- **D3 新轨迹必须为 schema 2**：含显式 `state` 列、`currentTid` W 快照与有界缓冲/故障计数。任何
  `dropped/logDropped/identityExhausted/readErrors/writeErrors/recordFaults/bridgeRefusals>0`、
  旧尝试迟到、重复完成、错误线程、跨 epoch 或未知状态 → **FAIL/INCONCLUSIVE**。

- S2 必须 PASS：一次 `AttemptCreated`、一次 `EntryMatchesPending`、一次 `CompletionAccepted`，
  完成记录 `kind=5, mode=3, moved=1, loaded=1`，无 Foreign/Duplicate；
- S3 必须 PASS：completion 总数仍 1，至少一个 `DayEdgeAfterCompletion`；
- S4/S5 必须 PASS：reset 后无 completion；同档重载 2 次独立完成；
- 任何 `dropped>0`、`identityExhausted>0`、`readErrors/writeErrors>0` → 证据不足，不进入契约实现。

### 2.1 候选 A 的准入条件

全部成立才选 A：

1. S2 的 `CompletionAccepted.tid == mainTid`；
2. S2 的 completion 是该尝试唯一一次完成，之后没有第二次 `LoadAdvanced` 改写 mode；
3. S3 的 day edge 在 completion 之后，不增加 completion；
4. 同一 trace 里没有 `ForeignAttempt` / `NoPendingAttempt` / `UnknownIdentity`；
5. 在 completion 之后、day edge 之前没有崩溃/ANR/错线程证据。

若 A 通过，事件语义是“**本次读档的装载交接完成**”，不是“所有日初始化已完成”，文档必须写清
`OnDayStarted` 仍会晚一帧执行。

### 2.2 候选 B 的准入条件

全部成立才选 B：

1. S2 的 `DayEdgeAfterCompletion` 存在且与 completion 同一 attempt；
2. day edge 的 `tid == mainTid`（若跨日路径在工作线程，B 需要额外线程策略）；
3. S4 的 reset 之后没有 pending/completion；
4. S5 的同档重载仍是两次独立完成；
5. completion 与 day edge 之间的窗口没有重复 day edge/第二个尝试。

若 B 通过，事件语义是“**日初始化完成，世界可供 Mod 读取**”；触发点晚一帧，且必须用 pending
把 `OnDayStarted` 归到正确 attempt，不能把普通跨日误当读档完成。

### 2.2.1 W 世界快照（本轮新增的仪器）

读取器在 `CompletionAccepted` 后的下一 Tick 写 `after_completion`，在 `DayEdgeAfterCompletion` 后的
下一 Tick 写 `after_day`：

```text
W|phase|seq|attempt|mode|loaded|playerPresent|locationPresent|year|season|day|mainTid|currentTid
```

Phase 2.2-B2 的 schema 2 在末尾追加 `currentTid`（实际读取快照的 Tick 线程）；它只读
`Game1.player`/`currentLocation`/`year`/`season`/`dayOfMonth` 的**存在性与整数**，不记录角色名、
农场名、路径或存档内容。快照仅用于区分三个不同概念：**装载交接完成**（该 attempt 的
`CompletionAccepted`）、**世界初始化完成**（`OnDayStarted` 的 day edge，仅辅助）、**世界已经可读**
（下一 Tick 的 W 快照）。三者互不替代，也都不等于公开事件。判定：

- `after_completion` 已 `playerPresent=1, locationPresent=1`，日期合法 → 候选 A 具备“Tick 入口可读世界”
  的设备证据；仍不能证明 `OnDayStarted` 已完成。
- `after_completion` 的 player/location 为空或日期非法，而 `after_day` 合法 → 候选 B 更合适。
- 两个快照都缺失/未知 → **HOLD**，不得用静态/合成结果补位。

### 2.3 两者都不通过时

- 保持内部诊断，不公开事件；
- 记录缺失证据（线程、字段就绪、mode 7、取消路径）；
- 不引入 Tick 采样兜底：P.3 已证明全局 mode 无法区分“谁改的”，采样只会把 UNKNOWN 伪装成事件。

---

## 3. 契约草案（仅提案，不是承诺）

如果 A 通过，建议名称 **`SaveLoaded`**；如果 B 通过，建议名称 **`WorldReady`**（或 `SaveLoaded`
但文档明确“日初始化完成”）。名称由证据决定，不先写死。

```csharp
// PROPOSAL ONLY - not present in the shipped API
public interface IModEvents
{
    IDisposable OnGameLaunched(Action<GameLaunchedEventArgs> handler);
    IDisposable OnTick(Action<TickEventArgs> handler);
    IDisposable OnSaveLoaded(Action<SaveLoadedEventArgs> handler); // name/timing TBD
}

public readonly struct SaveLoadedEventArgs
{
    public bool IsNewGame { get; }   // only if new-game evidence exists; otherwise omit
    public int ThreadId { get; }
}
```

| 契约项 | 提案 |
| --- | --- |
| 次数 | 每次成功普通读档 **1 次**；标题/失败/取消 **0 次** |
| 同档重载 | 每次重载 **+1**，不按存档名/session/对象地址去重 |
| 普通跨日 | **0 次**（不得把 `OnDayStarted` 的跨日调用算成读档完成） |
| 回标题 | reset 取消 pending；旧尝试不能完成或吞掉后续尝试 |
| 线程 | 只在游戏循环线程派发；若证据显示完成边在其它线程，HOLD，不派发 |
| 新游戏 | **不在本契约内**；需要 `generateNewFarm` 创建/推进配对证据 |
| 取消/失败 | 无完成边 → 0；`mode 0` 不得完成 |
| mode 7 | 仪器盲区；未观察路径标 UNKNOWN |
| 异常 | 没有正常完成边就不派发；handler 异常按现有调度器隔离 |
| 重入/顺序 | 沿用现有调度器：快照、ordinal mod id、同 Mod 注册顺序、重入拒绝 |
| 版本 | `AssemblyVersion` 保持 1.0.0.0；若新增接口成员，API 版本从 1.1.0 → **1.2.0** |

### 3.1 二进制兼容风险

`IModEvents` 是消费者接口（Mod 不实现它，只调用它）。新增成员在正常情况下不改变旧 Mod 已绑定的
方法槽，但必须用**按冻结 1.1.0 契约编译**的旧 Mod 重新验证，不能只跑新 fixture。

本轮已做 host-only 探针：

```text
Tools/tests/Compat110       frozen 1.1.0 IModEvents（无 SaveLoaded）
Tools/tests/CompatConsumer  compiled against 1.1.0, calls OnTick
Tools/tests/Compat120       proposed 1.2.0, OnSaveLoaded appended
Tools/tests/CompatHarness    loads consumer against 1.2.0

consumer_assembly = CompatConsumer, Version=1.0.0.0
contract_assembly = ModFramework.Runtime, Version=1.0.0.0
tick_calls=1, consumer_ticks=1
RESULT: PASS
```

这只证明“追加成员后，1.1.0 消费者仍能绑定并调用 OnTick”，**不证明**新成员的语义、线程或次数；
后者仍必须等 S2–S5 真机证据。若真实运行时（MonoVM）出现不同结果，回退方案是新增独立接口
（例如 `ISaveEvents`）而不是改 `IModEvents`。

---

## 4. 实现前置门禁

| 门禁 | 要求 | 当前 |
| --- | --- | --- |
| S2 普通读档 | schema 2 trace validator PASS + 同线程 + 唯一完成 | **PASS（仅 MuMu 翻译环境）**：identity/epoch/主线程一致，W player/location/日期合法；Entry 仍是非拥有观察 |
| S3 普通跨日 | completion 不增 + day edge 存在 | **PASS（仅 MuMu 翻译环境）**：实际睡到第二天，仍 1 completion；W `after_day` 只对应首次日边，不编码第二次跨日边 seq |
| S4 回标题 | reset 只取消其时的非终态活动尝试；之后无完成 | **NOT_RUN**（暂停检查点） |
| S5 同档重载 | 2 次独立 identity/attempt 完成 | **NOT_RUN**（暂停检查点） |
| 诊断不破坏运行 | 新游戏新建存档流程不被诊断卡死 | **HOLD**：启用读取器时卡在 `Saving…`，暂时移出后完成创建；未定位/未修复 |
| 旧 Mod 兼容 | 冻结 1.1.0 契约 fixture 通过 | **PASS（host probe，1.1.0→1.2.0 追加成员）**；1.0.0 Loader 兼容此前已过 |
| 最终 APK | 事件钩子、签名、A/B/C 隔离复验 | D3 诊断 APK **FINAL_APK 静态反验 PASS**；不是发布包、未安装 |
| 回退 | 同签名安装/回滚路径已证明 | 未安装 D3 |

只有全部门禁通过，才允许写 `SaveLoaded`/`WorldReady` 的实现与发布候选。

---

## 5. 本轮明确不做

- 不新增 `SaveLoaded`/`WorldReady`/`DayStarted` 公开成员；
- 不改 `IModEvents`、`IModContext`、`EventDispatcher`、`Bootstrap`、Loader；
- 不把诊断 APK 当发布包；
- 不用静态/合成结果替代 S2–S5 的设备证据；
- 不扩大 Android 11+、Harmony、NDK 或多人/新游戏支持口径。
