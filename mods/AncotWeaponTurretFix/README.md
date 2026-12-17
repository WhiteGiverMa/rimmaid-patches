# Ancot 充能武器炮塔兼容修复（RimWorld 1.7）

独立 Harmony sidecar。让 **Ancot Library** 的充能/能量武器（米莉拉 `Milian_ParticleSMG`、`Milian_ParticleDiffusionBlaster` 等）装在**非 Pawn 射手**——`WeaponStation.Building_WeaponStation`、`RimWorld.Building_TurretGun` 及其子类——上时正常工作。

不修改工坊 DLL、不修改游戏目录、不要求存档迁移。禁用本补丁并重启即完全回退。

- packageId：`whitegiver.ancot.weaponturretfix`
- 依赖：Harmony（`brrainz.harmony`）、Ancot Library（`Ancot.AncotLibrary`，工坊 2988801276）
- loadAfter：`brrainz.harmony`、`Ancot.AncotLibrary`、`Vortex.WeaponStation`
- 零编译期依赖：只引用 `Assembly-CSharp.dll`、`UnityStubs.dll`、`0Harmony.dll`；Ancot 类型全部按名字解析、契约校验后再打补丁。

## 现象

把 Ancot 充能武器装进武器基站（或任意炮塔）后：

1. 开火时刷 `NullReferenceException`，栈顶为 `AncotLibrary.CompWeaponCharge.Notify_AISwitchSecondVerb()`。
2. 红字之后炮塔**永不结束连射**：每一轮 burst 都射出一发、再抛一次异常，`burstShotsLeft` / `state` / 冷却全部停留在开火态，表现为持续开火、显式冷却永远是 0。
3. 切换射击模式（第二 verb）时刷 `AncotLibrary.CompRangeWeaponVerbSwitch.Notify_VerbSwitch` 或 `CompSustainedShoot.VerbReset` 的 `NullReferenceException`。
4. 充能耗尽后，炮塔里的武器**永不回能**，只能拆下重装。

## 根因

反编译参考（`AncotLibrary.dll` 2026-11-29 构建）中的四处非 Pawn 假设：

| 位置                                   | 代码                                                                                                           | 后果                                                                                              |
| -------------------------------------- | -------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------- |
| `CompWeaponCharge.cs:238-251`          | `if (Props.ai_SwitchSecondVerbOnlyIfChargeNotEmpty && compVerbSwitch != null && !CasterPawn.Faction.IsPlayer)` | 炮塔 caster 是 Building，`CasterPawn`（`Verb.caster as Pawn`）为 null → NRE                       |
| `CompRangeWeaponVerbSwitch.cs:128-151` | `Pawn_EquipmentTracker val = parent.ParentHolder as ...; if (val.pawn != null)`                                | 武器不在 Pawn 装备栏（基站里 `ParentHolder == null`）→ `val == null` → NRE                        |
| `AncotLibrary.full.cs:47040-47047`     | `Verb.Reset(); Verb.CasterPawn.stances.CancelBusyStanceSoft();`                                                | 非 Pawn 射手 → `CasterPawn` null → NRE                                                            |
| `CompWeaponCharge.cs:136-180`          | `CompTick()` 只在 `parent` 自己 tick 时推进                                                                    | 装进炮塔的武器是**未 Spawn** 状态，炮塔只 `verbTracker.VerbsTick()`，该 comp 永不 tick → 充能冻结 |

**P0 机制（无限连发 + 丢冷却）**：`Verse.Verb.Reset()`（`Verb.cs:576-586`）会把 `castCompleteCallback` 清成 `null`。炮塔靠 `UpdateGunVerbs()`/`SetGunVerbs()`（`Building_TurretGun.cs:690-699`、`Building_WeaponStation.cs:298-305`）把每个 verb 的 `castCompleteCallback` 设为 `BurstComplete`，而 `BurstComplete()`（`Building_TurretGun.cs:471-474`）负责设置 `burstCooldownTicksLeft`。

Ancot 在炮塔运行期会在五处调用 `Verb.Reset()`：`CompWeaponCharge.ForceStopBurst()`、`CompWeaponCharge.Empty()`、`EquipmentUtility.VerbRefresh(CompEquippable)`、`CompRangeWeaponVerbSwitch.Notify_VerbSwitch(bool)`、`CompSustainedShoot.VerbReset()`。任意一次调用都会把炮塔回调**永久**抹掉。

