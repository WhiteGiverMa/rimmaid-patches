# 艾蒂尔冻结空间 / Aidier Stasis Storage

RimWorld 1.7 独立 Harmony sidecar，版本 `1.0.1`，packageId `whitegiver.mtoewy.stasisstorage`。依赖 Harmony 与《边缘米莉拉养成：与你相连之人》（`FunnyFlandre.milira.theoneentwinedwithyou`），不修改工坊文件。

A standalone RimWorld 1.7 Harmony sidecar by WhiteGiverMa. It adds stasis storage to **Milira: The One Entwined with You** without changing the upstream mod.

## 使用 / Player guide

在原模组 **模组设置 → 存档与继承** 行，现有「继承艾蒂尔」「恢复艾蒂尔」旁新增「收起艾蒂尔」。没有底栏按钮或 Gizmo。

- **收起艾蒂尔**：二次确认后，将当前权威艾蒂尔从地图或安全的 `WorldPawns` 状态收进冻结空间。成长、需求、衰老、事件和 Pawn Tick 全部暂停。
- **恢复艾蒂尔**：复用原按钮。冻结状态下可放回**当前进入且存在安全落点的地图**，包括非玩家 Home 的临时/任务地图；世界地图或没有当前地图时禁灰并说明原因。
- 活体冻结恢复不运行死亡恢复：不清 Hediff、不把 Food/Rest/Joy/Comfort 重置到 80%、不添加复活心情。角色对象、健康状态和需求原样保留。
- 无存档、无登记、已收起、恢复事务中、死亡/销毁、商队中或不安全位置均有中英双语禁灰原因。重复收起与重复恢复均幂等。
- 普通死亡/走失恢复在冻结容器为空时完全沿用上游逻辑，不改变其基地要求、医疗或复活流程。

**卸载前必须先用「恢复艾蒂尔」把艾蒂尔放回地图并另存。** 不要在角色仍位于本补丁容器时移除程序集。卸载只删除运行时状态，不应代替这一步。

The original **Save and inheritance** row gains a third native-looking **Stow Aidier** button. There are no bottom-bar controls or gizmos. Stowing suspends growth, needs, aging, events and ticks. **Recover Aidier** is now an idempotent unified entry point: a living pawn in stasis returns unchanged to the current map when a safe cell exists, including temporary non-home maps. World-view recovery is disabled with a precise tooltip. Empty-container death/missing recovery is left entirely to upstream.

**Before uninstalling, recover Aidier onto a map and save again.** Do not remove the assembly while she is still in stasis.

## 架构 / Architecture

```text
Core/
  WorldComponent_IdealStasis     Authoritative world-loaded storage; Scribe_Deep; no Tick
  GameComponent_IdealStasis      Legacy-save migration shell only
  IdealStasisContainer           Current container selection + legacy migration
  IIdealStasisContainer          Small storage abstraction used during migration
  IdealStasisStorageService      Atomic stow/recover, validation, rollback, corpse handoff
  IdealStasisRecoveryCellFinder  Upstream home-map search + vanilla safe-cell cascade
  IIdealLifecycleAccess          The only upstream-internal adaptation surface
Patches/
  UpstreamLifecycleAccess        Reflection for internal upstream members
  IdealRecoveryLifecycleServicePatches  Frozen CanRecover/TryRecover prefixes; stock passthrough
  MTOEWYSettingsPatches          Structured settings IL injection and localized UI
MTOEWYStasisStorageMod          Explicit four-target Harmony registration, fail closed
```

`Core/` 不引用 Harmony，也不引用 Mod 壳。`WorldComponent_IdealStasis` 持有 `ThingOwner<Thing>`，提供 `World` 参数构造函数，构造及读档后均保证 `dontTickContents=true`；容器本身没有 `DoTick()` 调用，也绝不调用 `ClearAndDestroyContents`。`ThingOwner<Thing>` 同时支持活体 Pawn 与 Corpse。

**为什么 1.0.1 改用 WorldComponent：** 1.7 `Game.LoadGame()` 先执行 `ExposeSmallComponents()`，再创建并加载 World。GameComponent 中的 Pawn 因此会早于 `FactionManager / IdeoManager / WorldPawns` 反序列化：第三方 timetable 构造器读取 `Faction.OfPlayer` 会失败，依赖 `pawn.Faction.IsPlayer` 的条件引用也会在 LoadingVars 被跳过、CrossRefs 时缺失。`World.ExposeComponents()` 则先加载这些管理器，再加载 WorldComponent 列表，所以冻结 Pawn 被深存时 `Find.World`、`Faction.OfPlayer` 与 `pawn.Faction` 均已就绪。`IdealPawnLocator` 不扫描 WorldComponent，冻结态仍保持 `RecoveryUnavailable`。

