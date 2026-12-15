# UFLIDropProductAtFeet 1.0.0 → 1.0.1 升级记录（2026-12-05）

## 1. 结论

- 1.0.1 已构建并通过离线 RED / GREEN / DRIFT 全部模式（105 checks）。
- `Source/bin/Release/net10.0/UFLIDropProductAtFeet.dll` 与 `1.7/Assemblies/UFLIDropProductAtFeet.dll` 字节一致。
- 最终 DLL SHA-256：`3c7d93dc0c1b6f73935b3a286982855856def651b2caf8f56b7ba2a65531d6a9`。
- 仅修改 `G:\dev\rimmaid-patches\mods\UFLIDropProductAtFeet\` 内的文件；未部署、未改 `ModsConfig.xml`、未改工坊文件、未执行 `git commit` / `git push`。
- **未进行游戏内 UI 表面 QA**；离线验证只证明 IL/调用链与状态转换。

## 2. 环境与上游基线

| 项目                                                      | 值                                                                 |
| --------------------------------------------------------- | ------------------------------------------------------------------ |
| 游戏                                                      | RimWorld `1.7.5028 rev893`                                         |
| `Assembly-CSharp.dll` SHA-256                             | `2c7329071431f108378cc1d2c2b0d2a3dcebd5d3053d7bd4f60684fd00966919` |
| UFLI `1.7/Assemblies/UFRecipes.dll`（2026-12-03 19:46）   | `77fe3d999aef28c0cf11fafbc2feeab498aa973edc68b78e0ab88ee28d358641` |
| Harmony `1.7/Assemblies/0Harmony.dll`（2026-11-18 15:54） | `7252fbe77bc96fcfb5e6aa446a4957f4547de312d889046fe3ec7d15f7f0fcf5` |
| 1.0.0 sidecar DLL                                         | `93353523ebaaf6fcdf07d4a077be84e401966c9977b0e9a523ede8bb1e02814b` |
| 1.0.1 sidecar DLL                                         | `3c7d93dc0c1b6f73935b3a286982855856def651b2caf8f56b7ba2a65531d6a9` |

反编译证据：`C:\Users\A1337\AppData\Local\Temp\opencode\ufli-audit-20261205\decompiled\UFRecipes\Building_SuperWorkbench.cs`。

## 3. 上游行为变化（2026-11-09 → 2026-12-03）

### 3.1 `DeliverProduct`

1.0.0 时代：

```csharp
if (product == null || product.Destroyed || Map == null) return false;
if (!product.def.EverStorable(false)) return false;       // 旧：不可储存直接失败
→ Comp_UFAutoOutput → 全图货架/容器 → 全图储存区 → TryPlaceProductNear
```

2026-12-03：

```csharp
if (product == null || product.Destroyed || Map == null) return false;
if (!product.def.EverStorable(false)) return TryPlaceProductNear(product);  // 新：不可储存也脚底
→ Comp_UFAutoOutput → 全图货架/容器 → 全图储存区 → TryPlaceProductNear
```

因此 1.0.1 的 Prefix 不再检查 `EverStorable`；可储存与不可储存产物都走同一个 `TryPlaceProductNear`。

### 3.2 生产调用链

1.0.0 时代 `Produce` 与 `TryProduceFreeCraft` 直接调用 `DeliverProduct`。2026-12-03 改为：

```text
Produce(Pawn)
  ├─ 普通: GenRecipe.MakeRecipeProducts → BufferProduct
  └─ FreeCraft: GenerateFreeCraftProducts → BufferProduct
TickInterval(delta)
  └─ DrainPendingProducts → DeliverProduct
