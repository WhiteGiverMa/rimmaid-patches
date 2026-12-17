using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace WhiteGiver.UFLI.MasterworkLetterToggle;

/// <summary>
/// Silences (or restores) vanilla Masterwork/Legendary craft blue letters produced by
/// UFLI's holographic printer <c>UFRecipes.Building_SuperWorkbench.Produce(Pawn)</c>.
///
/// The whole printer production call is wrapped with a depth counter owned by this
/// sidecar, so suppression never depends on UFLI's internal <c>AutoProductionDepth</c>
/// and can never leak into normal colonist crafting at regular workbenches.
/// </summary>
public static class MasterworkLetterToggle
{
    public const string HarmonyId = "whitegiver.ufli.masterworklettertoggle";
    internal const string RequiredPackageId = "kindseal.ufli";
    private const string UpstreamAssemblyName = "UFRecipes";
    private const string UpstreamTypeName = "UFRecipes.Building_SuperWorkbench";
    private const string LogPrefix = "[UFLI Masterwork Letter Toggle]";
    private const BindingFlags InstanceAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static bool applied;

    // Per-thread so a hypothetical off-main-thread Produce can never unbalance the main thread.
    [ThreadStatic]
    private static int printerProductionDepth;

    private static Texture2D? gizmoIcon;
    private static bool gizmoIconResolved;

    /// <summary>True while a real UFLI printer <c>Produce(Pawn)</c> frame is active on this thread.</summary>
    public static bool InPrinterProduction => printerProductionDepth > 0;

    /// <summary>True when printer Masterwork/Legendary blue letters should be emitted.</summary>
    public static bool ShowLetters => UFLIMasterworkLetterToggleMod.Settings?.showMasterworkLetters ?? false;

    public static void Apply()
    {
        if (applied) return;
        applied = true;

        try
        {
            if (!TryResolveUpstream(out Type? benchType) || benchType == null)
            {
                Log.Warning($"{LogPrefix} {UpstreamTypeName} was not found (UFLI missing or not loaded); no hooks installed.");
                return;
            }

            MethodInfo? produce = benchType.GetMethod("Produce", InstanceAny, null, new[] { typeof(Pawn) }, null);
            MethodInfo? notification = AccessTools.Method(
                typeof(QualityUtility),
                nameof(QualityUtility.SendCraftNotification),
                new[] { typeof(Thing), typeof(Pawn) });

            // Fail closed: validate the complete core contract before touching Harmony,
            // so a drifted Produce signature can never leave a half-installed suppression.
            if (!IsExpectedProduce(produce) || !IsExpectedNotification(notification))
            {
                Log.Error($"{LogPrefix} {benchType.FullName}.Produce(Pawn) or " +
                          $"QualityUtility.SendCraftNotification(Thing, Pawn) changed shape; no hooks installed. " +
                          "Revalidate this sidecar against the current UFLI build.");
                return;
            }

            Harmony harmony = new(HarmonyId);
            try
            {
                harmony.Patch(produce,
                    prefix: new HarmonyMethod(typeof(MasterworkLetterToggle), nameof(ProducePrefix)),
                    finalizer: new HarmonyMethod(typeof(MasterworkLetterToggle), nameof(ProduceFinalizer)));
                harmony.Patch(notification,
                    prefix: new HarmonyMethod(typeof(MasterworkLetterToggle), nameof(SendCraftNotificationPrefix)));
            }
            catch (Exception exception)
            {
                harmony.UnpatchAll(HarmonyId);
                Log.Error($"{LogPrefix} Could not install the core letter hook: {exception}");
                return;
            }

            MethodInfo? gizmos = benchType.GetMethod("GetGizmos", InstanceAny, null, Type.EmptyTypes, null);
            if (gizmos == null || !typeof(IEnumerable<Gizmo>).IsAssignableFrom(gizmos.ReturnType))
            {
                Log.Warning($"{LogPrefix} GetGizmos() was not found or changed shape; " +
                            "printer suppression still works and the Mod settings toggle remains available.");
            }
            else
            {
                try
                {
                    harmony.Patch(gizmos,
                        postfix: new HarmonyMethod(typeof(MasterworkLetterToggle), nameof(GetGizmosPostfix)));
                }
                catch (Exception exception)
                {
                    Log.Warning($"{LogPrefix} Could not attach the printer gizmo; " +
                                $"the Mod settings toggle remains available: {exception}");
                }
            }

            Log.Message($"{LogPrefix} Patched {benchType.FullName}.Produce(Pawn) and " +
                        $"QualityUtility.SendCraftNotification; printer blue letters {(ShowLetters ? "enabled" : "silenced")} by default.");
        }
        catch (Exception exception)
        {
            Log.Error($"{LogPrefix} Could not apply patch: {exception}");
        }
    }

