using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WhiteGiver.WolfeinBlackScienceCompatFix;

public sealed class WolfeinBlackScienceCompatFixMod : Mod
{
    internal const string HarmonyId = "whitegiver.wolfeinblackscience.compatfix";

    internal static Harmony? SharedHarmony { get; private set; }
    private static Func<WorkGiverDef, Pawn, bool>? s_canUseMechWorkGiver;
    private static Func<Projectile, Thing, bool>? s_parryPrefix;

    public WolfeinBlackScienceCompatFixMod(ModContentPack content) : base(content)
    {
        var harmony = new Harmony(HarmonyId);
        SharedHarmony = harmony;

        // Runs during LoadedModManager.LoadAllActiveMods, BEFORE StaticConstructorOnStartupUtility.CallAll()
        // invokes BlackScience.Core.BlackScienceStartup..cctor() and DMS_Legion.HarmonyPatches..cctor().
        InstallOwlResearchInfixCompat(harmony);
        InstallOwlResearchLearnNullGuard(harmony);
        InstallParryImpactParameterCompat(harmony);
    }

    private static void InstallOwlResearchInfixCompat(Harmony harmony)
    {
        Type? owlPatchType = AccessTools.TypeByName("BlackScience.JobGiver_Work_PawnCanUseWorkGiver_OwlResearchPatch");
        Type? owlUtilType = AccessTools.TypeByName("BlackScience.OwlResearchUtility");
        if (owlPatchType == null || owlUtilType == null)
        {
            Log.Message($"[{HarmonyId}] Upstream OwlResearchPatch or OwlResearchUtility not found; skipping Owl research Infix compat.");
            return;
        }

        MethodInfo? upstreamTranspiler = AccessTools.Method(owlPatchType, "Transpiler");
        if (upstreamTranspiler == null)
        {
            Log.Message($"[{HarmonyId}] Upstream OwlResearchPatch no longer uses a Transpiler; skipping Owl research Infix compat.");
            return;
        }

        MethodInfo? canUseMethod = AccessTools.Method(
            owlUtilType,
            "CanUseMechWorkGiver",
            new[] { typeof(WorkGiverDef), typeof(Pawn) });
        if (canUseMethod == null)
        {
            Log.Warning($"[{HarmonyId}] OwlResearchUtility.CanUseMechWorkGiver(WorkGiverDef, Pawn) not found; skipping Owl research Infix compat.");
            return;
        }

        try
        {
            s_canUseMechWorkGiver = (Func<WorkGiverDef, Pawn, bool>)Delegate.CreateDelegate(
                typeof(Func<WorkGiverDef, Pawn, bool>),
                canUseMethod);

            harmony.Patch(
                upstreamTranspiler,
                prefix: new HarmonyMethod(typeof(WolfeinBlackScienceCompatFixMod), nameof(BypassOwlResearchTranspilerPrefix)));

            harmony.CreateClassProcessor(typeof(OwlResearchInfixPatch)).Patch();
            Log.Message($"[{HarmonyId}] Replaced OwlResearchPatch transpiler with Harmony 3 Infix on WorkGiverDef.canBeDoneByMechs.");
        }
        catch (Exception ex)
        {
            Log.Error($"[{HarmonyId}] Failed to install Owl research Infix compat: {ex}");
        }
    }

    private static bool BypassOwlResearchTranspilerPrefix(
        IEnumerable<CodeInstruction> instructions,
        ref IEnumerable<CodeInstruction> __result)
    {
        __result = instructions;
        return false;
    }

    [HarmonyPatch(typeof(JobGiver_Work), "PawnCanUseWorkGiver", new[] { typeof(Pawn), typeof(WorkGiver) })]
    private static class OwlResearchInfixPatch
    {
        [HarmonyInfix(typeof(WorkGiverDef), nameof(WorkGiverDef.canBeDoneByMechs), InnerTargetKind.FieldRead)]
        [HarmonyPostfix]
        private static void Postfix(WorkGiverDef? __instance, [HarmonyOuter] Pawn? pawn, ref bool __result)
        {
            if (!__result && __instance != null && pawn != null && s_canUseMechWorkGiver != null)
            {
                if (s_canUseMechWorkGiver(__instance, pawn))
                {
                    __result = true;
                }
            }
        }
    }

