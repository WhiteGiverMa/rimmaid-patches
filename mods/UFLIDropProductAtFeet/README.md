# 联合轻工打印机脚底输出 / UFLI Drop Product At Feet

- **packageId**：`whitegiver.ufli.dropproductatfeet`
- **版本**：`1.0.2`（2026-12-15）
- **目标**：RimWorld 1.7 +「联合轻工家具拓展 - UF Light Industries Furniture」（`kindseal.ufli`，工坊 `3651799915`）
- **类型**：独立本地 sidecar Harmony 补丁；不修改工坊文件、UFLI 原 DLL 或任何存档
- **默认行为**：`dropAtFeet = true`，产物直接刷在打印机脚底
- **离线验证**：2026-12-15 RED/GREEN/DRIFT 全绿（108 checks），**1.0.2 尚未进行游戏内 UI 表面验证**；1.0.0 曾于 2026-11-09 由用户确认游戏内通过。

## 作用和边界

联合全息打印机（`UFRecipes.Building_SuperWorkbench`）的产物默认先尝试内部输出容器，再扫描全图货架/容器与地面储存区，最后才落到打印机脚底。本补丁在 `DeliverProduct(Thing)` 前拦截：开关开启时直接调用上游私有 `PlaceProductNear(Thing)`，让产物以 `ThingPlaceMode.Near` 刷在 `InteractionCell` 附近。

| 项目                                      | 是否受影响                                                   |
| ----------------------------------------- | ------------------------------------------------------------ |
| 全息打印机产物的落点                      | ✅ 默认改为脚底；关闭后恢复上游投递                          |
| 可储存与不可储存产物                      | ✅ 均按 2026-12-13 上游行为走 `PlaceProductNear`             |
| 产物本身、品质、堆叠、作者                | ❌ 不变                                                      |
| 普通工作台/其它建筑的投递                 | ❌ 完全不受影响                                              |
| 存档数据                                  | ❌ 不写入任何 `ThingComp` / `GameComponent` / `MapComponent` |
| UFLI 原 DLL / 工坊文件 / `ModsConfig.xml` | ❌ 不修改                                                    |

## 使用方法

### Mod 设置

在 RimWorld 的「选项 → Mod 设置 → 联合轻工：脚底输出」中切换：

> 全息打印机：产物刷在打印机脚底

设置由本补丁自己的 `ModSettings` 持久化保存，**全局生效、跨存档共享**，不是每台打印机单独保存。

### 打印机底部快捷开关

选中 `UFRecipes.Building_SuperWorkbench`（联合全息打印机）后，底部 Gizmo 栏会多出一个带勾选状态的「脚底输出 / Drop at feet」按钮。点击后立即切换并写入设置；下一次产物交付即使用新模式，无需读档或重启。

## 两种模式

### 开启：脚底输出（默认）

Harmony Prefix 拦截：

```csharp
UFRecipes.Building_SuperWorkbench.DeliverProduct(Thing product)
```

只保留上游的身份保护：

```csharp
if (__instance == null || product == null || product.Destroyed || __instance.Map == null) return false;
```

随后直接调用上游私有方法 `PlaceProductNear(product)`。该方法以 `ThingPlaceMode.Near` 在 `InteractionCell` 附近放置产物。vanilla `Thing.InteractionCell` 在没有显式交互格时会寻找相邻可站立/可行走格，最终回退到 `Position`，因此补丁不另写一套选址规则。

**1.0.2 重要变化**：2026-12-13 的 UFLI 将 `DeliverProduct(Thing)` 返回值从 `bool` 改为 `void`，并将 `TryPlaceProductNear(Thing)` 重命名且改为 `void PlaceProductNear(Thing)`；交付期间产物保持由 `PendingProducts` 持有，由 `GenPlace.TryPlaceThing` 成功时自动移出并生成，失败时原样留在 `PendingProducts`（若异常脱离所有权则由 `RestoreIfDetached` 恢复），不丢物品。

此模式会跳过上游的：

1. `Comp_UFAutoOutput.TryAccept` 内部输出容器；
2. `AllHaulDestinationsListInPriorityOrder` 全图货架/容器；
3. `AllGroupsListInPriorityOrder` 全图地面储存区。

### 关闭：UFLI 原版输出

Prefix 直接放行，未替换或复制上游原方法。产物仍按上游原顺序投递：内部输出容器 → 全图货架/容器 → 全图储存区 → 脚底兜底。

## 反编译确认的调用链（2026-12-13 UFLI）

