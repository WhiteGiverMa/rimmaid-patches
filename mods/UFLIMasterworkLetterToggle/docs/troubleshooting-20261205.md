# 排查与验证记录：UFLI 打印机杰作蓝信开关（2026-12-05）

## 1. 环境与边界

- 目标模组：`KindSeal.UFLI`（工坊 `3651799915`，`1.7/`）
- 游戏：RimWorld `1.7.5028 rev893`
  - `A:/SteamLibrary/steamapps/common/RimWorld/Assembly-CSharp.dll`
  - SHA-256：`2c7329071431f108378cc1d2c2b0d2a3dcebd5d3053d7bd4f60684fd00966919`
- UFLI：`A:/SteamLibrary/steamapps/workshop/content/294100/3651799915/1.7/Assemblies/UFRecipes.dll`
  - SHA-256：`77fe3d999aef28c0cf11fafbc2feeab498aa973edc68b78e0ab88ee28d358641`
  - 文件时间：2026-12-03 19:46
- Harmony：`A:/SteamLibrary/steamapps/workshop/content/294100/2009463077/1.7/Assemblies/0Harmony.dll`
  - SHA-256：`7252fbe77bc96fcfb5e6aa446a4957f4547de312d889046fe3ec7d15f7f0fcf5`
- sidecar：`whitegiver.ufli.masterworklettertoggle`
- 补丁 DLL：`1.7/Assemblies/UFLIMasterworkLetterToggle.dll`
  - SHA-256：`2eaa5f37ceae457043330554196d64f5ba8864d31fef552ce2b1bb2a4248c515`
- 本次仅在 `G:/dev/rimmaid-patches/mods/UFLIMasterworkLetterToggle/` 内创建文件；未修改工坊、`ModsConfig.xml`、`STATUS.md`、仓库根清单，未提交 git，未启动/重启游戏。

## 2. 上游反编译实证

反编译目录（只读）：`%TEMP%/opencode/ufli-audit-20261205/decompiled/UFRecipes/`

### 2.1 全 UFRecipes 只有一处 `MakeRecipeProducts`

```text
rg -n "MakeRecipeProducts|SendCraftNotification" decompiled/UFRecipes/
Building_SuperWorkbench.cs:1450  GenRecipe.MakeRecipeProducts(...)
（SendCraftNotification 无直接调用点）
```

`Building_SuperWorkbench.cs`：

```csharp
1447  AutoProductionDepth++;
1448  try {
1450      foreach (Thing item in GenRecipe.MakeRecipeProducts(recipe, val2, taken, val3,
1451                                                         (IBillGiver)this, null, null, null)) {
1452          BufferProduct(item);
1453          AutoSequenceUtil.ApplyFixedQuality(item, SkillLevel, QualityOffset);
1454      }
1455  } finally { AutoProductionDepth--; }
```

`GenRecipe.PostProcessProduct`（Assembly-CSharp 1.7）：

```csharp
CompQuality compQuality = product.TryGetComp<CompQuality>();
if (compQuality != null) {
    QualityCategory q = QualityUtility.GenerateQualityCreatedByPawn(worker, recipeDef.workSkill);
    compQuality.SetQuality(q, ArtGenerationContext.Colony);
}
CompArt compArt = product.TryGetComp<CompArt>();
if (compArt != null) {
    compArt.JustCreatedBy(worker);
    if (compQuality != null && (int)compQuality.Quality >= 4)
        TaleRecorder.RecordTale(TaleDefOf.CraftedArt, worker, product);
}
if (compQuality != null)
    QualityUtility.SendCraftNotification(product, worker);
```

`QualityUtility.SendCraftNotification(Thing, Pawn)`：

```csharp
if (worker == null) return;
CompQuality compQuality = (thing as ThingWithComps)?.compQuality;
if (compQuality == null) return;
CompArt compArt = thing.TryGetComp<CompArt>();
if (compArt == null || compArt.Props.mustBeFullGrave) {
    if (compQuality.Quality == QualityCategory.Masterwork)   Find.LetterStack.ReceiveLetter("LetterCraftedMasterworkLabel"...);
    else if (compQuality.Quality == QualityCategory.Legendary) Find.LetterStack.ReceiveLetter("LetterCraftedLegendaryLabel"...);
} else {
    // 有 CompArt 时使用 GenerateImageDescription() 的艺术版文案
}
```