    private static void InstallOwlResearchLearnNullGuard(Harmony harmony)
    {
        Type? owlUtilType = AccessTools.TypeByName("BlackScience.OwlResearchUtility");
        if (owlUtilType == null)
        {
            return;
        }

        MethodInfo? learnMethod = AccessTools.Method(
            owlUtilType,
            "LearnResearch",
            new[] { typeof(Pawn), typeof(SkillDef), typeof(float), typeof(bool), typeof(bool) });
        if (learnMethod == null)
        {
            Log.Message($"[{HarmonyId}] OwlResearchUtility.LearnResearch not found; skipping null-skills guard.");
            return;
        }

        try
        {
            harmony.Patch(
                learnMethod,
                prefix: new HarmonyMethod(typeof(WolfeinBlackScienceCompatFixMod), nameof(LearnResearchNullSkillsPrefix)));
            Log.Message($"[{HarmonyId}] Installed null-skills guard on OwlResearchUtility.LearnResearch.");
        }
        catch (Exception ex)
        {
            Log.Error($"[{HarmonyId}] Failed to install OwlResearchUtility.LearnResearch null guard: {ex}");
        }
    }

    private static bool LearnResearchNullSkillsPrefix(Pawn? pawn)
    {
        return pawn?.skills != null;
    }

    private static void InstallParryImpactParameterCompat(Harmony harmony)
    {
        Type? parryPatchType = AccessTools.TypeByName("BlackScience.Projectile_Impact_ParryPatch");
        if (parryPatchType == null)
        {
            return;
        }

        MethodInfo? targetMethodsMethod = AccessTools.Method(parryPatchType, "TargetMethods");
        MethodInfo? prefixMethod = AccessTools.Method(
            parryPatchType,
            "Prefix",
            new[] { typeof(Projectile), typeof(Thing) });
        if (targetMethodsMethod == null || prefixMethod == null)
        {
            Log.Message($"[{HarmonyId}] Projectile_Impact_ParryPatch signature changed; skipping parameter-name compat.");
            return;
        }

        ParameterInfo[] prefixParams = prefixMethod.GetParameters();
        if (prefixParams.Length == 2 && prefixParams[1].GetCustomAttribute<HarmonyArgument>() != null)
        {
            Log.Message($"[{HarmonyId}] Upstream Projectile_Impact_ParryPatch already uses [HarmonyArgument]; skipping parameter-name compat.");
            return;
        }

        try
        {
            s_parryPrefix = (Func<Projectile, Thing, bool>)Delegate.CreateDelegate(
                typeof(Func<Projectile, Thing, bool>),
                prefixMethod);

            harmony.Patch(
                targetMethodsMethod,
                postfix: new HarmonyMethod(typeof(WolfeinBlackScienceCompatFixMod), nameof(FilterNonStandardParryTargetsPostfix)));
            Log.Message($"[{HarmonyId}] Installed positional-parameter compat for Projectile_Impact_ParryPatch.");
        }
        catch (Exception ex)
        {
            Log.Error($"[{HarmonyId}] Failed to install Projectile_Impact_ParryPatch compat: {ex}");
        }
    }

    private static IEnumerable<MethodBase> FilterNonStandardParryTargetsPostfix(IEnumerable<MethodBase> __result)
    {
        var nonStandardTargets = new List<MethodBase>();
        foreach (MethodBase method in __result)
        {
            ParameterInfo[] parameters = method.GetParameters();
            if (parameters.Length >= 1 && string.Equals(parameters[0].Name, "hitThing", StringComparison.Ordinal))
            {
                yield return method;
            }
            else
            {
                nonStandardTargets.Add(method);
            }
        }

        if (nonStandardTargets.Count == 0 || SharedHarmony == null || s_parryPrefix == null)
        {
            yield break;
        }

        var positionalPrefix = new HarmonyMethod(
            typeof(WolfeinBlackScienceCompatFixMod),
            nameof(ParryImpactPositionalPrefix))
        {
            priority = Priority.First,
        };

        int patchedCount = 0;
        foreach (MethodBase method in nonStandardTargets)
        {
            try
            {
                SharedHarmony.Patch(method, prefix: positionalPrefix);
                patchedCount++;
            }
            catch (Exception ex)
            {
                Log.Warning($"[{HarmonyId}] Could not apply positional Abyss parry prefix to {method.DeclaringType?.FullName}.{method.Name}: {ex.Message}");
            }
        }

        if (patchedCount > 0)
        {
            Log.Message($"[{HarmonyId}] Patched {patchedCount} third-party Projectile.Impact override(s) with non-standard parameter names using positional binding.");
        }
    }

    private static bool ParryImpactPositionalPrefix(Projectile __instance, [HarmonyArgument(0)] Thing hitThing)
    {
        return s_parryPrefix == null || s_parryPrefix(__instance, hitThing);
    }
}
