using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace WhiteGiver.GravshipLandingMapSize;

public static class GravshipLandingPatches
{
    public const string HarmonyId = "whitegiver.odyssey.gravshiplandingmapsize";
    private const string LogPrefix = "[GravshipLandingMapSize]";

    private static bool applied;
    internal static bool ArriveNewMapPatched { get; private set; }

    private static readonly AccessTools.FieldRef<TilePicker, bool>? ShowNextButtonRef =
        CreateBoolFieldRef("showNextButton");
    private static readonly AccessTools.FieldRef<TilePicker, bool>? ShowRandomButtonRef =
        CreateBoolFieldRef("showRandomButton");
    private static readonly AccessTools.FieldRef<TilePicker, bool>? CanCancelRef =
        CreateBoolFieldRef("canCancel");

    private static AccessTools.FieldRef<TilePicker, bool>? CreateBoolFieldRef(string fieldName)
    {
        FieldInfo? field = AccessTools.Field(typeof(TilePicker), fieldName);
        return field != null && field.FieldType == typeof(bool)
            ? AccessTools.FieldRefAccess<TilePicker, bool>(field)
            : null;
    }

    public static void Apply()
    {
        if (applied)
        {
            return;
        }

        applied = true;

        try
        {
            MethodInfo? arriveNewMap = AccessTools.Method(typeof(GravshipUtility), nameof(GravshipUtility.ArriveNewMap), new[] { typeof(Gravship) });
            MethodInfo? startChoosing = AccessTools.Method(typeof(CompPilotConsole), nameof(CompPilotConsole.StartChoosingDestination_NewTemp), new[] { typeof(bool) });
            MethodInfo? tilePickerOnGui = AccessTools.Method(typeof(TilePicker), nameof(TilePicker.TileSelectorOnGUI), Type.EmptyTypes);
            MethodInfo? stopTargeting = AccessTools.Method(typeof(TilePicker), nameof(TilePicker.StopTargeting), Type.EmptyTypes);
            MethodInfo? stopTargetingInt = AccessTools.Method(typeof(TilePicker), "StopTargetingInt", Type.EmptyTypes);
            MethodInfo? initiateTakeoff = AccessTools.Method(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateTakeoff), new[] { typeof(Building_GravEngine), typeof(PlanetTile) });
            MethodInfo? generateGravship = AccessTools.Method(typeof(GravshipUtility), nameof(GravshipUtility.GenerateGravship), new[] { typeof(Building_GravEngine) });
            MethodInfo? landingEnded = AccessTools.Method(typeof(WorldComponent_GravshipController), "LandingEnded", Type.EmptyTypes);

            if (arriveNewMap == null || startChoosing == null || tilePickerOnGui == null || stopTargeting == null || stopTargetingInt == null || initiateTakeoff == null || generateGravship == null)
            {
                Log.Error($"{LogPrefix} Expected Odyssey gravship methods were not found; patch skipped. RimWorld may have updated.");
                return;
            }

            Harmony harmony = new Harmony(HarmonyId);

            ArriveNewMapPatched = false;
            harmony.Patch(
                arriveNewMap,
                transpiler: new HarmonyMethod(typeof(GravshipLandingPatches), nameof(ArriveNewMapTranspiler)),
                postfix: new HarmonyMethod(typeof(GravshipLandingPatches), nameof(ArriveNewMapPostfix)));

            if (!ArriveNewMapPatched)
            {
                harmony.Unpatch(arriveNewMap, HarmonyPatchType.All, HarmonyId);
                Log.Error($"{LogPrefix} WorldInfo.initialMapSize anchor in GravshipUtility.ArriveNewMap did not match; patch aborted safely.");
                return;
            }

            harmony.Patch(
                startChoosing,
                postfix: new HarmonyMethod(typeof(GravshipLandingPatches), nameof(StartChoosingDestinationPostfix)));

            harmony.Patch(
                tilePickerOnGui,
                postfix: new HarmonyMethod(typeof(GravshipLandingPatches), nameof(TileSelectorOnGuiPostfix)));

            harmony.Patch(
                stopTargeting,
                prefix: new HarmonyMethod(typeof(GravshipLandingPatches), nameof(StopTargetingPrefix)));

            harmony.Patch(
                stopTargetingInt,
                postfix: new HarmonyMethod(typeof(GravshipLandingPatches), nameof(StopTargetingIntPostfix)));

            harmony.Patch(
                initiateTakeoff,
                prefix: new HarmonyMethod(typeof(GravshipLandingPatches), nameof(InitiateTakeoffPrefix)));

            harmony.Patch(
                generateGravship,
                postfix: new HarmonyMethod(typeof(GravshipLandingPatches), nameof(GenerateGravshipPostfix)));

            if (landingEnded != null)
            {
                harmony.Patch(
                    landingEnded,
                    prefix: new HarmonyMethod(typeof(GravshipLandingPatches), nameof(LandingEndedPrefix)));
            }
        }
        catch (Exception ex)
        {
            Log.Error($"{LogPrefix} Failed to apply Harmony patches: {ex}");
        }
    }

    internal static IEnumerable<CodeInstruction> ArriveNewMapTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        FieldInfo? initialMapSizeField = AccessTools.Field(typeof(WorldInfo), nameof(WorldInfo.initialMapSize));
        MethodInfo replacement = AccessTools.Method(typeof(GravshipLandingPatches), nameof(GetBaseLandingMapSize))!;

        List<CodeInstruction> list = new List<CodeInstruction>(instructions);
        int matchCount = 0;

        for (int i = 0; i < list.Count; i++)
        {
            if (initialMapSizeField != null && list[i].LoadsField(initialMapSizeField))
            {
                matchCount++;
            }
        }

        if (matchCount != 1)
        {
            ArriveNewMapPatched = false;
            return list;
        }

        List<CodeInstruction> output = new List<CodeInstruction>(list.Count + 2);
        for (int i = 0; i < list.Count; i++)
        {
            CodeInstruction inst = list[i];
            if (initialMapSizeField != null && inst.LoadsField(initialMapSizeField))
            {
                CodeInstruction loadGravship = new CodeInstruction(OpCodes.Ldarg_0);
                loadGravship.labels.AddRange(inst.labels);
                loadGravship.blocks.AddRange(inst.blocks);
                output.Add(loadGravship);
                output.Add(new CodeInstruction(OpCodes.Call, replacement));
                ArriveNewMapPatched = true;
            }
            else
            {
                output.Add(inst);
            }
        }

        return output;
    }

    public static IntVec3 GetBaseLandingMapSize(WorldInfo worldInfo, Gravship? gravship)
    {
        IntVec3 fallback = worldInfo.initialMapSize;
        if (gravship == null)
        {
            return fallback;
        }

        GameComponent_GravshipLandingSize? comp = GameComponent_GravshipLandingSize.GetCurrent();
        if (comp == null || !comp.TryGetGravshipSize(gravship, out int requestedSide) || requestedSide <= 0)
        {
            return fallback;
        }

        return GravshipLandingSizeLogic.ResolveBaseLandingSize(fallback, requestedSide, gravship.Bounds);
    }

    private static void ArriveNewMapPostfix(Gravship? gravship)
    {
        if (gravship == null || !ModsConfig.OdysseyActive)
        {
            return;
        }

        if (Find.GravshipController != null && !Find.GravshipController.LandingAreaConfirmationInProgress)
        {
            Log.Error($"{LogPrefix} Gravship {gravship.Label} arrived at tile {gravship.destinationTile} without an active landing marker confirmation.");
        }
    }

    private static void StartChoosingDestinationPostfix(CompPilotConsole __instance, bool launching)
    {
        if (!ModsConfig.OdysseyActive)
        {
            return;
        }

        if (launching && DebugSettings.skipGravshipTileSelection)
        {
            return;
        }

        if (Find.TilePicker is { Active: true })
        {
            GameComponent_GravshipLandingSize.BeginPickerSession(__instance.engine, launching);
        }
    }

    private static void TileSelectorOnGuiPostfix(TilePicker __instance)
    {
        if (!__instance.Active || !__instance.ForGravship)
        {
            return;
        }

        bool showNext = ShowNextButtonRef?.Invoke(__instance) ?? true;
        bool showRandom = ShowRandomButtonRef?.Invoke(__instance) ?? false;
        bool canCancel = CanCancelRef?.Invoke(__instance) ?? true;
        GravshipTilePickerUI.DrawOnTilePickerGUI(showNext, showRandom, canCancel);
    }

    private static void StopTargetingPrefix(TilePicker __instance)
    {
        if (__instance.Active && __instance.ForGravship)
        {
            GameComponent_GravshipLandingSize.CancelPickerSession();
        }
    }

    private static void StopTargetingIntPostfix()
    {
        // Do not eagerly force a 325x325 preview regeneration right before tileChosen/CheckConfirmSettle runs;
        // explicit Cancel already refreshed via CancelPickerSession(), and world-hide closes MapPreview automatically.
        GameComponent_GravshipLandingSize.EndPickerSession(notifyPreview: false);
    }

    private static void InitiateTakeoffPrefix(Building_GravEngine engine)
    {
        GameComponent_GravshipLandingSize.EnsureFallbackSelectionBeforeTakeoff(engine);
    }

    private static void GenerateGravshipPostfix(Building_GravEngine engine, Gravship? __result)
    {
        if (__result != null)
        {
            GameComponent_GravshipLandingSize.GetCurrent()?.TransferEngineToGravship(engine, __result);
        }
    }

    private static void LandingEndedPrefix()
    {
        Gravship? current = Current.Game?.Gravship;
        if (current != null)
        {
            GameComponent_GravshipLandingSize.GetCurrent()?.ClearGravshipSize(current);
        }
    }
}
