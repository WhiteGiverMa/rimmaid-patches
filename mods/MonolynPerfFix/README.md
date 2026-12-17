# 墨诺灵性能优化 / Monolyn Performance Fix 1.0.0

面向 RimWorld 1.7 独立 sidecar：只针对 `ASEL.MonolynRace`（Monolyn Race，工坊 `3742031864`）的 6 条热点链做等价替换。零编译期上游依赖、逐模块契约校验、签名漂移时只跳过对应模块、不写任何存档数据、可随时装卸。

- packageId：`whitegiver.monolyn.perffix`
- 支持版本：`1.7`
- 依赖：Harmony（`brrainz.harmony`）、Monolyn Race（`ASEL.MonolynRace`）
- 加载顺序：`loadAfter` 两者

## 上游基线（审计与验证所用版本）

| 输入                | 版本 / 路径                                                                      | SHA-256                                                            |
| ------------------- | -------------------------------------------------------------------------------- | ------------------------------------------------------------------ |
| ASEL.dll            | 741,888 B，mtime `2026-11-23 19:36:42`，`...\3742031864\1.7\Assemblies\ASEL.dll` | `B0F7354D7C5D9745C25AEA804C08A1840A9D0F9AC27F54C45B43766A058998B5` |
| Assembly-CSharp.dll | 游戏 1.7.5028 rev893                                                             | `2C7329071431F108378CC1D2C2B0D2A3DCEBD5D3053D7BD4F60684FD00966919` |
| UnityEngine 桩      | `UnityStubs.dll`                                                                 | `FA77B238BE70AA3FABC6C7B8C67E121FFC1E774FB81FFC17EB650BF318FFA622` |
| 0Harmony            | `...\2009463077\1.7\Assemblies\0Harmony.dll`                                     | `7252FBE77BC96FCFB5E6AA446A4957F4547DE312D889046FE3EC7D15F7F0FCF5` |

ASEL 更新后请先重新跑离线验证（见下）；哈希变化本身不会让补丁崩溃，但可能让某些模块因契约不匹配而自动跳过。

## 安全边界

- **不写存档**：没有 `GameComponent` / `MapComponent` / `ThingComp` / `HediffComp` 注入，没有 `ExposeData`，所有索引都是运行期内存结构，读档/新游戏时自动清空重建。
- **零上游编译依赖**：`Source\MonolynPerfFix.csproj` 只引用 `Assembly-CSharp.dll`、`UnityStubs.dll`、`0Harmony.dll`；所有 `ASEL.*` 类型、字段、方法都通过反射解析。
- **逐模块 Fail-Closed**：每个模块独立校验目标类型、方法签名、返回类型、关键字段类型。任一不匹配只打印 `[MonolynPerfFix] WARN ...` 并跳过该模块，不抛异常、不影响其他模块。
- **装载顺序无关**：`SetFaction_Postfix` 的拦截是对 ASEL 静态补丁方法挂 Prefix，不依赖 ASEL 何时 `Patch`；`loadAfter` 只是为了让日志顺序稳定。
- **线程**：P1 的弱缓存与 P5 的批量作用域均为线程安全（`ConditionalWeakTable` + `[ThreadStatic]` 深度计数）；其余模块只在主线程（Tick / 警报 / 建造 / 渲染选中覆盖层）运行。

## 六个模块

### P1 stat 缓存（`Building_Crucible.MaxHeat/CoolingRate`、`CompLightStorageLantern.MaxLight`、`CompLightCharge.decay/charge`）

**现状**：这些 getter 每次都走 `StatExtension.GetStatValue(..., -1)`。ASEL 的 `ForgeHeatCapacity`、`ForgeCoolingRate`、`ForgeCoolingEfficiency`、`MNLightCapacity`、`LightCollectionAmount` 不是 `cacheable`，原版 `temporaryStatCache` 为 `null`，所以传 `60` 也不会启用原版缓存（离线测试已证实：同一个 `cacheStaleAfterTicks=60`，`cacheable` stat 50 次只算 1 次，ASEL stat 50 次仍算 50 次）。同时这些 stat 被 `CompProperties_Facility.statOffsets` 标记为 mutable，不能永久缓存。

