using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace WhiteGiver.UFLI.DropProductAtFeet;

public sealed class UFLIDropProductAtFeetMod : Mod
{
    public static DropProductAtFeetSettings? Settings { get; internal set; }

    public UFLIDropProductAtFeetMod(ModContentPack content) : base(content)
    {
        Settings = GetSettings<DropProductAtFeetSettings>();
        DropProductAtFeet.Apply();
    }

    public override string SettingsCategory() => "UFLIDropAtFeet.SettingsCategory".Translate();

    public override void DoSettingsWindowContents(Rect inRect)
    {
        if (Settings == null) return;

        Listing_Standard listing = new Listing_Standard();
        listing.Begin(inRect);
        listing.CheckboxLabeled("UFLIDropAtFeet.EnabledLabel".Translate(), ref Settings.dropAtFeet,
            "UFLIDropAtFeet.EnabledTooltip".Translate());
        listing.Gap(12f);
        listing.Label("UFLIDropAtFeet.SettingsDescription".Translate());
        listing.End();
    }
}

public sealed class DropProductAtFeetSettings : ModSettings
{
    public bool dropAtFeet = true;

    public override void ExposeData()
    {
        Scribe_Values.Look(ref dropAtFeet, "dropAtFeet", true);
    }
}

/// <summary>
/// Redirects UFLI's holographic-printer product delivery to the printer's interaction cell.
/// The upstream type is resolved at runtime, so this assembly never references or loads a
/// second copy of UFRecipes.dll.
/// </summary>
public static class DropProductAtFeet
{
    public const string HarmonyId = "whitegiver.ufli.dropproductatfeet";
    internal const string RequiredPackageId = "kindseal.ufli";
    private const string UpstreamAssemblyName = "UFRecipes";
    private const string UpstreamTypeName = "UFRecipes.Building_SuperWorkbench";
    private const string LogPrefix = "[UFLI Drop Product At Feet]";
    private const BindingFlags InstanceAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // DynamicMethod invoker: (bench instance, product) -> PlaceProductNear.
    // Avoids a compile-time UFRecipes reference while keeping a direct call with no boxing
    // of the product and no TargetInvocationException wrapping.
    private static Action<object, Thing>? placeProductNear;
    private static bool applied;

    private static Texture2D? gizmoIcon;
    private static bool gizmoIconResolved;

    public static bool Enabled => UFLIDropProductAtFeetMod.Settings?.dropAtFeet ?? true;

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

            MethodInfo? deliver = benchType.GetMethod(
                "DeliverProduct", InstanceAny, null, new[] { typeof(Thing) }, null);
            MethodInfo? near = benchType.GetMethod(
                "PlaceProductNear", InstanceAny, null, new[] { typeof(Thing) }, null);

            // Fail closed: validate the complete delivery contract before touching Harmony,
            // so a drifted method can never leave a half-patched printer.
            if (!IsExpectedDeliveryMethod(deliver) || !IsExpectedDeliveryMethod(near))
            {
                Log.Error($"{LogPrefix} {benchType.FullName}.DeliverProduct(Thing) or " +
                          $"PlaceProductNear(Thing) changed shape; no hooks installed. " +
                          "Revalidate this sidecar against the current UFLI build.");
                return;
            }

            // Building is the declared __instance type of the prefix; a non-Building
            // replacement type could not bind at all.
            if (!typeof(Building).IsAssignableFrom(benchType))
            {
                Log.Error($"{LogPrefix} {benchType.FullName} no longer derives from Verse.Building; " +
                          "no hooks installed. Revalidate this sidecar against the current UFLI build.");
                return;
            }

            Action<object, Thing>? nearInvoker = BuildPlaceProductNear(benchType, near!);
            if (nearInvoker == null)
            {
                Log.Error($"{LogPrefix} Could not compile the PlaceProductNear invoker; no hooks installed.");
                return;
            }

