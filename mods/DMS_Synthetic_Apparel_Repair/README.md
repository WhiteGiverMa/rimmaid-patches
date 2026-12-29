# DMS Synthetic Apparel Repair：机兵装备维修兼容

让 DMS 系列可穿装备的机兵在维修时同时修复磨损的 apparel/武器；不做维修时不影响原版行为。

## 2026-12-29 / MTOEWY 1.4.6.3 混淆类导致原版驱动失效

- 触发源：工坊 `3814027507`《边缘米莉拉养成：与你相连之人》（`FunnyFlandre.milira.theoneentwinedwithyou`）v1.4.6.3（2026-12-29 更新）对内部补丁类启用名称混淆，原 `MiliraTheOneEntwinedWithYou.Careers.IdealMechPatches` 被重命名为混淆名（如 `MiliraTheOneEntwinedWithYou.Careers.pE61D9227E9E4E1F4C6C0`），但其 `RepairTickCall` transpiler 仍会把 `JobDriver_RepairMech.<MakeNewToils>b__10_2` 里的 `MechRepairUtility.RepairTick(Pawn)` 替换为静态包装方法 `RepairOneTick(Pawn, JobDriver_RepairMech)`。
- 症状：
  1. 本补丁原先按硬编码类名 `MiliraTheOneEntwinedWithYou.Careers.IdealMechPatches` 查找 `RepairOneTick`，升级后解析返回 `null`，`TranspileVanillaRepairTransaction` 找不到匹配调用点，启动出现红字 `[DMS Synthetic Apparel Repair] Vanilla repair callback changed. Gear repair was disabled for the Vanilla repair driver only...`，停用原版维修驱动的装备维修。
  2. 同时 `dmsLegionRepairTransactionAvailable` 与 `miliraRepairTransactionAvailable` 初始为 `true`，导致 `AnyGearRepairTransactionAvailable` 保持为真，`MechRepairUtility.CanRepair` 仍因机兵装备受损返回 `true`；殖民者以原版 `JobDriver_RepairMech` 维修可穿装备机兵（如 Lady / Maiden 等）时，既不回复装备耐久又无法触发结束条件，表现为「一直持续维修但装备耐久不涨」。
- 修复：
  1. 移除对 MTOEWY 补丁类名的硬编码依赖。`TranspileVanillaRepairTransaction` 在未直接找到 `MechRepairUtility.RepairTick(Pawn)` 时，改用结构化特征 `IsVerifiedRepairTickWrapper` 识别调用点：匹配静态无返回值方法、签名为 `(Pawn)` 或 `(Pawn, JobDriver_RepairMech)`（或基类）、且通过 IL 扫描（`CallsRepairTick`）验证其方法体内实际调用 `MechRepairUtility.RepairTick`。命中后在原版能耗事务前插入 `TryRunVanillaGearRepairOnly`，保留上游包装调用不变；未通过验证仍按 fail-closed 停用。
  2. 原版维修回调解析新增结构回退（`FindVanillaRepairTickAction`）：优先匹配 `<MakeNewToils>b__10_2`，若未来版本重编号则回退扫描 `JobDriver_RepairMech` 内调用 `RepairTick` 的 `<MakeNewToils>b__*` `void(int)` 回调。
  3. 修正可选驱动标志初始值：`dmsLegionRepairTransactionAvailable` 与 `miliraRepairTransactionAvailable` 默认为 `false`，仅在对应上游驱动类型实际存在且注册转译器时置为 `true`。