**做法**：为每个属性维护一个 `ConditionalWeakTable<Thing, Entry>` 弱引用缓存，TTL 60 tick（≈1 秒）。命中直接返回上次值；未命中用与上游完全相同的 `GetStatValue(..., true, -1)` 计算。`CoolingRate` 整个公式（`Mathf.Max(2f, rate * efficiency)`）作为一个缓存项，避免两个 stat 时间戳不一致。

**等价性**：未变化时数值逐位一致；设施连线、品质、装备等变化在 ≤60 tick 内生效（测试覆盖：改变 base value 后立即读取仍为旧值，跨 60 tick 刷新为新值）。

### P2 机械体建造带宽索引（`MonolynUtility.ActiveMechProduction` / `ActiveMechProductionCount`）

**现状**：每次机械体 Bill 校验 / 建造机每 300 tick，都遍历 `Find.Maps` → `listerBuildings.allBuildingsColonist`，用 LINQ `Where(...).ToList()` 过滤全部殖民者建筑，再逐座检查 `CompFormatorOverseer.tunedTo` 与 `recipe`。全档通常只有 0–2 座建造机。

**做法**：

- 通过 `Building_MonolynProducer.SpawnSetup` / `Destroy` 的 Postfix 维护一个 `List<Thing>` 精确索引，查询入口先与 `Current.Game` 对齐（切档即清空，旧档对象绝不会被新档的 `Find.Maps[mapIndex]` 误判为 Spawned）；查询时再过滤 `Spawned && !Destroyed && Faction == Player && def.thingClass == Building_ConstructFormator`。
- 两个上游方法都改为 Prefix 直接返回：`ActiveMechProductionCount` 单遍累加 `BandwidthCost`，不分配中间 `List<ThingDef>`（实测 200 次调用仅 40 B 一次性噪声）；`ActiveMechProduction` 只分配返回所需的那个 List。
- **零陈旧值**：不使用按 tick 缓存，每次读取实时 `tunedTo` / `recipe` 字段；换配方、改调谐、增删建造机都立即生效（测试覆盖）。

**等价性**：筛选条件与上游 `allBuildingsColonist` + `def.thingClass == typeof(Building_ConstructFormator)` + `tunedTo == pawn` + `recipe != null` 一致；返回顺序为注册（生成）顺序，与上游逐地图/逐建筑列表顺序在集合内容上等价。

### P3 洗礼池警报索引（`Alert_insufficientLight.InsufficientFont`）

**现状**：每次警报刷新遍历所有地图的 `ThingsInGroup(BuildingArtificial)`（成千上万的墙/门/建筑），只为找 0–2 座 `Building_BaptismalFont`。

**做法**：`Building_BaptismalFont.SpawnSetup` / `DeSpawn` 维护精确索引；索引读取入口先与 `Current.Game` 对齐，并在每次读取时 prune 掉 `null / Destroyed / !Spawned` 的条目（即使弃图走 `Notify_MyMapRemoved` 不触发 `DeSpawn`，也不会永久强引用旧建筑对象图）。Prefix 清空并填充警报自己的 `insufficientLightResult` 字段（返回同一个 List 实例）。

**等价性**：列表内容与上游一致；顺序按生成注册顺序，而非地图/thing-group 顺序（仅影响点击循环顺序，不影响警报内容或数量）。

### P4 `Pawn.SetFaction` / `Pawn.SpawnSetup` 亲属关系（`HarmonyPatches.SetFaction_Postfix` + `Pawn.SpawnSetup` + `Gene_UnitaryCohesion.SetRelationships`）

**现状**：任何 `SetFaction`（敌对袭击、机械体、动物、囚犯……）都会让 ASEL 遍历全部自由殖民者并重建 `Consanguinity` 关系；`SetRelationships` 内部再用 LINQ 扫描 `map.mapPawns.AllPawns`，循环里 4 次 `DefDatabase.GetNamed("Consanguinity", true)`。

**做法**：