```text
Produce(Pawn worker) → TryProduce(Pawn worker)
  ├─ 普通生产: GenRecipe.MakeRecipeProducts(...)
  │     foreach product: BufferProduct(product)
  ├─ FreeCraft: GenerateFreeCraftProducts(...)
  │     foreach product: BufferProduct(product)
  └─ 成功: CancelSequence(); nextDeliveryTick = 0
TickInterval(delta)
  └─ DrainPendingProducts()
        foreach pending (倒序，不提前 Remove):
          try { DeliverProduct(thing); }           // 本补丁 Prefix 在此生效
          catch { Log.WarningOnce(...) }
          if (!Destroyed && !Spawned && holdingOwner == null):
            RestoreIfDetached(PendingProducts, thing, Map, InteractionCell)

private void DeliverProduct(Thing product)
  if (!product.def.EverStorable(false)) { PlaceProductNear(product); return; }
  → Comp_UFAutoOutput → 全图货架/容器 → 全图储存区 → PlaceProductNear(product)
  （每步后以 StillPending(product) 判断是否已移出 PendingProducts）
```

关键点：

- `Produce` 和 FreeCraft 现在都只把产物缓冲到 `PendingProducts`，由 `TickInterval` → `DrainPendingProducts` 统一交付；1.0.0 验证时使用的 `TryProduceFreeCraft` 已被上游删除。
- 普通生产与 FreeCraft 的产物在交付前都经过真实的 `BufferProduct` / `PendingProducts`。
- `DeliverProduct` 对不可储存产物不再返回 `false`，而是直接 `TryPlaceProductNear`。
- 本补丁只替换 `DeliverProduct`，不修改 `Produce`、`DrainPendingProducts`、`BufferProduct` 或任何 UI 布局。

## 实现

### 零编译期 UFLI 依赖

`Source/UFLIDropProductAtFeet.csproj` 只引用：

- `Assembly-CSharp.dll`
- `UnityStubs.dll`
- `0Harmony.dll`

**没有** `UFRecipes` 引用，也没有 `UFLIPath`。启动时通过 `LoadedModManager.RunningMods` 找到 `kindseal.ufli` 已加载的 `UFRecipes` 程序集并 `GetType("UFRecipes.Building_SuperWorkbench")`；只有 Mod 列表为空（隔离测试）时才回退 `AccessTools.TypeByName`，绝不二次加载 DLL。

### 契约校验与 fail-closed

Mod 构造时先校验，再安装 Hook：

1. `DeliverProduct`：私有实例方法、`(Thing) -> void`。
2. `PlaceProductNear`：私有实例方法、`(Thing) -> void`。
3. 类型必须仍派生自 `Verse.Building`（Prefix 的 `__instance` 类型）。
4. 任一不符 → `Log.Error`，安装 **0 个** Hook（不会只打一半）。
5. `GetGizmos()`：实例、无参、返回 `IEnumerable<Gizmo>`，且必须由 UFLI 类型自己声明（`DeclaredOnly`）；缺失/变形 → 只对 Gizmo `Log.Warning`，核心投递与 Mod 设置继续工作。
6. 核心 `Harmony.Patch` 抛异常 → `harmony.UnpatchAll(HarmonyId)` 回滚本补丁的全部 Hook。

`PlaceProductNear` 通过 `DynamicMethod` 编译为 `Action<object, Thing>`：`castclass` 到真实打印机类型后直接 `callvirt` 私有方法。这样没有 `UFRecipes` 编译期类型、没有装箱、也没有 `MethodInfo.Invoke` 的 `TargetInvocationException` 包装。

### 图标与 Gizmo

`TexButton.Drop` 在首次枚举 Gizmo 时惰性解析，不在静态字段初始化阶段触碰 `ContentFinder`；非 Unity 主线程、纹理加载失败或 `Settings == null` 都不会抛异常。Gizmo 的 `isActive()` 实时读取全局设置，点击立即 `Write()`。

## 上游基线

| 文件                                                              | 时间             | SHA-256                                                            |
| ----------------------------------------------------------------- | ---------------- | ------------------------------------------------------------------ |
| `RimWorld/Assembly-CSharp.dll`（1.7.5028 rev893）                 | 2026-12-04 06:36 | `2c7329071431f108378cc1d2c2b0d2a3dcebd5d3053d7bd4f60684fd00966919` |
| `workshop/content/294100/3651799915/1.7/Assemblies/UFRecipes.dll` | 2026-12-13 20:59 | `cc1eea4248366ce6f0a227d6b59f94239221c3ff8b2f75aaa5f932de67f2a363` |
| `workshop/content/294100/2009463077/1.7/Assemblies/0Harmony.dll`  | 2026-11-18 15:54 | `7252fbe77bc96fcfb5e6aa446a4957f4547de312d889046fe3ec7d15f7f0fcf5` |