```

`TryProduceFreeCraft` / `NotifyFreeCraftDeliveryFailed` 已不存在。1.0.1 的验证改为真实 `Produce` + `DrainPendingProducts`（普通与 FreeCraft 两种）。

## 4. 实现变更

### 4.1 零编译期 UFLI 依赖

- `Source/UFLIDropProductAtFeet.csproj`
  - `<Version>` 1.0.0 → 1.0.1。
  - 移除 `<UFLIPath>` 与 `<Reference Include="UFRecipes">`。
  - 新增 `<LangVersion>latest</LangVersion>`、`InternalsVisibleTo("Validation")`。
  - 新增 `AfterTargets="Build"` 的 `Copy` 到 `1.7/Assemblies`。
  - 仅保留 `Assembly-CSharp` / `UnityStubs` / `0Harmony`，全部 `Private=false`。

### 4.2 运行时解析

- `DropProductAtFeet.TryResolveUpstream`：
  - 遍历 `LoadedModManager.RunningMods`，匹配 `PackageId == "kindseal.ufli"`。
  - 从 `mod.assemblies.loadedAssemblies` 找到 `UFRecipes` 程序集，`GetType("UFRecipes.Building_SuperWorkbench")`。
  - 仅在 `LoadedModManager.RunningModsListForReading.Count == 0`（隔离 QA）时回退 `AccessTools.TypeByName`。
  - 绝不 `Assembly.LoadFrom` 第二份 `UFRecipes.dll`。

### 4.3 `TryPlaceProductNear` 调用

- `DynamicMethod("...", typeof(bool), new[]{ typeof(object), typeof(Thing) }, module, skipVisibility: true)`。
- IL：`ldarg.0; castclass benchType; ldarg.1; callvirt TryPlaceProductNear; ret`。
- 编译为 `Func<object, Thing, bool>`；无装箱、无 `MethodInfo.Invoke` 的异常包装。
- 编译失败 → `Log.Error` 并安装 0 个 Hook。

### 4.4 契约与回滚

- `DeliverProduct` / `TryPlaceProductNear`：私有、实例、非抽象、`(Thing) -> bool`。
- 真实类型必须 `IsAssignableFrom`/派生自 `Verse.Building`（Prefix 的 `__instance` 类型）。
- `GetGizmos`：实例、无参、返回 `IEnumerable<Gizmo>`，且用 `BindingFlags.DeclaredOnly` 只接受 UFLI 自己声明的重载；缺失/变形只警告。
- 核心 `Harmony.Patch` 异常 → `harmony.UnpatchAll(HarmonyId)`。
- Gizmo Patch 异常 → 只警告，核心投递继续。

### 4.5 Prefix 行为

```csharp
public static bool DeliverProductPrefix(Building __instance, Thing product, ref bool __result)
{
    if (!Enabled) return true;
    if (__instance == null || product == null || product.Destroyed || __instance.Map == null)
    {
        __result = false;
        return false;
    }
    __result = tryPlaceProductNear(__instance, product);
    return false;
}
```

- 关闭：原方法完全放行。
- 开启：跳过内部容器、全图货架/储存区；`TryPlaceProductNear` 失败时返回 `false`，由 `DrainPendingProducts` 的 `finally` 保留产物。
- 保留 1.0.0 的公共类型/命名空间/字段名：`WhiteGiver.UFLI.DropProductAtFeet.DropProductAtFeetSettings.dropAtFeet`（默认 `true`，Scribe 键 `dropAtFeet`），旧设置 XML 可直接读取。

### 4.6 Gizmo 图标

- 不再在静态初始化/字段默认值直接使用 `TexButton.Drop`。
- 首次枚举时惰性解析；非 Unity 主线程返回 `null`；异常吞掉并返回 `null`。
- `GetGizmosPostfix` 对 `__result == null` 安全。

## 5. 离线验证证据

命令：

```powershell
dotnet build -c Release Source/UFLIDropProductAtFeet.csproj
pwsh -NoProfile -File Validation/validate.ps1 -Qa "C:/Users/A1337/AppData/Local/Temp/opencode/ufli-drop-at-feet-v101-20261205"
```

结果：

```text
PASS: shipped DLL matches Source build (3c7d93dc0c1b6f73935b3a286982855856def651b2caf8f56b7ba2a65531d6a9).
PASS: QA-only Unity reference binding; real game and UFRecipes method bodies remain unchanged.
Assembly-CSharp sha256=2c7329071431f108378cc1d2c2b0d2a3dcebd5d3053d7bd4f60684fd00966919
UFRecipes sha256=77fe3d999aef28c0cf11fafbc2feeab498aa973edc68b78e0ab88ee28d358641
sidecar sha256=3c7d93dc0c1b6f73935b3a286982855856def651b2caf8f56b7ba2a65531d6a9 (zero UFRecipes assembly reference)
RED: original DeliverProduct used AllHaulDestinationsListInPriorityOrder for storable products
     (remoteAccepts=1, remoteStack=2), and TryPlaceProductNear for unstorable products.