- 离线验证（真实 RimWorld 1.7.5041.1065 `Assembly-CSharp.dll` + 真实 MTOEWY 1.4.6.3 `MiliraTheOneEntwinedWithYou.dll` + 真实 1.7 `DMS_Legion.dll` + 真实 1.7 `Milira.dll`，隔离进程）：
  - 原版干净 IL（54 条指令）：插入 `TryRunVanillaGearTransaction` 事务守卫（58 条），`vanillaRepairTransactionAvailable=true`。
  - 经真实 MTOEWY 1.4.6.3 `pE61D9227E9E4E1F4C6C0.RepairTickCall` 转译后（55 条指令）：`IsVerifiedRepairTickWrapper` 命中 `RepairOneTick`，在能量事务前插入 `TryRunVanillaGearRepairOnly`（57 条，顺序 `11 < 15 < 29`），保留 `RepairOneTick` 调用，`vanillaRepairTransactionAvailable=true`。
  - 负例验证：将 `RepairTick` 替换为不调用 `MechRepairUtility.RepairTick` 的无关静态方法，`IsVerifiedRepairTickWrapper` 拒绝匹配。
  - DMS Legion `<MakeNewToils>b__4_3`（58 条）与 Milira `<MakeNewToils>b__20_2`（133 条）转译器均正常插入事务守卫。
- 发布 SHA256：`63F0D191F1E317E37031F65CDA3ED78B44FF60F91CBBCEF1E1262847DBC91C6B`（`Assemblies/DmsSyntheticApparelRepair.dll`）。

## 2026-12-01 / 边缘米莉拉养成（MTOEWY）转译冲突

- 触发源：工坊 `3814027507`《边缘米莉拉养成：与你相连之人》（`FunnyFlandre.milira.theoneentwinedwithyou`）1.4.0 于 2026-11-30 22:20 更新后，在 `MiliraTheOneEntwinedWithYou.Careers.IdealMechPatches` 中对 `JobDriver_RepairMech.<MakeNewToils>b__10_2` 注册 transpiler，把 `MechRepairUtility.RepairTick(Pawn)` 调用替换为 `IdealMechPatches.RepairOneTick(Pawn, JobDriver_RepairMech)`，用于养成进度跟踪。
- 症状：本补丁在原版驱动器中找不到 `RepairTick(Pawn)` 调用点，按 fail-closed 只停用原版驱动器的装备维修，启动出现红字：`[DMS Synthetic Apparel Repair] Vanilla repair transaction changed. Gear repair was disabled for the Vanilla repair driver only...`。Legion / Milira 驱动器不受影响，这是故障隔离按设计生效，不是补丁整体失效。
- 修复：`TranspileVanillaRepairTransaction` 现在同时识别 `RepairTick(Pawn)` 与 MTOEWY 的 `RepairOneTick(Pawn, JobDriver_RepairMech)`。
  - 未安装 MTOEWY：保持原逻辑，在原始扣能与 `RepairTick` 前插入完整事务守卫。
  - 安装 MTOEWY：在原始扣能前插入 `TryRunVanillaGearRepairOnly`，只结算装备耐久与装备能耗，不分支、不跳过 MTOEWY 的 `RepairOneTick`；本体维修与养成跟踪仍由 MTOEWY 原样执行。
- 顺带把 `Harmony.PatchAll()` 改为 `Harmony.PatchAll(typeof(Patches).Assembly)`，适配 Harmony mod 3.0.4.0 的 obsolete 报错（`TreatWarningsAsErrors` 下会直接编译失败）。
- 离线验证（真实 1.7.5021 `Assembly-CSharp.dll` + 真实 `MiliraTheOneEntwinedWithYou.dll` 1.4.0，隔离进程）：
  - 原版 IL 54 条指令，`RepairTick` 在 26；本补丁插入完整事务守卫，`vanillaRepairTransactionAvailable=true`。
  - 经真实 MTOEWY transpiler 后 IL 55 条指令，`RepairOneTick` 在 27；本补丁插入 `TryRunVanillaGearRepairOnly` 前缀，位于原能量事务前，`RepairOneTick` 调用保留，`vanillaRepairTransactionAvailable=true`。