- 给 ASEL 的 `SetFaction_Postfix` 挂 Prefix：玩家派系 **且** 存在 `UnitaryCohesion` 基因（不要求 active——上游 `UpdateKin` 对 inactive 基因也会调用 `SetRelationships`）时才放行原逻辑；敌对/无基因刷怪 100% 零扫描。
- 新增第二个精确入口 `Pawn.SpawnSetup` Postfix：`Current.Game != null && pawn.Faction == 玩家派系 && genes.GetGene(UnitaryCohesion) != null` 时，直接对该 Pawn 自己的基因调用我们已重写的 `SetRelationships()`。这样离图（商队、空投舱、冷冻休眠、任务暂住）期间 `SetFaction` 建不了的关系，会在小人入图时立即补齐——它扫描同图所有 `HasActiveGene` 的同族并**双向**建立关系，O(同图 Pawn)、零分配。`pawn.relations` / `other.relations` 均有判空保护；读档时的 `respawningAfterLoad == true` 直接跳过（关系已在存档里，避免读档期间 O(殖民者×地图对象) 的重复重建）。
- `SetRelationships` Prefix 返回 false 并自己执行：缓存 `Consanguinity` def，用 `for` 遍历 `AllPawns`，逐项保持上游的“同派系 + 对方 `HasActiveGene(def)` + 双向补关系”语义。

**等价性/取舍**：离开玩家派系不会删除关系（上游也不删），因此 `SetFaction` 早退安全。我们**主动放弃**了“靠后续无关敌对 Pawn 的 `SetFaction` 顺带修复关系”的副作用，改由 `SetFaction`（玩家+基因）与 `Pawn.SpawnSetup`（玩家+基因）两个精确入口即时维护；测试覆盖离图入图、active/inactive 基因、敌对/无基因 0 触发、双向关系与幂等重复调用。

### P5 光芒网络（`CompLightDistributor` / `CompLightBuilder` / `ASELComponent.UpdateConnections`）

1. **建拆批量合并**：`Reconnect()` 和 `ChangeBuilding()` 进入 Prefix `LightBatch.Begin()`，Finalizer `End()`。批量作用域内 `UpdateConnections` / `UpdateDistributorCells` 只置脏并返回 false；最外层退出时只执行一次 `UpdateConnections`（其末尾自带一次 `UpdateDistributorCells`）。
2. **收敛早停**：`UpdateConnections` 改为最多 `Distributors.Count + 3` 轮，但一轮内 `ConnectedWithTower` 没有任何变化就 `break`。这是一个确定性迭代的不动点：一整轮无任何 `ConnectedWithTower` 变化即已收敛到与跑满相同的固定点。
3. **`loopDetecter` 重写**：迭代 DFS + `visited` 集合，检测到 `node == dis` 时只清理该节点的接收器并立即返回；每次调用至多提示一次（避免多路径重复弹通知），不再指数重入，也不会在遍历集合时修改集合。
4. **框选覆盖层去重**：`PostDrawExtraSelectionOverlays` 只在“当前物体是选中列表里第一个带 `CompLightDistributor` 的物体”时绘制 `DrawFieldEdges`；只要选中列表里存在 distributor 而当前 parent 不是第一个，就直接跳过——即使引擎乱序调用也不会画第二次。首个节点的连线/箭头逻辑保持原样；仅当选中列表无法识别时才回退到 `drawnFrame` 保护。

**等价性**：批量结束后网络状态与逐次重建一致；早停固定点一致；环检测的提示与“清理目标节点接收器”副作用一致；覆盖层只减少重复绘制，首个 distributor 的连线和箭头不变。

> `CompLightDistributor.PostSpawnSetup` 里 `UpdateConnections()` 后紧跟的 `UpdateDistributorCells()` 确实是冗余的，但它每次放置只跑一次，不在热路径上；为避免改变放置瞬间的时序，本补丁保留该调用。

### P6 光芒伤害（`HediffComp_LightDamage.ApplyLightDamage`）

**现状**：硬编码 `Find.CurrentMap.mapPawns.AllPawnsSpawned.Where(...)`：

- 多地图时扫错地图；`Find.CurrentMap == null` 时直接 NRE。
- 先 `Any()` 再 `RandomElement(...)`，两次枚举 `Where`；`Any()` 会在第一个匹配处短路，所以实际 LOS 次数是 `1 + N`（N=候选数），`RandomElement` 再跑 N 次。