`ForceStopBurst()` 更糟：它是在 `Verb.TryCastNextBurstShot()`（`Verb.cs:452-541`）内部、经 `Verb_ChargeShoot.TryCastShot() → UsedOnce()` 被调用的。`Reset()` 把 `burstShotsLeft` 归零后，`TryCastNextBurstShot` 继续执行 `burstShotsLeft--`（变成 -1）→ `state = Idle` → `if (castCompleteCallback != null) castCompleteCallback();`。回调已被抹成 null，这一轮 burst 正常收尾但**冷却没有设置**，炮塔立即再次开火。

## 修复

七处目标，全部显式解析 + 形状校验后打补丁；任何一处签名漂移只跳过它自己，绝不抛到 mod 加载流程里。

1. **`CompWeaponCharge.Notify_AISwitchSecondVerb` — Prefix。**
   `Verb?.caster` 不是 `Pawn`、或 `Pawn.Faction == null` → 跳过（`return false`）；否则放行原方法。
   玩家炮塔与敌方炮塔都不再被 AI 自动切模式；有阵营的 Pawn（含敌方 Pawn）行为与上游完全一致。
2. **`CompRangeWeaponVerbSwitch.Notify_VerbSwitch(bool)` — Prefix。**
   `ParentHolder is Pawn_EquipmentTracker` → 放行原方法（Pawn 装备路径零改动）。其余持有者（基站里为 `null`）→ 复刻切换流程（`Verb.Reset()` → `switched` → `verbProps` → `VerbRefresh()`），跳过 `val.pawn.jobs.StopAll`，并在两次 `Reset()` 后恢复 `castCompleteCallback`。
3. **`CompSustainedShoot.VerbReset` — Prefix。**
   `Verb == null` 或 primary verb 不是 `Verb_ShootSustained` → 只做字段重置（`cachedBurstShotsLeft = 0; isActive = false; idelTicks = 0;`）。非 Pawn 射手 / `stances == null` → 保留回调地 `Verb.Reset()` + 同样字段重置。真实 Pawn → 放行原方法。
4. **保护 `castCompleteCallback` 不被 Ancot 的 `Verb.Reset()` 抹掉。**
   `CompWeaponCharge.ForceStopBurst`、`CompWeaponCharge.Empty`、`EquipmentUtility.VerbRefresh(CompEquippable)` 各挂 Prefix + Finalizer：仅当 `verb != null && !verb.CasterIsPawn && verb.castCompleteCallback != null` 时记录，执行后若已变 null 就恢复。
   `ForceStopBurst` 这一条正好补上 `TryCastNextBurstShot` 的收尾链：恢复后紧随其后的 `if (castCompleteCallback != null) castCompleteCallback();` 会**自然调用一次** `BurstComplete()`，炮塔进入冷却，不会重复调用。
5. **`Building_TurretGun.Tick` — Postfix，为炮塔里的未 Spawn 武器补 tick。**
   仅当炮塔 `!Destroyed && Spawned` 且 `gun` 是 `ThingWithComps`、`!Destroyed && !Spawned` 时，取缓存的 `CompWeaponCharge` 并调用它的 `CompTick()`。
   缓存用 `ConditionalWeakTable<Thing, Entry>` 按 gun 实例保存（普通枪首次解析后存 `null` 哨兵，后续零 `GetComp` 扫描、零 GC 分配）。**只** tick 这一个 comp：`CompSustainedShoot.CompTick()` 强假设 `Pawn.CurJob` 非空，绝不能对炮塔调用。
   于是 `CompTick` → `Reset()` → `CompRangeWeaponVerbSwitch_EnergyPassive.Notify_SwitchPassive()` → `VerbRefresh()` → `CompSustainedShoot.VerbReset()` 这条链也被第 3/4 组补丁完整护住。

## 契约校验 / Fail-Closed

