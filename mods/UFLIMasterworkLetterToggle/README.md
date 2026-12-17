# 联合轻工：打印机杰作蓝信开关 / UFLI Masterwork Letter Toggle

- **packageId**：`whitegiver.ufli.masterworklettertoggle`
- **目标**：RimWorld 1.7 +「联合轻工家具拓展 - UF Light Industries Furniture」（`kindseal.ufli`，工坊 `3651799915`）
- **类型**：独立本地 sidecar Harmony 补丁；不修改工坊文件、UFLI 原 DLL 或任何存档
- **默认行为**：`showMasterworkLetters = false`，静默全息打印机产出的杰作/传奇蓝信
- **离线验证**：2026-12-05 RED/GREEN/DRIFT 全绿（100 checks），**尚未进行游戏内 UI 表面验证**

## 作用和边界

联合全息打印机（`UFRecipes.Building_SuperWorkbench`）在批量生产时会用真实殖民者（投影或现场工人）经过原版 `GenRecipe.MakeRecipeProducts` 结算产物，因此每次滚出杰作/传奇都会触发原版右侧蓝信，高频产出时会刷屏。本补丁只拦截**打印机 `Produce` 执行期间**的 `QualityUtility.SendCraftNotification`。

| 项目                                        | 是否受影响                                                   |
| ------------------------------------------- | ------------------------------------------------------------ |
| 全息打印机产出的杰作/传奇蓝信               | ✅ 默认静默；开关打开后恢复                                  |
| 普通工作台、殖民者手工制造的蓝信            | ❌ 完全不受影响                                              |
| 成品品质（含 `ApplyFixedQuality` 最终覆盖） | ❌ 不变                                                      |
| 作者 / 艺术标题 / Tale 记录                 | ❌ 不变                                                      |
| 存档数据                                    | ❌ 不写入任何 `ThingComp` / `GameComponent` / `MapComponent` |
| UFLI 原 DLL / 工坊文件 / `ModsConfig.xml`   | ❌ 不修改                                                    |

## 使用方法

### Mod 设置

「选项 → Mod 设置 → 联合轻工：打印机杰作蓝信」：

> 全息打印机：允许弹出杰作/传奇蓝信

- 不勾选（默认）：静默全息打印机产出杰作/传奇时的右侧蓝信。
- 勾选：恢复全息打印机产出杰作/传奇时的原版蓝信。

设置由本补丁自己的 `ModSettings` 持久化保存，**全局生效、跨存档共享**，不写入存档文件；中途加入或移除都安全。

### 打印机底部快捷开关

选中联合全息打印机后，底部 Gizmo 栏会多出一个带勾选状态的「杰作蓝信 / Masterwork letters」按钮（图标使用原版信件图标 `UI/Letters/LetterUnopened`）。点击后立即切换并写入设置；**下一次** `Produce` 即按新状态执行，无需读档或重启。

## 实现

### 自己的生产作用域（不依赖 UFLI 内部字段）

```
Prefix  Building_SuperWorkbench.Produce(Pawn)
        __state = true; printerProductionDepth++        (ThreadStatic)
Finalizer Produce(Pawn)
        if (__state) printerProductionDepth--           (clamp >= 0，异常也不泄漏)
Prefix  QualityUtility.SendCraftNotification(Thing, Pawn)
        return printerProductionDepth == 0 || showMasterworkLetters
```

- 覆盖整个 `Produce` 执行期，包括 `GenRecipe.MakeRecipeProducts` → `PostProcessProduct` 以及未来 UFLI 若从 `Produce` 内部其它路径调用 `SendCraftNotification`。
- **不读取** UFLI 的 `internal static int AutoProductionDepth` / `InAutoProduction`，因此不随上游内部重构失效。
- `__state` 保证只有本 Prefix 真的执行过才递减；嵌套调用按 2 → 1 → 0 记账；`MakeRecipeProducts` 抛异常时 `Finalizer` 仍会归零，之后的普通制造不会永久静默。
- 普通工作台/殖民者制造不在 `Produce` 作用域内，Prefix 直接放行，原版行为零改动。

### 契约校验与 fail-closed

启动时（Mod 构造）解析**已经加载**的 `UFRecipes.Building_SuperWorkbench`：

1. 通过 `LoadedModManager.RunningMods` 中 `kindseal.ufli` 的 `UFRecipes` 程序集 `GetType`；只有 Mod 列表为空（隔离测试）时才回退 `AccessTools.TypeByName`，绝不二次加载 DLL。
2. 校验 `Produce`：实例方法、单参数 `Pawn`、返回 `void`。
3. 校验 `QualityUtility.SendCraftNotification`：静态、`(Thing, Pawn)`、返回 `void`。
4. 任一不符 → `Log.Error` 并安装 **0 个** Hook（不会只打一半）。
5. `GetGizmos()` 缺失/变形 → 只对 Gizmo `Log.Warning`，核心静默与 Mod 设置继续工作。
6. 安装中途异常 → `UnpatchAll` 回滚本补丁的全部 Hook。

### 图标与 Gizmo

图标在首次 `GetGizmos` 时惰性解析，不在静态字段初始化阶段触碰 `ContentFinder`；非 Unity 主线程或加载失败时返回 `null`，不会抛异常或刷错误日志。

## 反编译确认的调用链

上游 `1.7/Assemblies/UFRecipes.dll`（2026-12-03）：