### 2.2 为什么原版会刷屏，且蓝信可能与成品品质不一致

- `ResolveProductionWorker` 现在优先返回 `GameComponent_UFRecipeFunction.ActiveCache.pawn`（真实投影殖民者），不再是匿名虚拟工人；高技能殖民者的 `GenerateQualityCreatedByPawn` 很容易滚出杰作。
- `PostProcessProduct` 在 `SendCraftNotification` 时使用的是**随机品质**；随后 `Produce` 才调用 `ApplyFixedQuality(item, SkillLevel, QualityOffset)` 覆盖成品品质。
- 离线 RED 直接复现：滚出传奇时发出 `LetterCraftedLegendaryLabel`，成品最终却是 `Excellent`。

### 2.3 FreeCraft 不受影响

`TryProduceFreeCraft` → `GenerateFreeCraftProducts` → `MakeFreeCraftProduct`，不经过 `GenRecipe.MakeRecipeProducts`，也不调用 `SendCraftNotification`。本补丁因此不会误伤免费制作。

## 3. 补丁结构

```text
UFLIMasterworkLetterToggle/
  About/About.xml
  LoadFolders.xml
  Languages/ChineseSimplified/Keyed/UFLIMasterworkLetterToggle.xml
  Languages/English/Keyed/UFLIMasterworkLetterToggle.xml
  1.7/Assemblies/UFLIMasterworkLetterToggle.dll
  Source/UFLIMasterworkLetterToggle.csproj        (net10.0, 不引用 UFRecipes)
  Source/UFLIMasterworkLetterToggleMod.cs         (Mod + ModSettings)
  Source/MasterworkLetterToggle.cs                (契约校验 + 三个 Harmony Hook)
  Validation/Validation.csproj
  Validation/Program.cs                           (bind + 入口)
  Validation/Driver.cs                            (RED / GREEN)
  Validation/Drift.cs                             (三个 fail-closed 场景)
  Validation/validate.ps1
  README.md
  docs/troubleshooting-20261205.md
```

### 3.1 作用域与判定

```csharp
[ThreadStatic] private static int printerProductionDepth;
public static bool InPrinterProduction => printerProductionDepth > 0;
public static bool ShowLetters => Settings?.showMasterworkLetters ?? false;

// Prefix on Produce(Pawn)
__state = true; printerProductionDepth++;

// Finalizer on Produce(Pawn)
if (__state && printerProductionDepth > 0) printerProductionDepth--;

// Prefix on SendCraftNotification(Thing, Pawn)
return !InPrinterProduction || ShowLetters;
```

设计要点：

1. **不依赖** `Building_SuperWorkbench.AutoProductionDepth` / `InAutoProduction`（`internal`，随时可能改名）。即使 UFLI 未来把 `SendCraftNotification` 挪到 `Produce` 内其它位置，本补丁仍然覆盖。
2. `Finalizer` 只在自家 Prefix 真正执行过时递减（`bool __state`），异常、嵌套、其它 Mod 的 Prefix 抢先返回 `false` 都不会让计数泄漏或变负。
3. `[ThreadStatic]` 防止假想的非主线程调用污染主线程计数。
4. 只有 `SendCraftNotification` 在打印机作用域内且开关关闭时才返回 `false`；其它所有调用者原样放行。

### 3.2 契约校验（fail-closed）

```text
kindseal.ufli → assemblies.loadedAssemblies["UFRecipes"].GetType("UFRecipes.Building_SuperWorkbench")
  （仅 Mod 列表为空时才回退 AccessTools.TypeByName）
Produce:              instance, (Pawn) -> void
SendCraftNotification: static,  (Thing, Pawn) -> void
GetGizmos:            instance, () -> IEnumerable<Gizmo>（可选）
```

- 前两项任一不符：`Log.Error` + **0 个 Hook**（绝不会只打 `SendCraftNotification`）。
- `GetGizmos` 不符：`Log.Warning`，核心 Hook 与 Mod 设置继续生效（与 `UFLIDropProductAtFeet` 相同策略）。
- Harmony 安装过程中途抛异常：`UnpatchAll` 回滚本补丁全部 Hook。
- `Apply()` 幂等（`applied` 守卫），重复调用不会重复 Patch。

### 3.3 设置