- `Apply()` / `Unapply()` 为 public static，离线驱动可直接调用；`IsApplied` 可查询。
- 每个目标都用 `AccessTools.Method(owner, name, parameterTypes)` 显式解析，并校验：`DeclaringType` 精确匹配、静态性、返回 `void`；`EquipmentUtility.VerbRefresh` 还要求唯一参数名为 `comp`。
- 需要的公开成员（`switched`、`verbProps`、`cachedBurstShotsLeft`、`isActive`、`idelTicks`、`VerbRefresh`）缺失时，只跳过依赖它的那一组补丁并 `Log.Warning`。
- 不使用 `Harmony.PatchAll()`（3.0.4.0 已标 obsolete）。`Apply()` 外层 try/catch，启动永不因本补丁崩溃。
- 一个目标都没找到时打印 `sidecar is inactive` 警告，明确表示上游可能改名或未安装。

## 离线验证（真实 DLL）

`Validation/Driver` 加载**真实** `Assembly-CSharp.dll`、`UnityStubs.dll`、`0Harmony.dll`、`AncotLibrary.dll`、`WeaponStation.dll` 与构建出的 `1.7/Assemblies/AncotWeaponTurretFix.dll`，在同一进程内先跑 RED（未打补丁基线）再 `Apply()` 跑 GREEN。共 54 项断言，全部通过。

```
dotnet build Source/AncotWeaponTurretFix.csproj -c Release
dotnet build Validation/Driver/Driver.csproj -c Release
dotnet Validation/Driver/bin/Release/net10.0/Driver.dll
# 或一次跑完构建 + 一致性校验 + 驱动：
pwsh -File Validation/validate.ps1
```

RED（上游确实有问题）：

- `CompWeaponCharge.Notify_AISwitchSecondVerb` 在 `Building_WeaponStation` caster 上抛 `NullReferenceException`。
- `CompWeaponCharge.ForceStopBurst` 确实把炮塔 `castCompleteCallback` 清成 `null`。
- `CompRangeWeaponVerbSwitch.Notify_VerbSwitch(true)` 在 `ParentHolder == null` 时抛 `NullReferenceException`。
- `CompSustainedShoot.VerbReset` 在非 Pawn caster 上抛 `NullReferenceException`。
- 真实 `Verb.TryCastNextBurstShot()`（用可注入的 probe verb 触发 `ForceStopBurst`）走完后 `BurstComplete` 回调次数为 **0**——即上游丢冷却。

GREEN（补丁后）：

- 上述 5 个场景全部零异常；`TryCastNextBurstShot` 现在恰好调用 **1 次** `BurstComplete`（不重复、不丢失）。
- AI 切换矩阵：非 Pawn caster 跳过、无阵营 Pawn 跳过、**有阵营敌对 Pawn 仍正常切换**、玩家 Pawn 不切换；`Pawn_EquipmentTracker` 持有者仍走上游原方法。
- `ForceStopBurst`、`Empty`（`resetVerbOnEmpty=true`）、`EquipmentUtility.VerbRefresh`、`Notify_VerbSwitch`、`CompSustainedShoot.VerbReset` 执行后 `castCompleteCallback` 全部保留；`Notify_VerbSwitch` 仍正确套用第二套 `verbProps`；`CompSustainedShoot` 字段仍按上游语义清零。
- Pawn 武器行为不变：`VerbRefresh` / `VerbReset` 在 `CasterIsPawn == true` 时**仍然**清空回调。
- `Building_TurretGun.Tick` Postfix：充能倒计时与充能值都会推进；`Reset → Notify_SwitchPassive → VerbRefresh → VerbReset` 整链零异常、回调完好、被动模式切到充能套件、`cachedBurstShotsLeft/isActive` 归零；已 Spawn 的武器与没有 `CompWeaponCharge` 的普通武器不会被重复 tick 或报错；未 Spawn 的炮塔不做任何事。
- 契约漂移探测：不存在的声明类型/方法返回 `null` 且不抛异常；`Unapply()` 后补丁被移除，`Apply()` 可重装。

## 上游基线