    /// <summary>
    /// Harmony prefix on <c>Building_SuperWorkbench.Produce(Pawn)</c>: opens the printer scope.
    /// <paramref name="__state"/> makes the finalizer decrement only when this prefix actually ran.
    /// </summary>
    public static void ProducePrefix(ref bool __state)
    {
        __state = true;
        printerProductionDepth++;
    }

    /// <summary>
    /// Harmony finalizer on <c>Produce(Pawn)</c>: closes the printer scope even when the
    /// printer (or <c>GenRecipe.MakeRecipeProducts</c>) throws. Never swallows exceptions.
    /// </summary>
    public static Exception? ProduceFinalizer(bool __state, Exception? __exception)
    {
        if (__state && printerProductionDepth > 0)
        {
            printerProductionDepth--;
        }

        return __exception;
    }

    /// <summary>
    /// Harmony prefix on <c>QualityUtility.SendCraftNotification(Thing, Pawn)</c>.
    /// Returns false only for a silenced printer production frame; every other caller keeps
    /// vanilla behaviour untouched.
    /// </summary>
    public static bool SendCraftNotificationPrefix()
    {
        return !InPrinterProduction || ShowLetters;
    }

    public static IEnumerable<Gizmo> GetGizmosPostfix(IEnumerable<Gizmo> __result)
    {
        if (__result != null)
        {
            foreach (Gizmo gizmo in __result)
            {
                yield return gizmo;
            }
        }

        yield return new Command_Toggle
        {
            defaultLabel = "UFLIMasterworkLetterToggle.GizmoLabel".Translate(),
            defaultDesc = "UFLIMasterworkLetterToggle.GizmoDescription".Translate(),
            icon = GizmoIcon,
            isActive = () => ShowLetters,
            toggleAction = Toggle,
        };
    }

    internal static void Toggle()
    {
        MasterworkLetterToggleSettings? settings = UFLIMasterworkLetterToggleMod.Settings;
        if (settings == null) return;

        settings.showMasterworkLetters = !settings.showMasterworkLetters;
        settings.Write();
    }

    /// <summary>
    /// Resolves the already-loaded UFLI type through its content pack, never by loading a
    /// second copy of UFRecipes.dll. The AppDomain fallback only runs for isolated harnesses
    /// with an empty mod list.
    /// </summary>
    private static bool TryResolveUpstream(out Type? benchType)
    {
        benchType = null;

        foreach (ModContentPack mod in LoadedModManager.RunningMods)
        {
            if (!string.Equals(mod.PackageId, RequiredPackageId, StringComparison.OrdinalIgnoreCase)) continue;
            if (mod.assemblies == null) continue;

            foreach (Assembly assembly in mod.assemblies.loadedAssemblies)
            {
                string? assemblyName = assembly.GetName().Name;
                if (!string.Equals(assemblyName, UpstreamAssemblyName, StringComparison.Ordinal)) continue;

                benchType = assembly.GetType(UpstreamTypeName, throwOnError: false);
                if (benchType != null) return true;
            }
        }

        if (LoadedModManager.RunningModsListForReading.Count == 0)
        {
            benchType = AccessTools.TypeByName(UpstreamTypeName);
        }

        return benchType != null;
    }

    private static bool IsExpectedProduce(MethodInfo? method)
    {
        if (method == null || method.IsStatic || method.IsAbstract || method.ReturnType != typeof(void)) return false;
        ParameterInfo[] parameters = method.GetParameters();
        return parameters.Length == 1 && parameters[0].ParameterType == typeof(Pawn);
    }

    private static bool IsExpectedNotification(MethodInfo? method)
    {
        if (method == null || !method.IsStatic || method.ReturnType != typeof(void)) return false;
        ParameterInfo[] parameters = method.GetParameters();
        return parameters.Length == 2
               && parameters[0].ParameterType == typeof(Thing)
               && parameters[1].ParameterType == typeof(Pawn);
    }

    /// <summary>
    /// Lazy, exception-free icon lookup. Never touches ContentFinder from a static field
    /// initializer and skips texture loading entirely outside Unity's main thread.
    /// </summary>
    private static Texture2D? GizmoIcon
    {
        get
        {
            if (gizmoIconResolved) return gizmoIcon;
            if (!UnityData.IsInMainThread) return null;

            gizmoIconResolved = true;
            try
            {
                gizmoIcon = ContentFinder<Texture2D>.Get("UI/Letters/LetterUnopened", false) ?? TexButton.Info;
            }
            catch (Exception)
            {
                gizmoIcon = null;
            }

            return gizmoIcon;
        }
    }
}
