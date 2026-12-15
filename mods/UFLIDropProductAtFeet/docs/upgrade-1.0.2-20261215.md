# UFLIDropProductAtFeet 1.0.1 → 1.0.2 升级记录（2026-12-15）

## 1. 结论

- 1.0.2 已适配 2026-12-13 工坊 UFLI（`UFRecipes.dll`），构建 0 警告 0 错误，离线 RED / GREEN / DRIFT 全绿（108 checks）。
- 最终 DLL SHA-256：`8367b17e3a4b4185af95d56167b3f03dde2fd1ce20e5ddb60ad67b50f7f5707f`。
- 已同步部署至 `A:\SteamLibrary\steamapps\common\RimWorld\Mods\UFLIDropProductAtFeet`，并校验部署 DLL 与构建产物 SHA-256 一致。
- **未进行游戏内 UI 表面 QA**；离线验证覆盖真实上游与补丁 IL 路径及状态转换。

## 2. 上游基线变化（2026-12-03 → 2026-12-13）

| 项目 | 旧（2026-12-03） | 新（2026-12-13） |
| --- | --- | --- |
| `UFRecipes.dll` SHA-256 | `77fe3d999aef28c0cf11fafbc2feeab498aa973edc68b78e0ab88ee28d358641` | `cc1eea4248366ce6f0a227d6b59f94239221c3ff8b2f75aaa5f932de67f2a363` |
| `DeliverProduct` 签名 | `private bool DeliverProduct(Thing product)` | `private void DeliverProduct(Thing product)` |
| 脚底放置方法 | `private bool TryPlaceProductNear(Thing product)` | `private void PlaceProductNear(Thing product)` |
| 交付期间所有权 | `DrainPendingProducts` 先 `Remove`，`finally` 回填 | 保持由 `PendingProducts` 持有，以 `StillPending(product)` 判断是否已移出，异常脱离由 `RestoreIfDetached` 恢复 |
| 原生脚底输出开关 | 无 | 无（仍需本补丁） |

反编译证据：`C:\Users\A1337\AppData\Local\Temp\opencode\ufli-dropproduct-20261216\UFRecipes-src\UFRecipes\Building_SuperWorkbench.cs`。

## 3. 补丁与验证变更

- `Source/DropProductAtFeet.cs`：
  - 契约校验更新为私有实例 `(Thing) -> void` 的 `DeliverProduct` 与 `PlaceProductNear`（保持 fail-closed、零 `UFRecipes` 编译期依赖）。
  - `DynamicMethod` 委托从 `Func<object, Thing, bool>` 更新为 `Action<object, Thing>`。
  - `DeliverProductPrefix(Building __instance, Thing product)` 去掉 `ref bool __result`，保留空值/已销毁/无地图守卫，直接委托 `PlaceProductNear`。
- `Source/UFLIDropProductAtFeet.csproj` / `About/About.xml`：版本号 `1.0.1` → `1.0.2`。
- `Validation/Program.cs` / `Driver.cs` / `Drift.cs` / `validate.ps1`：
  - 更新 `ExpectedUfliSha256`、`RequireUfliContract`（`System.Void` + `PlaceProductNear`）与默认 QA 目录。
  - 适配 2026-12-13 上游所有权模型（产物先入 `PendingProducts`，`GenPlace.TryPlaceThing` seam 在成功放置时移出 `holdingOwner`；`AssignActiveBill` 将 bill 挂入 `BillStack` 以满足 `IsActiveBillValid`；`EnterPause` 替换 `PauseForMissingIngredients`；补齐 `TranslatorFormattedStringExtensions.Translate(string, NamedArgument)` seam 以覆盖新版 `BuildEjectMaterialsGizmo`）。
  - 全部 7 个阶段通过：bind / red(17) / green(75) / drift(4+4+3+5)，共 108 checks。