| 文件                                                              | 日期                | SHA-256                                                            |
| ----------------------------------------------------------------- | ------------------- | ------------------------------------------------------------------ |
| `2988801276/1.7/Assemblies/AncotLibrary.dll`                      | 2026-11-29 11:10:04 | `CA43A1E5D1417667189CC00B15C90787939CC531AA777CCE486BC9531783D4AA` |
| `3807251471/Assemblies/WeaponStation.dll`（Weapon Station 1.4.3） | 2026-10-14          | `99FBD0994163BA72AD744B1EF7FFD99D2679BDE6489D2B82B8A268AD0F2C3924` |
| `Assembly-CSharp.dll`（RimWorld 1.7）                             | —                   | `2CB3C7A43D312F988864D2E8FC17A4E998764BF5FABC67D4C30C8A894C0D9CD9` |

构建产物：`1.7/Assemblies/AncotWeaponTurretFix.dll`，SHA-256 `C42CCBC869C2FFE136421FFAE8A06556BBDE7A83C60AB25453049D767CEF5F85`（`Source/bin`、`Validation/Driver/bin` 中的副本与仓库 DLL 完全一致，逐字节比较通过）。程序集引用只有 `Assembly-CSharp`、`0Harmony` 与 `System.*`，没有 `AncotLibrary` / `WeaponStation`。

## 构建、部署、退役

```
dotnet build Source/AncotWeaponTurretFix.csproj -c Release
```

可覆盖 `GameRoot`、`HarmonyPath`。安装包只需 `About`、`LoadFolders.xml`、`1.7/Assemblies`。

**退役与失效监测**

- 上游把三处 null 解引用自己修好、或改成显式支持非 Pawn 射手后：禁用本补丁即可，无需回退存档。
- 上游把 `Notify_AISwitchSecondVerb` / `Notify_VerbSwitch` / `VerbReset` / `VerbReset` 相关方法改名或改签名：`Player.log` 会出现 `[Ancot Weapon Turret Fix] ... skipped: ...`，此时重新核对契约；其余补丁仍会被独立装上。
- 上游把 `castCompleteCallback` 的语义从 `Verb.Reset()` 中拆掉、或炮塔不再依赖该回调：本补丁的 Finalizer 不再有实际作用，可直接退役。
- 装了本补丁后仍看到来自 `AncotLibrary` 的 `NullReferenceException`：说明契约漂移且该处未被覆盖，按日志里的 `skipped` 行定位。
- `Building_TurretGun.Tick` 在 1.7 后续版本被重构（不再 override）时，第 5 组补丁会自动跳过并记警告，其余仍生效。

## 给作者的反馈草稿

> 你好，1.7 下把 Ancot 的充能武器装到炮塔/武器基站上会出问题：
>
> 1. `CompWeaponCharge.Notify_AISwitchSecondVerb()` 直接读 `CasterPawn.Faction.IsPlayer`，非 Pawn caster（炮塔/基站）时 `CasterPawn` 是 null，开火即 NRE；而且这个 NRE 发生在 `Verb.TryCastNextBurstShot()` 里，会让 burst 永远收不了尾，炮塔无限连发。
> 2. `CompRangeWeaponVerbSwitch.Notify_VerbSwitch()` 把 `parent.ParentHolder as Pawn_EquipmentTracker` 后直接 `val.pawn`，基站里 `ParentHolder` 是 null，切模式 NRE。
> 3. `CompSustainedShoot.VerbReset()` 里的 `CasterPawn.stances` 同样假设了 Pawn 射手。
> 4. 更关键的是 `Verb.Reset()` 会清空 `castCompleteCallback`，而炮塔靠它设置 `burstCooldownTicksLeft`；`ForceStopBurst`/`Empty`/`VerbRefresh`/`Notify_VerbSwitch`/`VerbReset` 任意一次在炮塔上执行，炮塔就永久失去冷却。
> 5. 装进炮塔的武器是未 Spawn 状态，`Building_TurretGun.Tick` 只 tick `verbTracker`，所以 `CompWeaponCharge` 永不回能。
>
> 建议：这几处都先判 `Verb.CasterPawn != null`（或 `CasterIsPawn`）；调用 `Verb.Reset()` 前保存 `castCompleteCallback` 并在之后恢复（对炮塔尤其重要）；给非 Pawn 射手的充能 comp 提供一个由炮塔驱动的 tick 入口（或允许在 `CompTickInterval` 中处理未 Spawn 的父对象）。感谢维护。