            Harmony harmony = new(HarmonyId);
            try
            {
                harmony.Patch(deliver!, prefix: new HarmonyMethod(
                    typeof(DropProductAtFeet), nameof(DeliverProductPrefix)));
            }
            catch (Exception exception)
            {
                harmony.UnpatchAll(HarmonyId);
                Log.Error($"{LogPrefix} Could not install the delivery hook: {exception}");
                return;
            }

            placeProductNear = nearInvoker;

            try
            {
                MethodInfo? gizmos = benchType.GetMethod(
                    "GetGizmos", InstanceAny | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (gizmos == null || !typeof(IEnumerable<Gizmo>).IsAssignableFrom(gizmos.ReturnType))
                {
                    Log.Warning($"{LogPrefix} GetGizmos() was not found or changed shape; " +
                                "delivery and the Mod settings toggle still work.");
                }
                else
                {
                    harmony.Patch(gizmos, postfix: new HarmonyMethod(
                        typeof(DropProductAtFeet), nameof(GetGizmosPostfix)));
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"{LogPrefix} Could not attach the printer toggle gizmo; " +
                            $"the Mod settings toggle remains available: {exception}");
            }

            Log.Message($"{LogPrefix} Patched {benchType.FullName}.DeliverProduct; " +
                        $"drop-at-feet={(Enabled ? "on" : "off")}.");
        }
        catch (Exception exception)
        {
            Log.Error($"{LogPrefix} Could not apply patch: {exception}");
        }
    }

    public static bool DeliverProductPrefix(Building __instance, Thing product)
    {
        if (!Enabled) return true;

        // Keep identity guards before delegating. From UFLI 2026-12-13, DeliverProduct and
        // PlaceProductNear are void; products remain owned by PendingProducts until
        // GenPlace.TryPlaceThing removes and spawns them, or stay pending if placement fails.
        if (__instance == null || product == null || product.Destroyed || __instance.Map == null)
        {
            return false;
        }

        Action<object, Thing>? place = placeProductNear;
        if (place == null)
        {
            Log.ErrorOnce($"{LogPrefix} PlaceProductNear invoker is unavailable; delivery skipped safely.", 365179991);
            return false;
        }

        // PlaceProductNear uses ThingPlaceMode.Near at InteractionCell. Vanilla's
        // InteractionCell falls back to Position when no interaction cell exists.
        place(__instance, product);
        return false;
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
            defaultLabel = "UFLIDropAtFeet.GizmoLabel".Translate(),
            defaultDesc = "UFLIDropAtFeet.GizmoDescription".Translate(),
            icon = GizmoIcon,
            isActive = () => Enabled,
            toggleAction = Toggle,
        };
    }

    private static void Toggle()
    {
        DropProductAtFeetSettings? settings = UFLIDropProductAtFeetMod.Settings;
        if (settings == null) return;
        settings.dropAtFeet = !settings.dropAtFeet;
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

    private static Action<object, Thing>? BuildPlaceProductNear(Type benchType, MethodInfo near)
    {
        try
        {
            var invoker = new DynamicMethod(
                "UFLIDropProductAtFeet.PlaceProductNear",
                typeof(void),
                new[] { typeof(object), typeof(Thing) },
                typeof(DropProductAtFeet).Module,
                skipVisibility: true);

            ILGenerator il = invoker.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, benchType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, near);
            il.Emit(OpCodes.Ret);

            return (Action<object, Thing>)invoker.CreateDelegate(typeof(Action<object, Thing>));
        }
        catch (Exception exception)
        {
            Log.Error($"{LogPrefix} Could not build the PlaceProductNear invoker: {exception}");
            return null;
        }
    }

    private static bool IsExpectedDeliveryMethod(MethodInfo? method)
    {
        if (method == null || method.IsStatic || method.IsAbstract || !method.IsPrivate) return false;
        if (method.ReturnType != typeof(void)) return false;
        ParameterInfo[] parameters = method.GetParameters();
        return parameters.Length == 1 && parameters[0].ParameterType == typeof(Thing);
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
                gizmoIcon = TexButton.Drop;
            }
            catch (Exception)
            {
                gizmoIcon = null;
            }

            return gizmoIcon;
        }
    }
}