旧 `GameComponent_IdealStasis` 不删除，只作迁移壳：`LoadedGame/FinalizeInit` 和访问 `IdealStasisContainer.Current` 时逐项 `TryTransferToContainer` 到 WorldComponent，并仅在旧数据的 `timetable == null` 时重建它。迁移后旧壳为空，新收起也只写 WorldComponent，之后保存/读档都走正确阶段。**首次读取旧档时，早期第三方异常可能已经发生，迁移无法撤销那些既有日志；它负责保留角色、修复 timetable 并让后续新存档案与读档干净。**

Version 1.0.1 uses **WorldComponent** because RimWorld 1.7 deserializes GameComponents before creating the World and its FactionManager. World components load after the faction, ideo and world-pawn managers, so pawn construction and faction-conditional references are valid. The old GameComponent remains only as a migration shell; stored things are transferred to WorldComponent and a missing legacy timetable is repaired. New stow operations never write pawn data to the GameComponent shell.

### 状态机对接 / Lifecycle integration

收起：校验身份、生命周期、商队与恢复事务 → `DeSpawn(Vanish)` 或 `WorldPawns.RemovePawn` → `TryAddOrTransfer` 到冻结容器 → `TryMarkRecoveryUnavailable` → 清理上游 RuntimeCache/hint 并取消 `MTOEWY.P4.MissingScan`。容器添加失败会回到原地图原格或原 WorldPawns 持有者；离线测试实际强制了这条回滚。

活体恢复：`GenSpawn.Spawn` 自动从 `holdingOwner` 单次移除，**不再手动 Remove**。上游 `IdealPawnSpawnSetupPatch → NotifyPawnAppeared` 将 `RecoveryUnavailable` 转回 `Active` 并重绑缓存；服务只在需要时调用同一公开通知作兜底，随后核验状态。Spawn 返回失败、Spawn 中途异常或无法重绑时归还冻结容器，不启动失踪扫描。

WorldPawns 收起失败时记录并恢复原 `ForcefullyKeptPawns` 语义，不会把普通世界角色误标为永久保留。设置确认回调重新读取当前 Game 的组件，不捕获旧存档引用。

尸体不会被误走活体直出：容器识别当前身份的 Corpse，先验证玩家 Home、VaultOwnership 和上游基地安全落点，再将其安全生成到当前地图并交回上游死亡恢复定位器。生成后必须建立 `RecoveryReadyOriginal`；真实 `TryRecover` 的 Postfix 还会在上游最终拒绝时把同一 Corpse 归还冻结容器。直接死 Pawn 异常对象会明确拒绝而不是丢失。恢复失败原因由上游确认回调的唯一消息点消费，**每次失败只弹一条精准 RejectInput**。

### 设置页 IL / Settings integration

Transpiler 只接受唯一结构化锚点：

1. 将原按钮算式 `(width - 12) / 2` 改为 `(width - 24) / 3`，保留两个 12px 间隔；宽行三个按钮为 `200×3 + 12×2 = 624px`。
2. 在真实 Release IL 的恢复按钮 `Rect..ctor` 后插入 `dup + DrawStoreButton`。上游该 Rect 留在求值栈上而非局部变量，因此不依赖反编译变量名。
3. 仅冻结活体将确认键换为本补丁的当前地图文案，其他状态保留 `MTOEWY_RecoveryConfirm`。

不增加控件行，不改 `settingsContentHeight`、`BeginScrollView` 或 `EndScrollView`。任何锚点缺失/不唯一都会拒绝安装并回滚本 sidecar 的补丁。

### 地图与安全格 / Map and cell selection

1.7 实源确认使用 `Find.CurrentMap != null && !WorldRendererUtility.WorldSelected`；`WorldRendered` 还包含背景世界，因此不单独作为禁灰条件。

先调用上游 `IdealSafeCellFinder.TryFindRecoveryCell`（其实现要求 `map.IsPlayerHome`），再以 `CellFinder.TryFindRandomCellNear`、全图随机搜索和一次性确定性遍历兜底。每个候选必须 `InBounds`、`Standable`、非危险/水域、活体温度安全且 `GenSpawn.CanSpawnAt(..., canWipeEdifices:false)`。另以 1.7 实签名 `GenSpawn.WouldWipeAnythingWith(cell, Rot4.South, thing.def, map, predicate)` 排除真实 wipe 冲突，杂草、污渍、电线及其他可共存物品不会被误拒或抹除。fallback 还拒绝迷雾格、近火和附近敌对目标；只有存在安全落点的当前地图才可恢复。

## 给上游作者的合入点 / Upstream integration guide

可几乎原样移走 `Core/`：

