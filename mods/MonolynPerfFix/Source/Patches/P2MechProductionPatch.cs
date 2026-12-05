using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WhiteGiver.Monolyn.PerfFix;

/// <summary>
/// P2: Mechanitor bandwidth checks walk every colonist building on every map and build LINQ
/// lists, although at most a handful of Building_ConstructFormators ever exist. This module
/// indexes live formators (zero LINQ, zero List of buildings, no per-tick stale cache: the live
/// recipe/tunedTo fields are read on every call) and answers both upstream helpers directly.
/// </summary>
internal static class P2MechProductionPatch
{
    internal const string Label = "P2 mech production index";

    private static FieldInfo? recipeField;
    private static FieldInfo? recipeThingField;
    private static FieldInfo? tunedToField;
    private static MethodInfo? activeProduction;
    private static MethodInfo? activeProductionCount;
    private static MethodInfo? spawnSetup;
    private static MethodInfo? destroy;

    internal static bool ContractOk()
    {
        recipeField = MonolynReflection.Field(FormatorBaseType(), "recipe", MonolynReflection.RecipeType, false, "P2 Building_MonolynProducer.recipe");
        recipeThingField = MonolynReflection.Field(MonolynReflection.RecipeType, "thing", typeof(ThingDef), false, "P2 MonolynRecipeDef.thing");
        tunedToField = MonolynReflection.Field(MonolynReflection.OverseerType, "tunedTo", typeof(Pawn), false, "P2 CompFormatorOverseer.tunedTo");

        activeProduction = MonolynReflection.Method(
            MonolynReflection.UtilityType,
            "ActiveMechProduction",
            new[] { typeof(Pawn) },
            true,
            typeof(List<ThingDef>),
            "P2 MonolynUtility.ActiveMechProduction");
        activeProductionCount = MonolynReflection.Method(
            MonolynReflection.UtilityType,
            "ActiveMechProductionCount",
            new[] { typeof(Pawn) },
            true,
            typeof(float),
            "P2 MonolynUtility.ActiveMechProductionCount");

        spawnSetup = MonolynReflection.Method(
            FormatorBaseType(),
            "SpawnSetup",
            new[] { typeof(Map), typeof(bool) },
            false,
            typeof(void),
            "P2 Building_MonolynProducer.SpawnSetup");
        destroy = MonolynReflection.Method(
            FormatorBaseType(),
            "Destroy",
            new[] { typeof(DestroyMode) },
            false,
            typeof(void),
            "P2 Building_MonolynProducer.Destroy");

        return MonolynReflection.FormatorType != null
            && MonolynReflection.OverseerType != null
            && MonolynReflection.RecipeType != null
            && recipeField != null
            && recipeThingField != null
            && tunedToField != null
            && activeProduction != null
            && activeProductionCount != null
            && spawnSetup != null
            && destroy != null;
    }

    private static Type? FormatorBaseType() => MonolynReflection.ResolveType("ASEL.Building_MonolynProducer");

    internal static bool Install(Harmony harmony)
    {
        int installed = 0;
        installed += TryPatch(harmony, activeProduction, "P2 ActiveMechProduction", new HarmonyMethod(typeof(P2MechProductionPatch), nameof(ActiveMechProductionPrefix)));
        installed += TryPatch(harmony, activeProductionCount, "P2 ActiveMechProductionCount", new HarmonyMethod(typeof(P2MechProductionPatch), nameof(ActiveMechProductionCountPrefix)));
        installed += TryPatch(harmony, spawnSetup, "P2 SpawnSetup registry", postfix: new HarmonyMethod(typeof(P2MechProductionPatch), nameof(SpawnSetupPostfix)));
        installed += TryPatch(harmony, destroy, "P2 Destroy registry", postfix: new HarmonyMethod(typeof(P2MechProductionPatch), nameof(DestroyPostfix)));
        return installed > 0;
    }

