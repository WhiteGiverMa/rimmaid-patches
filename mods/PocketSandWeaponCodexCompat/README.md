# Pocket Sand × 墨诺灵武库圣典

RimWorld 1.7 独立 Harmony sidecar，版本 1.0.0，package ID `whitegiver.pocketsand.weaponcodexcompat`。需要 Harmony、Pocket Sand 和墨诺灵。可同时启用 `whitegiver.pocketsand.equipreservationfix`；本补丁排在它之后加载，但不依赖它。

## 怎么用

- Pocket Sand 的武器栏会显示**当前穿着**的所有带 `ASEL.CompWeaponCodexStorage` 的装备中的武器，包括白色提灯及其变体、武库圣典本体；不限定物品 def，也不只取第一件。容量读取各装备的实际设置。
- 同型号只显示一个图标。单选时手持武器优先，保留原高亮；点正在手里的同型号图标不会改拿更贵的同款。否则，背包与提灯中选 `MarketValue` 最高的一把，同价则优先背包，再按现有容器顺序。多选以每个小人的背包和提灯分别选最高价值者；Pocket Sand 原本允许在群体丢弃时以手持武器补位的路径仍然保留。绑定给其他小人的生物编码武器不作为候选。
- **从提灯切出**：先腾出目标所占的一格，再把原手持武器存入这件提灯，所以满载也可以互换。Dogma 刻印武器或仍无空位时，原武器先进背包，放不下再落地。可堆叠武器沿用一次装备一把；如果原堆还占用该格，就没有腾出新格。
- **A2 自动回存**：切出的武器只记录这次装备的持有者与原提灯。用 Pocket Sand 切到背包、地面、装备架的武器或点徒手时，优先放回仍穿着、且有空位的原提灯，不改投别的提灯。譬如 `[A, C]` 满灯，切出 A 后可正常存入 B；再切到背包里的 D 时，灯仍是 `[C, B]`，A 回背包，不挤出 B。离手或原灯脱下即清除关联，存读档保留有效记录。
- **右键丢弃**：提灯内武器直接放到小人附近，不设为禁止；无可用位置会留在原灯，不会吞掉。手持及背包武器沿用 Pocket Sand 的原丢弃规则。
- 通过 ASEL 原版武库圣典技能菜单切出的武器也记来源；这只观察成功装备，没有改原版菜单的交换顺序。因此原菜单仍可能在满灯时把原手持武器丢到地上。为避免依赖绘制闭包，武器栏不另加提灯来源 tooltip。

## 构建与维护

从 `Source/` 执行 `dotnet build -c Release`。可用 `-p:GameRoot=...` 和 `-p:HarmonyPath=...` 覆盖默认安装路径。生产代码仅引用游戏的 `Assembly-CSharp.dll`、`UnityStubs.dll` 和 `0Harmony.dll`；`PocketSand.dll`、`ASEL.dll` 只在运行时绑定。发布产物为 `1.7/Assemblies/PocketSandWeaponCodexCompat.dll`。

| 上游基线    | 文件路径                                                                                     | 本地修改时间（UTC+08:00） | SHA-256                                                            |
| ----------- | -------------------------------------------------------------------------------------------- | ------------------------- | ------------------------------------------------------------------ |
| Pocket Sand | `A:\SteamLibrary\steamapps\workshop\content\294100\2226330302\1.6\Assemblies\PocketSand.dll` | 2026-02-05 22:05:43       | `4f0c8f663cb206f7ec81c282d5b689d9c244d734ef35ecc494f41cca73ec41cc` |
| ASEL        | `A:\SteamLibrary\steamapps\workshop\content\294100\3742031864\1.7\Assemblies\ASEL.dll`       | 2026-11-23 19:36:42       | `b0f7354d7c5d9745c25aea804c08a1840a9d0f9ac27f54c45b43766a058998b5` |

换装、丢弃只接管原任务的最后一步，不替换 `MakeNewToils`、`Notify_Starting` 或 `TryMakePreToilReservations`，保留走路、重量检查、换装等待，以及已有 sidecar 对地面武器/装备架的预留。执行时重新检查目标归属，已移走或不再穿着的提灯不会跨容器取物。源记录仅由独立 `GameComponent` 保存，不写入武器或服装本体，不更改 ASEL 的容器序列化。ASEL 本身对提灯销毁时如何处置内藏武器的行为不在此补丁范围内。

更新依赖后，先核对 `PawnExtensions` 的守卫与下单签名、两个 JobDriver 的末尾回调、ASEL 的 `weapons` / `Props.storage` 和技能菜单回调，再跑离线回归。必需契约不匹配时补丁停用并记录 `[Pocket Sand Weapon Codex Compat] Disabled`；只有可选菜单回调漂移时，仅原版技能切出的武器失去 A2 来源记录。如果两边上游已原生覆盖列表、A2、丢弃及竞态，可停用此 sidecar 后重新跑 RED/GREEN，确认无退化再退役。退役会丢弃额外的 A2 来源记录，不应该改变已经存放在原容器里的武器。

## 离线验证

在 mod 目录执行 `./Validation/run.ps1`（PowerShell 7、.NET 10；仅离线隔离脚本使用 Mono.Cecil 0.11.6）。2026-12-01：修复非人形 Pawn（如 FFF/DMS `WeaponUsableMech` 机兵）走原版 `JobDefOf.Equip` / `JobDefOf.DropEquipment`（被 Pocket Sand 替换为 `PocketSand.JobDriver_Equip` / `JobDriver_DropEquipment`）时，因 `CodexCompat.Equip`/`Drop` prefix 抢占却在 `CanUse` 拒绝非人形而静默 `Incompletable` 中止装备/丢弃的缺陷，改为非目标 Pawn 直接透传回 Pocket Sand 原回调；Release 构建 0 警告、0 错误；**RED 4/4、GREEN 26/26**（含 2 项机兵地面装备与丢弃透传回归、1 项独立进程字段漂移，修复前旧 DLL 对新机兵用例直接 RED FAIL）。发布 DLL SHA-256：`c93a933450f398d725a929741a766cc9dd80b3d151efaa270a3112d048f6f5dc`。

测试加载原版 Pocket Sand、ASEL、UnityStubs、Harmony 和现有预留补丁。游戏 DLL 使用临时的离线副本隔离配置读写与 Unity 初始化；真正的 Pocket Sand 换装 Toil、ASEL 技能回调、Scribe 交叉引用、装备容器和预留逻辑都执行。下单、任务结束及地图落点边界用测试替身捕获，分别注入丢弃成功/失败；Scribe 使用真实 XML 与新建的对象实例，而非打开游戏存档。未启动游戏，因此没有在运行中的地图上验证空位搜索、渲染效果或与其他换装补丁叠加时的行为。