`MasterworkLetterToggleSettings : ModSettings`

```csharp
public bool showMasterworkLetters;              // 默认 false
Scribe_Values.Look(ref showMasterworkLetters, "showMasterworkLetters", false);
```

Gizmo 的 `toggleAction` 直接翻转并 `settings.Write()`；`Settings == null` 时 `ShowLetters` 读作 `false`，点击为 no-op，不抛 NRE。

## 4. 离线 RED / GREEN / DRIFT

证据目录：`%TEMP%/opencode/ufli-masterwork-toggle-20261205/`

- `validation-bind.log`
- `validation-red.log`
- `validation-green.log`
- `validation-drift-missing-ufli.log`
- `validation-drift-bad-produce.log`
- `validation-drift-missing-gizmos.log`
- `bound/Assembly-CSharp.dll`、`bound/UFRecipes.dll`
- `fake-save/Config/...`（Scribe 往返测试写入的 QA 配置）

`bind` 用 Mono.Cecil 只改写 **QA 副本** 的 `UnityEngine*` 引用为游戏自带 `UnityStubs`，并清空 QA 副本里 `Verse.ModsConfig..cctor`，确保不会读写玩家真实配置。真实游戏与工坊 DLL 不写入。

### 4.1 RED（20 checks）

真实（未打补丁的）`Building_SuperWorkbench.Produce(Pawn)`，现场殖民者路径（`ResolveProductionWorker` 返回 `onSite` worker），完整执行：

```text
Produce → GenRecipe.MakeRecipeProducts → PostProcessProduct
        → GenerateQualityCreatedByPawn（harness 固定为杰作/传奇）
        → CompQuality.SetQuality → CompArt.JustCreatedBy
        → TaleRecorder.RecordTale → SendCraftNotification
        → LetterStack.ReceiveLetter
```

结果：

```text
RED: real Produce(Pawn) -> GenRecipe.MakeRecipeProducts -> PostProcessProduct
     -> QualityUtility.SendCraftNotification raised 2 blue letters
     (LetterCraftedMasterworkLabel, LetterCraftedLegendaryLabel);
     final qualities Excellent/Excellent prove the letter/quality mismatch.
```

同时断言：产物 1 件进入 `PendingProducts`；`CompArt` 作者被记录；`ApplyFixedQuality` 把最终品质改为 Excellent。

### 4.2 GREEN（64 checks）

应用真实补丁 DLL 后：

1. `Harmony.GetPatchInfo`：`Produce` 恰好 1 Prefix + 1 Finalizer，`SendCraftNotification` 恰好 1 Prefix，`GetGizmos` 恰好 1 Postfix；`Apply()` 调用两次不重复。
2. 默认关闭：杰作、传奇两次打印（及全自动投影 `FullAutoMode` + `ActiveCache.pawn` + `Produce(null)` 路径）各 1 件产物，**0 封蓝信**；最终品质仍为 Excellent；`CompArt` 作者仍为绑定殖民者；`TaleRecorder` 仍被调用。
3. 普通工作台（`GenRecipe.MakeRecipeProducts`，非打印机）→ 杰作蓝信 +1；直接 `SendCraftNotification` 传奇 → +1；开关关闭时依然如此。
4. 运行时打开：下一次 `Produce` 立刻 +1 封杰作蓝信；再关闭：下一次 `Produce` 立刻 0 封。
5. 异常安全：在 `MakeRecipeProducts` 状态机 `MoveNext` 注入异常 → `Produce` 捕获/抛出，`InPrinterProduction == false`；随后普通制造蓝信仍正常。
6. 嵌套：内层 `Produce`（深度 2）返回后外层仍处于作用域（`InPrinterProduction == true`），外层产物同样静默；关闭时 0 封，开启时 2 封；结束后计数归零。
7. 空值：`SendCraftNotification(null, worker)`、`SendCraftNotification(thingWithoutQuality, null)` 不抛、不发信。
8. Gizmo：真实 `Building_SuperWorkbench.GetGizmos()` 枚举通过 Harmony Postfix 追加 `Command_Toggle`；`isActive()` 跟随设置；点击立即翻转并写入；`Settings == null` 时不抛 NRE。
9. Scribe：`WriteModSettings` → `ReadModSettings` 往返保留 `false` / `true`；删除 `<showMasterworkLetters>` 节点后默认 `false`。
10. 全程无本补丁的 `Log.Error` / `Log.Warning`。