1. 将 `WorldComponent_IdealStasis` 纳入 `World.components` 保存，**不要把含 Pawn 的深存容器放在 GameComponent**；只有兼容旧档时才保留空的 GameComponent 迁移壳。
2. 用上游内部直接调用实现 `IIdealLifecycleAccess`：`HasOriginalRecoveryTransaction`、`ClearResolvedCurrentForMissingScan`、`RuntimeScheduler.Cancel(MissingScanTaskId)`；sidecar 的反射适配器可删除。
3. 在原 `CanRecover/TryRecover` 开头接入 `IdealStasisStorageService`，冻结容器为空时继续原方法。
4. 在原设置行直接排第三个按钮并调用同一服务，不再需要 UI Transpiler；上游也可直接读取 `HasStoredLivingCurrent` 选择冻结确认文案。
5. 沿用现有 `IdealPawnSpawnSetupPatch` 和 `IdealCorpseSpawnSetupPatch` 的状态恢复，不调用原死亡医疗/80% 需求恢复路径。

The core has no Harmony dependency. An upstream merge only needs direct implementations of the small lifecycle-access interface and ordinary calls from the two recovery methods and the settings row. The Harmony shell and reflection adapter can then be removed.

## 构建与验证 / Build and verification

Release：`net10.0`、`TreatWarningsAsErrors=true`，**0 warnings / 0 errors**。验证直接引用发布目录中的 DLL，使用真实：

- RimWorld `1.7.5014 rev1195`，`Assembly-CSharp.dll` SHA-256 `11D7C9FAF52BE22933DA840D906B1AF7B48F7EA574A886C045B1FB12BD366124`
- Harmony `0Harmony.dll` SHA-256 `7252FBE77BC96FCFB5E6AA446A4957F4547DE312D889046FE3EC7D15F7F0FCF5`
- 上游 v1.4.3.32，`MiliraTheOneEntwinedWithYou.dll` SHA-256 `DD7187792383270A11F47863403A90B204B3DD727061917784801E5195F87A4E`
- 本补丁 Release DLL SHA-256 `84A0686520FA190817C180BD06464A18BB0B1BC32B7F1C44D9F4F5161200C017`

**153 项真实 DLL RED/GREEN 检查全部通过，0 个非预期错误、0 个非预期警告。** 覆盖：RED 原 RecoveryUnavailable 不可恢复与原设置无按钮；`Game` 参数组件构造和完整组件集合 `Scribe_Collections.Look(..., LookMode.Deep, game)`；全部收起前置矩阵；地图与 WorldPawns 收起；缓存/扫描停止；重复操作；世界地图与非 Home 图恢复；Hediff/需求原值；原格与两种 ForcefullyKept 语义的 WorldPawns 回滚；无安全格、Spawn null、Spawn 中途异常；Home 图级联兜底；可共存草/导线不被抹除、真实 wipe 冲突、迷雾/近火/近敌过滤；空容器透传；Corpse 无 Home、无基地、无效所有权拒移出、上游接受及最终拒绝原子归还；Scribe 深存 round-trip；真实设置 IL、布局、Tooltip、确认闭包及单次精准失败提示；同一 Pawn XML 在 GameComponent 早期的 timetable/`OriginMap` 双失败 RED 与 WorldComponent 就绪后的零异常 GREEN；World 参数组件集合读档；旧壳迁移、timetable 修复、locator 不可见及迁移后恢复。

隔离驱动只绕开平台启动、渲染、完整地图和剧情子系统，方法 IL 不替换；为统一 Waylith 类型身份，仅内存中将上游 Unity 引用重定向到真实 `UnityStubs.dll`。日志与驱动位于本机 `%TEMP%\opencode\mtoewy-stasis-storage\`，不在游戏 Mods 目录。

**验证边界：** 未启动 RimWorld；未验证 Unity 像素呈现、真实寻路、完整游戏保存/加载或上游复活医疗工作。设置页验证的是实际方法 IL、布局参数与确认闭包，不是截图验收。请做一次游戏内浅测：启用后载入存档，打开原设置页收起再恢复艾蒂尔，确认按钮文案、落点、健康和需求。

## 维护与退役 / Maintenance

上游更新后重跑真实 DLL 验证，并复核两个恢复方法、`MTOEWYMod.DoSettingsWindowContents` 的 IL 锚点、确认回调 `<>c.<DoSettingsWindowContents>b__14_0` 的失败文案、内部恢复事务/清缓存/VaultOwnership 接口，以及 `IdealSafeCellFinder` 是否仍要求 Home 图。接口失配会记录 `[whitegiver.mtoewy.stasisstorage]` 并拒绝安装，不会悄悄部分生效。若上游原生提供等价冻结存储与当前地图恢复，先恢复所有冻结角色再退役本 sidecar。