- 发布 SHA256：`6171F6B3B98B56FCA54846DDCBBCA654C0EA0B52CCD85905B391577644DD36A9`（`Assemblies/DmsSyntheticApparelRepair.dll`）。
- 部署：已原子替换到 `A:\SteamLibrary\steamapps\common\RimWorld\Mods\DMS_Synthetic_Apparel_Repair\Assemblies\DmsSyntheticApparelRepair.dll`，旧 DLL `BA1D44EF...` 备份在 `A:\RimWorldBackups\dms-apparel-repair-mtoewy-20261201\`；未改 `ModsConfig.xml`、工坊或存档。小若已于 2026-12-01 13:14:48 重启（PID 18704），新日志 13:15:40 的 `DMS Legion Commander Perf Fix` 行后不再出现该红字，启动烟测通过；游戏内装备维修功能浅测待确认。

## 2026-11-05 / 1.7 更新

- 目标框架改为 `net10.0`，直接引用本地 1.7 `Assembly-CSharp.dll`、`UnityStubs.dll` 和 1.7 `0Harmony.dll`。Release 构建 0 warnings / 0 errors，LSP 无诊断。
- 删除 `Patches/DMS_Synthetic_Repairable.xml`：`DMS_Mech_Maiden/Armiman/BigSister/Lady` 经 `BaseAutomatroidHumanRace → BaseMechanoid` 已继承 1 个 `CompProperties_MechRepairable`，旧 XPath 补丁会再叠 1 个（同 def 两个同类型 comp）。
- 运行时由 `Patches.EnsureSyntheticRepairableComps()` 统一保证“恰好 1 个”：`>1` 去重；`0` 时新增并仅对新实例调用 `compProps.ResolveReferences(def)`（不重跑 `ThingDef.ResolveReferences()`）。后者覆盖 `DMS_Mech_Frogman`：其基类 `DMS_ArtificialOrganismBase` 使用 `<comps Inherit="False">`，因此不会继承原版 `BaseMechanoid` 的维修 comp。
- 合格机兵（`IsSynthetic`）扩展为与 `DMSHumanlikeMechUntainted` 对齐：`PackageIdPlayerFacing` 属于 `aoba.deadmanswitch.synthetic` / `aoba.deadmanswitch.core` / `srxf.deadmanswitch.legion`，`race.IsMechanoid`，且满足其一：
  - `SyntheticDefNames`：`DMS_Mech_Maiden`、`DMS_Mech_Armiman`、`DMS_Mech_BigSister`、`DMS_Mech_Lady`、`DMSL_Mech_Terra`、`DMS_Mech_Frogman`；
  - `def.comps` 命中 `Fortified.CompMechApparel` / `DMS_Legion.CompTerraBodyType`（同时按 `compClass` 与 `CompProperties` 类型判断），运行时再兜底检查 `pawn.AllComps`。
- DMS Legion 1.7 维修回调为 `JobDriver_MechRepairMech.<MakeNewToils>b__4_3`（`void(int)`，实际调用单参 `MechRepairUtility.RepairTick(Pawn)`）：优先按此名匹配，回退 `<MakeNewToils>b__3_2`（1.6），最后按 IL 结构在整个驱动类型中寻找 `void(int)`、名字以 `<MakeNewToils>b__` 开头且调用 `RepairTick` 的方法。
- 故障隔离：原单一全局闸门 `gearRepairTransactionsAvailable` 拆为 `vanillaRepairTransactionAvailable` / `dmsLegionRepairTransactionAvailable` / `miliraRepairTransactionAvailable`。可选驱动（Legion、Milira）解析或转译失败时只停用该驱动的装备维修并单独 `Log.Error`，不再连带停用 vanilla/其他可用驱动；`HasDamagedGear`、`TryCreateGearRepairPlan` 只要 `AnyGearRepairTransactionAvailable` 为真就继续工作，各 `TryRun...GearTransaction` 各自检查本驱动标志。

历史：2026-10-13 因 Legion 回调由双参 `RepairTick(Pawn,int)` 改为单参调用而全局停用装备维修，当时按实际 IL 分流修复；1.7 的 Legion 2.0.1 再次重建，回调从 `b__3_2` 改名为 `b__4_3`，本次据此重新对齐。

## 离线验证（隔离进程，2026-11-05）

验证工程：`C:\Users\A1337\AppData\Local\Temp\opencode\dms-apparel-repair-17-20261105\harness`。使用真实 1.7 `Assembly-CSharp.dll`、`DMS_Legion.dll`、`Milira.dll`、`Fortified.dll` 和安装的 DMS race XML。仅对引擎程序集做最小桩化（清空 `ModsConfig`/`BaseContent`/`StatDefOf` 静态构造、固定 `MaxHitPoints=100` 与 `GetStatValue=1`），并把 1.6 Milira 的 `UnityEngine.*` 引用重定向到 `UnityStubs`；补丁逻辑本身不改。

- RED：旧部署 DLL（SHA256 `2E256B2F9D50FBCE7080CF2D9C829FD15ADAA59C826EFEBA855ED78F85F39093`）在 1.7 Legion 上找不到 `<MakeNewToils>b__3_2`，全局闸门翻为 `false`，Legion 回调 0 个 transpiler。
- GREEN（原版 Legion）：vanilla `<MakeNewToils>b__10_2`、Legion `<MakeNewToils>b__4_3`、Milira `<MakeNewToils>b__20_2` 各注册 1 个 transpiler；把真实 IL 交给 transpiler 后各插入恰好 1 个事务守卫。
- GREEN（结构回退）：把 Legion 回调改名为 `<MakeNewToils>b__4_9` 后，仍按 IL 结构命中并插入 1 个守卫。
- GREEN（隔离）：把 Legion 回调改成空 `ret` 且改名后，`dmsLegionRepairTransactionAvailable=false`，vanilla / Milira / `AnyGearRepairTransactionAvailable` 仍为 `true`。
- `IsSynthetic` 识别 Maiden、Armiman、BigSister、Lady、Terra、Frogman，并拒绝非 DMS 包、非机械体、无穿衣机制 comp 的未知机兵。
- `EnsureSyntheticRepairableComps` 对 6 个机兵 def 都留下恰好 1 个 `CompProperties_MechRepairable`（含重复去重与 Frogman 新增），且新增时不会重跑已有 comp 的 `ResolveReferences`。
- 真实 XML 继承链：Maiden/Armiman/BigSister/Lady/Terra 各继承 1 个、Frogman 0 个；6 个 def 都没有自行声明 `CompProperties_MechRepairable`。

未验证：游戏内实际装备耐久恢复、能量扣除、读档与旧 1.6 双参 Legion 分支。验证只覆盖注册、守卫插入与检测/补 comp 逻辑，不等同于实机验收。

## 发布与退役

- 触发依赖：
  - RimWorld 1.7（`JobDriver_RepairMech` 与 `MechRepairUtility`）；
  - 可选上游 `aoba.deadmanswitch.synthetic` / `aoba.deadmanswitch.core` / `aoba.framework`（`Fortified.CompMechApparel`）；
  - 可选联动维修驱动与转译器：`srxf.deadmanswitch.legion`（`JobDriver_MechRepairMech`）、`ancot.milirarace`（`JobDriver_MilianRepair`）、`funnyflandre.milira.theoneentwinedwithyou`（对原版 `RepairTick` 的包装转译）。
- 发布 SHA256：`63F0D191F1E317E37031F65CDA3ED78B44FF60F91CBBCEF1E1262847DBC91C6B`（`Assemblies/DmsSyntheticApparelRepair.dll`，2026-12-29 MTOEWY 混淆结构匹配版）。上一版 `6171F6B3B98B56FCA54846DDCBBCA654C0EA0B52CCD85905B391577644DD36A9`（2026-12-01）。
- 失效与维护信号：
  - 启动日志出现 `[DMS Synthetic Apparel Repair] ... Gear repair was disabled for the <Driver> repair driver only` 时，说明对应驱动的回调签名、能耗事务 IL 或上游包装结构已变，需反编译重新核对，不要通过放宽校验或吞异常来消除报错。
- 退役信号：
  - 若上游（DMS Synthetic / DMS Core / Fortified / DMS Legion）原生支持可穿装备机兵的服装与武器耐久维修，即可评估退役本补丁。

浅测建议：正常重启读档，确认无 “repair transaction changed” 红字；让维修者维修一名装备受损的 Maiden/Lady/Terra/Frogman，观察耐久与能量变化；再分别只保留 Legion、只保留 Milira 的场景验证隔离。