**做法**：Prefix 返回 false，改用 `pawn.Map`（`pawn.Map == null` 时按“无候选”处理，随后仍执行原版的 `-5` 光/移除 hediff 尾部逻辑）；单遍 `for` 循环，按“非自身 → HostileTo → 距离 → LineOfSight”从便宜到昂贵过滤，蓄水池抽样（`Rand.Range(0, seen) == 0`）等概率选一个目标；伤害/光束/眩晕/扣光/源特效逐行保持原样。

**等价性**：单候选/多候选的随机分布一致；多地图改为在 `pawn.Map` 生效；`CurrentMap == null` 不再 NRE。测试证明 RED 命中错误地图的 Pawn，GREEN 命中 `pawn.Map` 上的 Pawn。

## 离线验证

```powershell
pwsh -NoProfile -File .\Validation\validate.ps1
```

验证器直接加载真实 `Assembly-CSharp.dll`、`UnityStubs.dll`、`0Harmony.dll`、真实 `ASEL.dll` 与构建出的 `1.7\Assemblies\MonolynPerfFix.dll`，用真实的 RimWorld 对象图跑 RED（未打补丁）→ 安装 → GREEN（已打补丁），并校验两个 DLL 逐字节一致。图形/射线/伤害应用等 Unity 副作用在驱动内被计数型桩替换，其余逻辑全部走真实游戏代码。

**结果：132 项检查全部通过（RED/GREEN + 跨档/离图/乱序/空 Def 回归 + 契约漂移）。**

关键实测（同一进程、同一夹具，RED → GREEN）：

| 指标                                                                   | RED                        | GREEN            |
| ---------------------------------------------------------------------- | -------------------------- | ---------------- |
| P1 原版 `cacheStaleAfterTicks=60` 的 stat 全算次数（cacheable / ASEL） | 1 / 50                     | —                |
| P1 50 次 `MaxHeat` 读取触发 stat 全算次数                              | 50                         | 1                |
| P2 200 次 `ActiveMechProductionCount`（2000 座普通建筑）分配字节       | 68,840                     | 40（<1 B/次）    |
| P2 同上耗时（Stopwatch ticks）                                         | ≈20,000–23,000             | ≈700–730（≈30×） |
| P3 警报刷新触发 `ListerThings.ThingsMatching`                          | 4                          | 0                |
| P4 敌对 `SetFaction` 触发 `UpdateKin`                                  | 1                          | 0                |
| P5 4 节点链收敛：`UpdateConnection` 调用                               | 28                         | 8                |
| P5 `Reconnect`（3 接收器）：`UpdateConnection` 调用                    | 16                         | 1                |
| P5 `Reconnect`（3 接收器）：格子重建次数                               | 8                          | 1                |
| P5 `loopDetecter` 在 21 节点 DAG 上的访问次数                          | 2,047                      | 1                |
| P5 3 个选中 distributor 同帧 `DrawFieldEdges`                          | 3                          | 1                |
| P5 乱序调用 overlay（先第 2 个再第 1 个）`DrawFieldEdges`              | —                          | 1                |
| P5 多路径汇合环路提示次数                                              | —                          | 1                |
| P6 3 个候选的 LOS 射线次数                                             | 4（`Any` 短路 1 + 随机 3） | 3                |
| P6 3 个候选的 RNG 抽取次数                                             | —                          | 1                |

补充说明：审计时曾预期 P6 是“两遍完整扫描（2N）”，实际 `Any()` 在第一个匹配处短路，所以真实 RED 是 `1 + N`；GREEN 仍去掉这次额外射线，并修复多地图扫错图 / 无 CurrentMap NRE。P1 的“复用原版 temporaryStatCache”经核实对这些 stat 无效（未标记 `cacheable`），因此采用弱引用 60 tick 缓存，测试同时验证了数值一致性、TTL 刷新与陈旧上界。

新增回归覆盖：

