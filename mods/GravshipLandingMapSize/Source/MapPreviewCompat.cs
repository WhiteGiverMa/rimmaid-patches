using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace WhiteGiver.GravshipLandingMapSize;

public static class MapPreviewCompat
{
    private const string LogPrefix = "[GravshipLandingMapSize]";

    private static bool installAttempted;
    internal static bool IsInstalled { get; private set; }

    private static Action? refreshPreviewAction;
    private static PropertyInfo? currentPreviewMapProp;

    public static void TryInstall()
    {
        if (installAttempted)
        {
            return;
        }

        installAttempted = true;

        try
        {
            Assembly? mapPreviewAsm = FindLoadedAssembly("MapPreview");
            Assembly? mapPreviewModAsm = FindLoadedAssembly("MapPreviewMod");
            if (mapPreviewAsm == null || mapPreviewModAsm == null)
            {
                return;
            }

            Type? mapSizeUtilityType = mapPreviewAsm.GetType("MapPreview.MapSizeUtility", throwOnError: false);
            Type? transformDelegateType = mapSizeUtilityType?.GetNestedType("MapSizeTransform", BindingFlags.Public);
            FieldInfo? transformsField = mapSizeUtilityType?.GetField("MapSizeTransforms", BindingFlags.Public | BindingFlags.Static);

            Type? worldInterfaceManagerType = mapPreviewModAsm.GetType("MapPreview.WorldInterfaceManager", throwOnError: false);
            MethodInfo? refreshPreviewMethod = worldInterfaceManagerType?.GetMethod("RefreshPreview", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);

            Type? mapPreviewApiType = mapPreviewAsm.GetType("MapPreview.MapPreviewAPI", throwOnError: false);
            MethodInfo? notifyWorldChangedMethod = mapPreviewApiType?.GetMethod("NotifyWorldChanged", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);

            if (mapSizeUtilityType == null || transformDelegateType == null || transformsField == null || (refreshPreviewMethod == null && notifyWorldChangedMethod == null))
            {
                Log.Warning($"{LogPrefix} Map Preview detected, but expected size-sync API was not found; skipping Map Preview integration.");
                return;
            }

            MethodInfo transformImpl = AccessTools.Method(typeof(MapPreviewCompat), nameof(TransformPreviewMapSize))!;
            Delegate transformDelegate = Delegate.CreateDelegate(transformDelegateType, transformImpl, throwOnBindFailure: false)!;
            if (transformDelegate == null)
            {
                Log.Warning($"{LogPrefix} Map Preview MapSizeTransform signature changed; skipping Map Preview integration.");
                return;
            }

            if (transformsField.GetValue(null) is not IList transformsList)
            {
                Log.Warning($"{LogPrefix} Map Preview MapSizeTransforms collection was unavailable; skipping Map Preview integration.");
                return;
            }

            transformsList.Add(transformDelegate);

            if (notifyWorldChangedMethod != null)
            {
                refreshPreviewAction = (Action)Delegate.CreateDelegate(typeof(Action), notifyWorldChangedMethod);
            }
            else if (refreshPreviewMethod != null)
            {
                refreshPreviewAction = (Action)Delegate.CreateDelegate(typeof(Action), refreshPreviewMethod);
            }

            InstallOptionalWindowBadgeAndRerollPatch(mapPreviewModAsm);
            IsInstalled = true;
        }
        catch (Exception ex)
        {
            Log.Warning($"{LogPrefix} Optional Map Preview integration failed safely: {ex}");
        }
    }