PASS: red, 15 checks.
GREEN: drop-at-feet used real TryPlaceProductNear -> GenPlace(Near, InteractionCell), returned true,
       skipped remote storage; off/on switching restored each mode immediately;
       storable and unstorable products both followed the 2026-12-03 upstream path.
GREEN: Produce + DrainPendingProducts and FreeCraft + DrainPendingProducts succeeded;
       PauseForMissingIngredients=0, totalNearPlacements=6, checks=71.
PASS: green, 73 checks.
PASS: drift missing-ufli, 0 hooks, warning logged.        (4 checks)
PASS: drift bad-deliver, 0 hooks, fail-closed error logged. (4 checks)
PASS: drift bad-near, 0 hooks, fail-closed error logged.    (3 checks)
PASS: drift missing-gizmos, 1 core hook, gizmo warning, delegated delivery verified. (6 checks)
Validation complete.
```

构建：Source 与 Validation 均 **0 警告 0 错误**。`validation-*.log` 无 `WARNING` / `ERROR` 行。合计 **105 checks**。

### 5.1 覆盖矩阵

| 场景                    | 覆盖                                                                                                                                           |
| ----------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------- |
| RED storable            | 未打补丁的真实 `DeliverProduct` 把产物合并进远程 `IHaulDestination`（`Accepts=1`，堆叠 1→2），脚底 `GenPlace` 0 次                             |
| RED unstorable          | 未打补丁的真实 `DeliverProduct` 对 `EverStorable(false)==false` 调用 `TryPlaceProductNear`（2026-12-03 新行为）                                |
| GREEN 零依赖/idempotent | sidecar 无 `UFRecipes` 程序集引用；`Apply()` 两次仍只有 1 个 `DeliverProduct` Prefix、1 个 `GetGizmos` Postfix；`TryPlaceProductNear` 无 Patch |
| GREEN 默认开启          | 真实 `TryPlaceProductNear` → `GenPlace(Near, InteractionCell)`；跳过 `Comp_UFAutoOutput.TryAccept`、远程容器/储存区                            |
| GREEN unstorable        | 不可储存产物同样成功脚底放置，修复 1.0.0 分歧                                                                                                  |
| GREEN 守卫              | `null` / `Destroyed` / `bench.Map == null` 均返回 `false`，不触碰储存或 `GenPlace`                                                             |
| GREEN 失败放置          | `TryPlaceProductNear` 失败 → `DeliverProduct == false`；产物未生成、未销毁、无 owner                                                           |
| GREEN 开关              | OFF 立即恢复远程合并；ON 立即恢复脚底                                                                                                          |
| GREEN 普通生产          | 真实 `Produce` 只缓冲到 `PendingProducts`；`DrainPendingProducts` 后 0 残留、脚底生成、`productionFault == false`                              |
| GREEN FreeCraft         | `mechineSpiritKind = FreeCraft` + 真实 `Produce`：缓冲 1 个、消耗 1 充能；Drain 后脚底生成、0 残留                                             |
| GREEN 失败保留          | Drain 失败后产物仍在 `PendingProducts`；重置交付 tick 后重试成功，不丢物品                                                                     |
| GREEN Gizmo             | 真实 `GetGizmos()` 追加 `Command_Toggle`；`isActive()` 跟随设置；点击立即切换并写盘；`Settings == null` 安全                                   |
| GREEN Scribe            | `false` / `true` 往返保持；缺失 `dropAtFeet` 键默认 `true`（兼容 1.0.0 XML）                                                                   |
| DRIFT missing-ufli      | 无 `UFRecipes`、空 Mod 列表：0 Hook + 警告                                                                                                     |
| DRIFT bad-deliver       | 合成 `UFRecipes.Building_SuperWorkbench` 的 `DeliverProduct` 非私有：0 Hook + `Log.Error`                                                      |
| DRIFT bad-near          | 合成类型缺少 `TryPlaceProductNear`：0 Hook + `Log.Error`                                                                                       |
| DRIFT missing-gizmos    | 合成类型有合法 Deliver/Near、无自身 `GetGizmos`：1 个核心 Hook + 警告；Prefix 通过 DynamicMethod 调用合成私有 `TryPlaceProductNear` 成功       |

### 5.2 harness 边界

离线进程没有 Unity 主线程和完整 UI。验证仅在 QA 进程中替换：

- `GenPlace.TryPlaceThing` 的最终地图登记（记录参数并写 `mapIndexOrState`/`positionInt`，保留真实 `TryPlaceProductNear` 的 `Spawned` 判定）；
- `Faction.OfPlayer`、`InHomeArea`；
- `GenRecipe.MakeRecipeProducts` 的单产物输出与 FreeCraft 效率；
- Gizmo 的基类枚举（`Thing.GetGizmos` / `Building.GetGizmos` 返回空）；
- 翻译、`DefOfHelper`、`ThingOwner.NotifyAdded`、地图销毁清理、`UFNotice.Negative` 等无头环境边界。

真实 `DeliverProduct`、`TryPlaceProductNear`、`BufferProduct`、`PendingProducts`、`DrainPendingProducts`、`Produce`（普通/FreeCraft）、`GetGizmos`、`ThingOwner` 合并和本补丁 IL 均实际执行。**不能替代游戏内 UI/鼠标/读档表面验证。**

无头进程内 `ThingMaker`/Graphic 的纹理解析会触发引擎级「非主线程加载」日志；这些日志被 harness 的 `Log` Hook 收集，但不参与断言，也不会写入 `validation-*.log`。真实游戏中这些调用发生在 Unity 主线程。

## 6. 文件变更

修改：

- `Source/DropProductAtFeet.cs`
- `Source/UFLIDropProductAtFeet.csproj`
- `About/About.xml`（`modVersion` 1.0.1）
- `Validation/Program.cs`
- `Validation/Validation.csproj`
- `Validation/validate.ps1`
- `README.md`
- `1.7/Assemblies/UFLIDropProductAtFeet.dll`（构建产物）
- `Source/bin/Release/net10.0/UFLIDropProductAtFeet.dll` / `.pdb`（构建产物）

新增：

- `Validation/Driver.cs`（RED/GREEN）
- `Validation/Drift.cs`（4 个 drift 场景）
- `docs/upgrade-1.0.1-20261205.md`（本文件）

未触碰：`A:\SteamLibrary\steamapps\common\RimWorld\Mods\`、`ModsConfig.xml`、工坊文件、仓库根 `manifest.json` / `README*.md` / `MAINTENANCE.zh-CN.md` / `checksums.sha256`、`STATUS.md`。

## 7. 剩余风险 / 未测试

- 未在真实游戏内启动、选中打印机、点击 Gizmo、读档、跨存档验证；离线 harness 已覆盖同一 IL 路径，但不覆盖 Unity UI 表面。
- `DynamicMethod` + `skipVisibility` 在真实游戏运行时（CoreCLR/Mono）已由离线 .NET 10 进程验证；未在 RimWorld 进程内直接验证。若运行时拒绝，`Apply` 会 fail-closed（0 Hook + `Log.Error`），不会半补丁。
- `GetGizmos` 改为 `DeclaredOnly`：若未来 UFLI 把 `GetGizmos` 移到基类/改名，只会失去 Gizmo 快捷开关并 `Log.Warning`，核心脚底投递仍工作。
- 验证假设 `TicksGame` 从 0 起步并用 `nextDeliveryTick` 重置覆盖失败重试；真实游戏 tick 推进不影响该逻辑。
- 1.0.1 的 DLL 尚未部署到游戏 `Mods/` 目录；需要用户下次正常启动前自行部署（本任务明确不部署）。