本补丁 DLL：`1.7/Assemblies/UFLIDropProductAtFeet.dll`
SHA-256：`8367b17e3a4b4185af95d56167b3f03dde2fd1ce20e5ddb60ad67b50f7f5707f`

## 构建与离线验证

```powershell
dotnet build -c Release Source/UFLIDropProductAtFeet.csproj
pwsh -NoProfile -File Validation/validate.ps1 -Qa "C:/Users/A1337/AppData/Local/Temp/opencode/ufli-dropproduct-20261216"
```

`validate.ps1` 先构建 Source 与 Validation，检查 `1.7/Assemblies` 与 `Source/bin/Release` 的 DLL 哈希一致，再依次跑：

```text
bind                                   QA 副本 Unity 引用重绑 + 上游哈希/契约 + sidecar 零 UFRecipes 引用
red                                    未打补丁：可储存产物进远程容器；不可储存产物走脚底（17 checks）
green                                  打补丁后的脚底/远程/守卫/失败保留/Produce/FreeCraft/Gizmo/Scribe（75 checks）
drift missing-ufli                     0 Hook，警告（4 checks）
drift bad-deliver                      0 Hook，fail-closed 错误（4 checks）
drift bad-near                         0 Hook，fail-closed 错误（3 checks）
drift missing-gizmos                   1 个核心 Hook + Gizmo 警告 + 委托投递（5 checks）
```

本机结果：**bind / red(17) / green(75) / drift(4+4+3+5) 全部通过（共 108 checks），构建 0 警告 0 错误**。

离线 harness 仅在独立 .NET 进程中替换平台边界（`GenPlace` 最终地图登记、`Faction.OfPlayer`、Home Area、`GenRecipe.MakeRecipeProducts` 产物、Gizmo 基础枚举、翻译、Scribe 路径），并记录参数；真实 `DeliverProduct`、`PlaceProductNear`、`BufferProduct`、`PendingProducts`、`DrainPendingProducts`、`ThingOwner` 合并、`Produce`/FreeCraft 分支、`GetGizmos` 与本补丁 IL 均实际执行。**它不是游戏内 UI 表面 QA。** 证据目录：

`C:/Users/A1337/AppData/Local/Temp/opencode/ufli-dropproduct-20261216/`

## 安装与加载顺序

部署目录：`RimWorld/Mods/UFLIDropProductAtFeet`。

依赖并晚于：

1. `brrainz.harmony`
2. `kindseal.ufli`
3. 若同时存在，建议放在 `whitegiver.ufli.virtualworkerfix` 之后

修改 Mod 列表后需**下次启动 RimWorld**才加载；不要为应用磁盘部署而强制关闭正在运行的游戏。

## 失效与退役条件

- UFLI 改名/删除 `DeliverProduct(Thing)` 或 `PlaceProductNear(Thing)`：补丁会记录错误并安装 0 个 Hook，应停用并重新适配。
- UFLI 不再派生自 `Verse.Building`：同上，fail-closed。
- 上游原生加入相同的输出模式开关：移除本补丁，避免双重 Patch。
- 升级到 RimWorld 1.8+ 或 UFLI 更新：重新反编译并运行离线 RED/GREEN/DRIFT；不要未经验证直接沿用旧 DLL。
- 若希望恢复上游行为但不卸载补丁：直接在 Mod 设置或打印机 Gizmo 中关闭即可。

## 1.0.1 变更摘要（2026-12-05）

- 移除 `UFRecipes` 编译期引用与 `UFLIPath`，改为运行时从 `kindseal.ufli` 已加载程序集解析。
- `TryPlaceProductNear` 改用 `DynamicMethod` 直接调用，无装箱、无异常包装。
- 同步 2026-12-03 上游：不可储存产物不再被拒绝，与可储存产物一同走 `TryPlaceProductNear`。
- 适配新的 `Produce → BufferProduct → PendingProducts → DrainPendingProducts → DeliverProduct` 调用链；移除对已删除的 `TryProduceFreeCraft` / `NotifyFreeCraftDeliveryFailed` 的验证假设。
- `GetGizmos` 只接受 UFLI 自己声明的无参重载（`DeclaredOnly`），避免误 Patch 基类；Gizmo 图标惰性解析并带主线程保护。
- 验证升级：真实 2026-12-03 `UFRecipes.dll` + `1.7.5028 rev893`，新增 unstorable RED/GREEN、失败放置保留、`Produce`/FreeCraft + `DrainPendingProducts`、Gizmo、Scribe 与 4 个 drift 模式；共 105 checks。