- **P2/P3 跨档**：Game A 注册建造机/洗礼池后直接 `Current.Game = gameB`（不手动 Clear），`ActiveMechProduction(Count)` 与洗礼池警报均返回空、索引条目为 0；Game B 中弃图（`Destroyed`）的洗礼池在下一次读取时被 prune。
- **P4 离图入图**：`pawn.Map == null` 的玩家+基因小人触发 `SetFaction`（确认进入 `UpdateKin`、但建不了关系）→ 入图后 `SpawnSetup` Postfix 立即与同图已有墨诺灵建立双向 `Consanguinity`；敌对/无基因小人的 SpawnSetup 不入扫描，重复调用幂等。
- **P5 乱序/多路径**：先调用第 2 个选中 distributor 的 overlay 再调用第 1 个，同帧 `DrawFieldEdges` 仍只有 1 次；两路径汇合到同一 target 的环路只提示 1 次并完成清边、无异常。
- **P6 空 Def 尾部**：`BeamEffect == null` 且无候选时，非玩家 Pawn 正常移除 hediff、玩家 Pawn 正常扣 5 光；有候选但 `BeamEffect == null` 时安全跳过特效/伤害且不抛异常；3 候选时 LOS 恰为 3 次、RNG 抽取恰为 1 次。

## 失效监测与退役条件

出现以下任一情况时，先看 `Player.log` 中的 `[MonolynPerfFix]` 日志：

- `ASEL.dll` SHA-256 不再是 `B0F7354D...`（上游更新）：可能出现 `WARN module '...' skipped`。此时应重新审计并更新本补丁。
- 任何模块打印 `skipped: ...`：该模块未生效，其余模块继续工作，游戏行为回到上游。
- 游戏版本不再是 `1.7.5028`：`Assembly-CSharp` 的 `StatWorker`、`GenSight`、`MapPawns` 等实现可能变化；P1 的 60 tick 语义、P6 的 API 需要复核。
- 若未来 ASEL 自己给这些 stat 设置 `cacheable="true"`，P1 的弱缓存仍然正确（只是多一层），但可考虑退役 P1。

## 注意 / 已知边界

- P1 存在 ≤60 tick（≈1 秒）的 stat 陈旧窗口。实际热力学每 500 tick 才更新一次 `Heat`/`CoolingRate`，而缓存 60 tick 就过期，因此模拟结果不受影响；只有每 tick 的 0.8 过热报警阈值与显示可能在 1 秒内使用旧值。
- P3 警报列表顺序为注册顺序，与上游地图/thing-group 顺序不同（内容、数量、`AlertReport` 一致）。索引在读取时 prune 掉非 Spawned/Destroyed 条目；重新入图的洗礼池依赖 `SpawnSetup` 重新注册（游戏正常流程会触发）。
- P4 的关系维护只有 `SetFaction`（玩家+基因）与 `Pawn.SpawnSetup`（玩家+基因）两个入口；不再依赖其他无关 Pawn 的 `SetFaction` 顺带补关系（这是有意的取舍）。
- P5 的 `ChangeBuilding` 批量作用域内，光芒分配会延迟到本次建拆结束时统一重建（原版是每注册一个接收器就重建一次）；最终网络状态一致，极端情况下少一次瞬时分光。
- P5 `loopDetecter` 的 DFS 访问顺序与递归版不同，但“是否检测到环 / 清理哪个节点的接收器 / 每次调用至多提示一次”一致。
- P6 的 `HediffCompProperties_LightDamage` 字段按对象首次使用时读取（XML 常量），运行期若被调试工具热改 props 需重进游戏。
- 本补丁不替代上游修复；如果 ASEL 后续自行优化了这些路径，建议对比后逐模块退役。

## 目录

```
About/About.xml
LoadFolders.xml
1.7/Assemblies/MonolynPerfFix.dll
Source/MonolynPerfFix.csproj
Source/MonolynPerfFix.cs
Source/MonolynReflection.cs
Source/Reflect.cs
Source/Registries.cs
Source/Patches/P1StatCachePatch.cs
Source/Patches/P2MechProductionPatch.cs
Source/Patches/P3BaptismalAlertPatch.cs
Source/Patches/P4KinPatch.cs
Source/Patches/P5LightNetworkPatch.cs
Source/Patches/P6LightDamagePatch.cs
Validation/validate.ps1
Validation/Driver/*.cs
```