### 4.3 DRIFT（4 + 4 + 8 checks，各自独立进程）

| 场景             | 构造                                                                                   | 结果                                                           |
| ---------------- | -------------------------------------------------------------------------------------- | -------------------------------------------------------------- |
| `missing-ufli`   | 不加载 `UFRecipes`，`RunningMods` 为空                                                 | 0 Hook，`Log.Warning`                                          |
| `bad-produce`    | 动态合成 `UFRecipes.Building_SuperWorkbench`，只有 `Produce(int)`                      | 0 Hook，`Log.Error`，未半打 `SendCraftNotification`            |
| `missing-gizmos` | 合成类型有正确 `Produce(Pawn)`（内部调用真实 `SendCraftNotification`），无 `GetGizmos` | 恰好 3 个核心 Hook，`GetGizmos` 警告；关闭时 0 封、打开时 1 封 |

`bad-produce` 使用 `System.Reflection.Emit` 的 QA 专用动态程序集，不写盘、不进游戏。

## 5. 离线夹具透明说明

离线进程没有 Unity 主线程和完整游戏 UI。为使真实目标方法可执行，验证只在 QA 进程中替换以下边界：

- `Translator.Translate(string)` → 返回 key（无需语言数据库）；
- `LetterStack.ReceiveLetter(10 参数重载)` → 记录 `label` / `LetterDef` 后跳过，不触碰 UI/声音/归档；
- `QualityUtility.GenerateQualityCreatedByPawn(Pawn, SkillDef, bool)` → 返回固定的杰作/传奇（只用于确定性地驱动真实 `PostProcessProduct`）；
- `TaleRecorder.RecordTale` → 计数后跳过（Tale 数据库不在离线环境）；
- `CompArt.GenerateTitle` / `GenerateImageDescription` → 固定文案（原版需要 RulePack/语言数据）；
- `Find.ActiveLanguageWorker` → `LanguageWorker_English`（`Formatted` 需要 `PostProcessed`）；
- `Pawn.LabelShort` / `Pawn.NameFullColored` / `Thing.LabelShort` → 固定文案（避免未初始化的 Def/Stat）；
- `Thing.GetGizmos` / `Building.GetGizmos` → 空（UFLI 的 `GetGizmos` 仍真实执行到 `gizmoPanel` / 命令按钮 / 本补丁 Postfix）；
- `ThingOwner.NotifyAdded` → 跳过（离线产物没有 `Map` 注册/设计ation 清理）；
- `SkillRecord.TotallyDisabled` → `false`（假工人没有 `WorkTags` 数据）；
- `Faction.OfPlayer`、`DefOfHelper.EnsureInitializedInCtor`、`SoundStarter.PlayOneShotOnCamera` → 固定/忽略。

这些替换不写入真实 DLL，也不改变本补丁的判定逻辑；真实 `Produce`、`MakeRecipeProducts`、`PostProcessProduct`、`CompQuality.SetQuality`、`CompArt.JustCreatedBy`、`ApplyFixedQuality`、`BufferProduct` 和补丁 IL 全部实际执行。**它证明调用链与状态转换，不等同于游戏内表面 QA。**

## 6. 待办：游戏内表面验证

本次按边界要求**未部署**到 `RimWorld/Mods/`，也未改 `ModsConfig.xml`。下次由用户正常启动后建议：

1. 部署 `UFLIMasterworkLetterToggle` 到 `RimWorld/Mods/`，加载顺序放在 `brrainz.harmony`、`kindseal.ufli` 之后。
2. 读入带联合全息打印机的存档，选中打印机，确认底部出现「杰作蓝信」且默认未勾选。
3. 让打印机产出杰作/传奇：`Player.log` 不应出现 `LetterCraftedMasterworkLabel` / `LetterCraftedLegendaryLabel` 对应的蓝信。
4. 点击 Gizmo 勾选，下一次产出应恢复蓝信；再取消，下一次应再次静默。
5. 普通工作台手工制造杰作：蓝信必须始终正常。
6. 日志中应出现：

```text
[UFLI Masterwork Letter Toggle] Patched UFRecipes.Building_SuperWorkbench.Produce(Pawn)
and QualityUtility.SendCraftNotification; printer blue letters silenced by default.
```