```text
Building_SuperWorkbench.Produce(Pawn worker)                 (L1403-1499)
  ResolveProductionWorker(worker, recipe, out pool, out leased)
    → FullAutoMode 时返回 GameComponent_UFRecipeFunction.ActiveCache.pawn（真实投影殖民者）
    → 否则返回 onSite worker
  AutoProductionDepth++                                       (L1447)
  foreach (Thing item in GenRecipe.MakeRecipeProducts(...))    (L1450)
      GenRecipe.PostProcessProduct(product, recipeDef, worker, ...)
        CompQuality compQuality = product.TryGetComp<CompQuality>();
        QualityUtility.GenerateQualityCreatedByPawn(worker, recipeDef.workSkill)   (随机品质)
        compQuality.SetQuality(q, ArtGenerationContext.Colony)
        compArt.JustCreatedBy(worker)                          (作者 = 绑定殖民者)
        if (quality >= Masterwork) TaleRecorder.RecordTale(TaleDefOf.CraftedArt, ...)
        QualityUtility.SendCraftNotification(product, worker)   → LetterDefOf.PositiveEvent
    BufferProduct(item)
    AutoSequenceUtil.ApplyFixedQuality(item, SkillLevel, QualityOffset)  (L1453，最终品质覆盖)
  AutoProductionDepth--                                       (L1458, finally)
```

关键点：

- `SendCraftNotification` 使用的是**随机滚出的品质**，而 `ApplyFixedQuality` 之后还会把成品改成打印机固定品质，所以原版蓝信甚至可能与最终品质不一致（离线 RED 已复现：传奇信 + 最终 Excellent）。
- `FreeCraft` 路径走 `GenerateFreeCraftProducts` / `MakeFreeCraftProduct`，**不会**经过 `GenRecipe.MakeRecipeProducts` 或 `SendCraftNotification`，本补丁无需也不应影响它。
- `Produce` 是整个 `UFRecipes` 中唯一调用 `GenRecipe.MakeRecipeProducts` 的位置；`SendCraftNotification` 在 UFLI 内没有直接调用点。

## 上游基线

| 文件                                                              | 时间             | SHA-256                                                            |
| ----------------------------------------------------------------- | ---------------- | ------------------------------------------------------------------ |
| `RimWorld/Assembly-CSharp.dll`（1.7.5028 rev893）                 | 2026-12-04 06:36 | `2c7329071431f108378cc1d2c2b0d2a3dcebd5d3053d7bd4f60684fd00966919` |
| `workshop/content/294100/3651799915/1.7/Assemblies/UFRecipes.dll` | 2026-12-03 19:46 | `77fe3d999aef28c0cf11fafbc2feeab498aa973edc68b78e0ab88ee28d358641` |
| `workshop/content/294100/2009463077/1.7/Assemblies/0Harmony.dll`  | 2026-11-18 15:54 | `7252fbe77bc96fcfb5e6aa446a4957f4547de312d889046fe3ec7d15f7f0fcf5` |

本补丁 DLL：`1.7/Assemblies/UFLIMasterworkLetterToggle.dll`
SHA-256：`2eaa5f37ceae457043330554196d64f5ba8864d31fef552ce2b1bb2a4248c515`

## 构建与离线验证

```powershell
dotnet build -c Release Source/UFLIMasterworkLetterToggle.csproj
pwsh -NoProfile -File Validation/validate.ps1 -Qa "$env:TEMP/opencode/ufli-masterwork-toggle-20261205"
```

`validate.ps1` 先检查 `1.7/Assemblies` 与 `Source/bin/Release` 的 DLL 哈希一致，再依次跑：

```text
bind            QA 副本 Unity 引用重绑 + ModsConfig 初始化隔离
red             未打补丁的真实 Produce → 2 封蓝信（杰作 + 传奇）
green           打补丁后的静默/恢复（含全自动投影）、普通制造、异常、嵌套、Gizmo、Scribe（64 checks）
drift missing-ufli    0 Hook，警告
drift bad-produce     0 Hook，fail-closed 错误
drift missing-gizmos  3 个核心 Hook + Gizmo 警告 + 开关功能
```

本机结果：**bind / red(20) / green(64) / drift(4+4+8) 全部通过（共 100 checks），0 警告 0 错误**。

离线 harness 会在独立 .NET 进程中替换平台边界（翻译、`LetterStack.ReceiveLetter` 投递、`CompArt.GenerateImageDescription`、品质 RNG、`TaleRecorder`、Unity 纹理主线程检查），但真实 `Produce`、`GenRecipe.MakeRecipeProducts`、`PostProcessProduct`、`CompQuality.SetQuality`、`CompArt.JustCreatedBy`、`ApplyFixedQuality` 和本补丁 IL 全部实际执行。**它不是游戏内 UI 表面 QA。**

## 安装与加载顺序

部署目录：`RimWorld/Mods/UFLIMasterworkLetterToggle`。

依赖并晚于：

1. `brrainz.harmony`
2. `kindseal.ufli`

与 `whitegiver.ufli.dropproductatfeet`、`whitegiver.ufli.iwbclipboardfix`、`whitegiver.ufli.virtualworkerfix` 无冲突，可任意顺序共存。

修改 Mod 列表后需**下次启动 RimWorld**才加载；不要为应用磁盘部署而强制关闭正在运行的游戏。

## 更新监控与退役条件

- UFLI 改名/删除 `Produce(Pawn)` 或改变其签名：补丁会记录错误并安装 0 个 Hook，应停用并重新适配。
- `QualityUtility.SendCraftNotification(Thing, Pawn)` 签名变化：同上，fail-closed。
- UFLI 原生加入「打印机蓝信开关」：移除本补丁，避免双重控制。
- 升级到 RimWorld 1.8+ 或 UFLI 更新：重新反编译并跑 RED/GREEN/DRIFT；不要未经验证直接沿用旧 DLL。
- 想临时恢复原版行为但不卸载：直接在 Mod 设置或打印机 Gizmo 中打开开关。