    private static int TryPatch(Harmony harmony, MethodInfo? target, string label, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null)
    {
        if (target == null)
        {
            MonolynPerfFix.Warn(label + " patch skipped: target missing.");
            return 0;
        }

        try
        {
            harmony.Patch(target, prefix: prefix, postfix: postfix);
            return 1;
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " could not patch " + label + ": " + exception);
            return 0;
        }
    }

    internal static void SpawnSetupPostfix(Thing __instance)
    {
        if (__instance != null && MonolynReflection.FormatorType != null && MonolynReflection.FormatorType.IsInstanceOfType(__instance))
        {
            FormatorRegistry.Register(__instance);
        }
    }

    internal static void DestroyPostfix(Thing __instance)
    {
        if (__instance != null)
        {
            FormatorRegistry.Unregister(__instance);
        }
    }

    internal static bool ActiveMechProductionPrefix(Pawn pawn, ref List<ThingDef> __result)
    {
        if (!Ready())
        {
            return true;
        }

        List<ThingDef> result = new();
        AppendProduction(pawn, result);
        __result = result;
        return false;
    }

    internal static bool ActiveMechProductionCountPrefix(Pawn pawn, ref float __result)
    {
        if (!Ready())
        {
            return true;
        }

        float sum = 0f;
        IReadOnlyList<Thing> entries = FormatorRegistry.Entries;
        for (int i = 0; i < entries.Count; i++)
        {
            Thing? formator = entries[i];
            if (!Matches(formator, pawn))
            {
                continue;
            }

            ThingDef? product = ProductOf(formator!);
            if (product != null)
            {
                sum += StatExtension.GetStatValueAbstract(product, StatDefOf.BandwidthCost, null);
            }
        }

        __result = sum;
        return false;
    }

    private static void AppendProduction(Pawn pawn, List<ThingDef> result)
    {
        IReadOnlyList<Thing> entries = FormatorRegistry.Entries;
        for (int i = 0; i < entries.Count; i++)
        {
            Thing? formator = entries[i];
            if (!Matches(formator, pawn))
            {
                continue;
            }

            ThingDef? product = ProductOf(formator!);
            if (product != null)
            {
                result.Add(product);
            }
        }
    }

    private static bool Ready()
    {
        if (recipeField == null || recipeThingField == null || tunedToField == null
            || MonolynReflection.FormatorType == null || MonolynReflection.OverseerType == null)
        {
            return false;
        }

        FormatorRegistry.PruneIfNeeded();
        return true;
    }

    /// <summary>Mirrors the audited filter: live colonist formator tuned to the pawn with a recipe.</summary>
    private static bool Matches(Thing? formator, Pawn pawn)
    {
        if (formator == null || formator.Destroyed || !formator.Spawned)
        {
            return false;
        }

        ThingDef? def = formator.def;
        if (def == null || def.thingClass != MonolynReflection.FormatorType)
        {
            return false;
        }

        if (!MonolynReflection.FormatorType!.IsInstanceOfType(formator))
        {
            return false;
        }

        if (formator.Faction != Faction.OfPlayer)
        {
            return false;
        }

        ThingComp? overseer = TryGetComp(formator, MonolynReflection.OverseerType!);
        if (overseer == null || !ReferenceEquals(tunedToField!.GetValue(overseer), pawn))
        {
            return false;
        }

        return recipeField!.GetValue(formator) != null;
    }

    private static ThingDef? ProductOf(Thing formator)
    {
        object? recipe = recipeField!.GetValue(formator);
        return recipe == null ? null : recipeThingField!.GetValue(recipe) as ThingDef;
    }

    private static ThingComp? TryGetComp(Thing thing, Type compType)
    {
        if (thing is not ThingWithComps withComps)
        {
            return null;
        }

        List<ThingComp>? comps = withComps.AllComps;
        if (comps == null)
        {
            return null;
        }

        for (int i = 0; i < comps.Count; i++)
        {
            ThingComp? comp = comps[i];
            if (comp != null && compType.IsInstanceOfType(comp))
            {
                return comp;
            }
        }

        return null;
    }
}