    private static void InstallOptionalWindowBadgeAndRerollPatch(Assembly mapPreviewModAsm)
    {
        Harmony harmony = new Harmony(GravshipLandingPatches.HarmonyId + ".mappreview");

        Type? windowType = mapPreviewModAsm.GetType("MapPreview.MapPreviewWindow", throwOnError: false);
        if (windowType != null)
        {
            currentPreviewMapProp = windowType.GetProperty("CurrentPreviewMap", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo? doWindowContents = windowType.GetMethod("DoWindowContents", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(Rect) }, null);
            if (doWindowContents != null)
            {
                harmony.Patch(
                    doWindowContents,
                    postfix: new HarmonyMethod(typeof(MapPreviewCompat), nameof(MapPreviewWindowDoContentsPostfix)));
            }
        }

        Type? rerollWindowType = mapPreviewModAsm.GetType("MapPreview.MapSeedRerollWindow", throwOnError: false);
        if (rerollWindowType != null)
        {
            MethodInfo? preClose = rerollWindowType.GetMethod("PreClose", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (preClose != null)
            {
                harmony.Patch(
                    preClose,
                    postfix: new HarmonyMethod(typeof(MapPreviewCompat), nameof(MapSeedRerollWindowPreClosePostfix)));
            }
        }
    }

    public static IntVec2 TransformPreviewMapSize(World world, PlanetTile tile, IntVec2 currentSize)
    {
        if (!GameComponent_GravshipLandingSize.IsGravshipLaunchPickerActive() || world?.info == null || !tile.Valid)
        {
            return currentSize;
        }

        MapParent? mapParent = world.worldObjects?.MapParentAt(tile);
        IntVec3 predicted = GravshipLandingSizeLogic.PredictLandingMapSize(
            world.info.initialMapSize,
            GameComponent_GravshipLandingSize.ActivePickerSelectedSize,
            GameComponent_GravshipLandingSize.ActivePickerHullBounds,
            tile,
            mapParent,
            out _);

        return new IntVec2(predicted.x, predicted.z);
    }

    public static void NotifyActiveSelectionChanged()
    {
        if (!IsInstalled)
        {
            return;
        }

        try
        {
            refreshPreviewAction?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warning($"{LogPrefix} Failed to refresh Map Preview after landing size change: {ex}");
        }
    }

    private static void MapSeedRerollWindowPreClosePostfix()
    {
        // MapSeedRerollWindow.PreClose commits with default notifyWorldChanged: true when seed changed,
        // and Reset notifies when reverted; ensure preview also refreshes if closed during gravship picker.
        if (GameComponent_GravshipLandingSize.IsGravshipLaunchPickerActive())
        {
            NotifyActiveSelectionChanged();
        }
    }

    private static void MapPreviewWindowDoContentsPostfix(Window __instance, Rect inRect)
    {
        if (!GameComponent_GravshipLandingSize.IsGravshipLaunchPickerActive())
        {
            return;
        }

        if (GravshipLandingMapSizeMod.Settings is { showMapPreviewBadge: false })
        {
            return;
        }

        if (Event.current == null || Event.current.type != EventType.Repaint)
        {
            return;
        }

        Map? previewMap = currentPreviewMapProp?.GetValue(__instance) as Map;
        if (previewMap == null)
        {
            return;
        }

        IntVec3 mapSize = previewMap.Size;
        string text = "WGGravshipMapSize.PreviewBadge".Translate(mapSize.x, mapSize.z);

        GameFont oldFont = Text.Font;
        TextAnchor oldAnchor = Text.Anchor;
        Color oldColor = GUI.color;

        Text.Font = GameFont.Tiny;
        Vector2 textSize = Text.CalcSize(text);
        float badgeWidth = Mathf.Min(inRect.width - 14f, textSize.x + 12f);
        float badgeHeight = Mathf.Max(20f, textSize.y + 4f);
        Rect badgeRect = new Rect(inRect.x + 7f, inRect.y + 7f, badgeWidth, badgeHeight);

        Widgets.DrawBoxSolid(badgeRect, new Color(0.06f, 0.08f, 0.10f, 0.78f));
        GUI.color = new Color(0.92f, 0.95f, 1.0f, 0.96f);
        Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(badgeRect, text);

        GUI.color = oldColor;
        Text.Anchor = oldAnchor;
        Text.Font = oldFont;
    }

    private static Assembly? FindLoadedAssembly(string simpleName)
    {
        Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
        for (int i = 0; i < assemblies.Length; i++)
        {
            if (string.Equals(assemblies[i].GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
            {
                return assemblies[i];
            }
        }

        return null;
    }
}
