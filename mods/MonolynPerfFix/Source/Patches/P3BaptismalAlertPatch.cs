using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WhiteGiver.Monolyn.PerfFix;

/// <summary>
/// P3: Alert_insufficientLight.InsufficientFont walks every BuildingArtificial on every map just
/// to find the one or two baptismal fonts. This module keeps an exact font index (SpawnSetup adds,
/// DeSpawn removes) and rebuilds the alert's own result list from it. Contents are identical to
/// upstream; only the iteration order follows spawn order instead of the thing-group list.
/// </summary>
internal static class P3BaptismalAlertPatch
{
    internal const string Label = "P3 baptismal font alert";

    private static MethodInfo? fontGetter;
    private static PropertyInfo? fontProperty;
    private static FieldInfo? resultField;
    private static FieldInfo? insufficientLightField;
    private static MethodInfo? spawnSetup;
    private static MethodInfo? deSpawn;
    private static Func<object, bool>? insufficientLightGetter;

    internal static bool ContractOk()
    {
        fontProperty = MonolynReflection.PropertyGetter(
            MonolynReflection.AlertType,
            "InsufficientFont",
            typeof(List<Thing>),
            "P3 Alert_insufficientLight.InsufficientFont");
        fontGetter = fontProperty?.GetGetMethod(true);

        resultField = MonolynReflection.Field(
            MonolynReflection.AlertType,
            "insufficientLightResult",
            typeof(List<Thing>),
            false,
            "P3 Alert_insufficientLight.insufficientLightResult");

        insufficientLightField = MonolynReflection.Field(
            MonolynReflection.BaptismalFontType,
            "insufficientLight",
            typeof(bool),
            false,
            "P3 Building_BaptismalFont.insufficientLight");

        spawnSetup = MonolynReflection.Method(
            MonolynReflection.BaptismalFontType,
            "SpawnSetup",
            new[] { typeof(Map), typeof(bool) },
            false,
            typeof(void),
            "P3 Building_BaptismalFont.SpawnSetup");
        deSpawn = MonolynReflection.Method(
            MonolynReflection.BaptismalFontType,
            "DeSpawn",
            new[] { typeof(DestroyMode) },
            false,
            typeof(void),
            "P3 Building_BaptismalFont.DeSpawn");

        if (insufficientLightField != null)
        {
            try
            {
                insufficientLightGetter = Reflect.FieldGetter<bool>(insufficientLightField);
            }
            catch (Exception exception)
            {
                MonolynPerfFix.Warn("P3 could not compile insufficientLight accessor: " + exception.Message);
                insufficientLightGetter = null;
            }
        }

        return MonolynReflection.AlertType != null
            && MonolynReflection.BaptismalFontType != null
            && fontGetter != null
            && resultField != null
            && insufficientLightField != null
            && insufficientLightGetter != null
            && spawnSetup != null
            && deSpawn != null;
    }

    internal static bool Install(Harmony harmony)
    {
        int installed = 0;
        installed += TryPatch(harmony, fontGetter, "P3 InsufficientFont", new HarmonyMethod(typeof(P3BaptismalAlertPatch), nameof(InsufficientFontPrefix)));
        installed += TryPatch(harmony, spawnSetup, "P3 font SpawnSetup registry", postfix: new HarmonyMethod(typeof(P3BaptismalAlertPatch), nameof(SpawnSetupPostfix)));
        installed += TryPatch(harmony, deSpawn, "P3 font DeSpawn registry", postfix: new HarmonyMethod(typeof(P3BaptismalAlertPatch), nameof(DeSpawnPostfix)));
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
        if (__instance != null && MonolynReflection.BaptismalFontType != null
            && MonolynReflection.BaptismalFontType.IsInstanceOfType(__instance))
        {
            BaptismalFontRegistry.Register(__instance);
        }
    }

    internal static void DeSpawnPostfix(Thing __instance)
    {
        if (__instance != null)
        {
            BaptismalFontRegistry.Unregister(__instance);
        }
    }

    internal static bool InsufficientFontPrefix(Alert __instance, ref List<Thing> __result)
    {
        if (__instance == null || resultField == null || insufficientLightGetter == null)
        {
            return true;
        }

        if (resultField.GetValue(__instance) is not List<Thing> result)
        {
            return true;
        }

        result.Clear();
        IReadOnlyList<Thing> entries = BaptismalFontRegistry.Entries;
        for (int i = 0; i < entries.Count; i++)
        {
            Thing? font = entries[i];
            if (font == null || font.Destroyed || !font.Spawned || font.Map == null)
            {
                continue;
            }

            if (insufficientLightGetter(font))
            {
                result.Add(font);
            }
        }

        __result = result;
        return false;
    }
}
