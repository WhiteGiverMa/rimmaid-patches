# 沃芬黑科 1.7 兼容与运行时修复（WolfeinBlackScienceCompatFix）

独立 sidecar 补丁，仅面向 RimWorld 1.7（Harmony 3）。依赖 `brrainz.harmony` 与 `WolfeinExpand.BlackScience`（工坊 `3717539116`），与已有 `WolfeinBlackScienceMeshCloneFix` 职责完全独立、不合并 `packageId`。无需修改工坊原文件或存档。

## 修复内容与根因

### 1. 枭研究与 DMS_Legion 钻井驳机深钻井 Harmony 3 Infix 冲突
- **现象**：同时加载 `WolfeinExpand.BlackScience` 与 `Srxf.DeadManSwitch.Legion`（`DMS_Legion`）时，启动报红字：`HarmonyException: Cannot select FieldRead RimWorld.WorkGiverDef::canBeDoneByMechs ... Found 0 matching operations`，随后 `BlackScience.JobGiver_Work_PawnCanUseWorkGiver_OwlResearchPatch` 被禁用，枭无法执行研究。
- **根因**：`DMS_Legion.JobGiver_Work_PawnCanUseWorkGiver_DrillingBargeDeepDrillPatch` 使用 Harmony 3 `[HarmonyInfix(typeof(WorkGiverDef), "canBeDoneByMechs", InnerTargetKind.FieldRead)]` 挂钩字段读取；Harmony 3 先执行普通 Transpiler 再执行 Infix，而 `BlackScience` 的 `OwlResearchPatch.Transpiler` 直接删掉了 `ldfld WorkGiverDef::canBeDoneByMechs` 指令，导致 Infix 找不到目标指令而整体失败。
- **修复**：在 `Mod` 构造阶段（早于 `StaticConstructorOnStartupUtility.CallAll`）旁路 `OwlResearchPatch.Transpiler` 保留原字段读取指令，并改用同款 Harmony 3 `HarmonyInfix(FieldRead canBeDoneByMechs)` Postfix 调用 `OwlResearchUtility.CanUseMechWorkGiver`，让枭研究与钻井驳机深钻井零红字共存。

### 2. 非枭机械体执行研究时 `OwlResearchUtility.LearnResearch` 空引用红字
- **现象**：工坊讨论区（2026-11-15）反馈，制造机等非枭机械体（`pawn.skills == null`）执行研究任务时每 tick 抛 `NullReferenceException`，栈顶为 `BlackScience.OwlResearchUtility.LearnResearch`。
- **根因**：`JobDriver_Research_ResearchTick_OwlNoExperiencePatch` 将研究经验调用重定向到 `OwlResearchUtility.LearnResearch`，而该方法在 `!BlackScienceMechs.IsOwl(pawn)` 分支直接调用 `pawn.skills.Learn(...)` 未判空。
- **修复**：为 `OwlResearchUtility.LearnResearch` 安装 Prefix，若 `pawn?.skills == null` 直接跳过返回 `false`，不影响正常人类与枭的行为。

### 3. `Projectile_Impact_ParryPatch` 遇到第三方改名参数的 `Projectile.Impact` 覆写时整类失效
- **现象**：工坊讨论区（2026-10-20、2026-12-15）反馈，加载【涅瓦莲－霜烬设计局 | Frost Ember Bureau】（`M0Bullet::Impact(Thing hit, bool blocked)`）或 `AnestheticGunMod2`（`AnestheticBullet::Impact(Thing thing, bool blockedByShield)`）等模组时，启动报 `Parameter "hitThing" not found`，导致整个 `Projectile_Impact_ParryPatch` 被禁用、深渊弹反全失效。
- **根因**：`Projectile_Impact_ParryPatch.TargetMethods()` 扫描所有 `Projectile` 子类的 `Impact(Thing, bool)`，但其 `Prefix(Projectile __instance, Thing hitThing)` 按参数名绑定而非按位置绑定。
- **修复**：在 `TargetMethods()` Postfix 中将第 0 个参数名不是 `hitThing` 的方法移出上游批量补丁列表，改由本 sidecar 使用 `[HarmonyArgument(0)] Thing hitThing` 位置绑定并直接委托给原 `Projectile_Impact_ParryPatch.Prefix`，既消除启动红字，又保留对这些第三方弹药的弹反生效。

## 触发依赖与上游更新退役条件

- **核验基准**：`WolfeinExpand.BlackScience` `modVersion 1015.2`（`1.7\Assemblies\BlackScience.dll`，`2026-11-16`），`Srxf.DeadManSwitch.Legion` `2.1.4`（`1.7\Assemblies\DMS_Legion.dll`，`2026-12-08`）。
- **自动降级 / 退役信号**：
  1. 上游将 `JobGiver_Work_PawnCanUseWorkGiver_OwlResearchPatch` 改为 Harmony 3 `HarmonyInfix`（不再存在 `Transpiler` 方法）时，项 1 自动跳过；
  2. 上游在 `OwlResearchUtility.LearnResearch` 中对 `pawn?.skills` 判空后，项 2 可退役（期间仍完全幂等安全）；
  3. 上游为 `Projectile_Impact_ParryPatch.Prefix` 的 `hitThing` 加上 `[HarmonyArgument(0)]` 后，项 3 自动跳过。
  - 当上述 3 项上游均已合入修复后，直接禁用并移除本 sidecar 即可，无需改动存档。

## 构建

```powershell
dotnet build Source/WolfeinBlackScienceCompatFix.csproj -c Release
```
