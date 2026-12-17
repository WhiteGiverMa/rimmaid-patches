using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace WhiteGiver.GravshipLandingMapSize;

internal static class GravshipTilePickerUI
{
    private static readonly Vector2 VanillaButtonSize = new Vector2(150f, 38f);
    private const float VanillaPadding = 8f;
    private const float VanillaBottomPanelYOffset = -50f;
    private const float SelectorGapAboveBottomBar = 6f;

    internal static Rect LastDrawnBarRect;

    public static Rect ComputeVanillaBottomBarRect(float screenWidth, float screenHeight, int buttonCount)
    {
        int totalPadding = (buttonCount + 1) * 8;
        float width = buttonCount * VanillaButtonSize.x + totalPadding;
        float height = VanillaButtonSize.y + 16f;
        float x = screenWidth / 2f - buttonCount * VanillaButtonSize.x / 2f - totalPadding / 2f;
        float y = screenHeight - (VanillaButtonSize.y + 8f) + VanillaBottomPanelYOffset;
        return new Rect(x, y, width, height);
    }

    public static Rect ComputeSelectorBarRect(Rect vanillaBottomBarRect, bool hasStatusLine)
    {
        float width = Mathf.Max(vanillaBottomBarRect.width, 324f);
        float height = hasStatusLine ? 68f : 48f;
        float x = vanillaBottomBarRect.center.x - width / 2f;
        float y = vanillaBottomBarRect.y - SelectorGapAboveBottomBar - height;
        return new Rect(x, y, width, height);
    }

    public static void DrawOnTilePickerGUI(bool showNextButton, bool showRandomButton, bool canCancel)
    {
        if (!GameComponent_GravshipLandingSize.IsGravshipLaunchPickerActive())
        {
            LastDrawnBarRect = default;
            return;
        }

        int buttonCount = 0;
        if (showNextButton) buttonCount++;
        if (showRandomButton) buttonCount++;
        if (canCancel) buttonCount++;
        if (buttonCount <= 0)
        {
            LastDrawnBarRect = default;
            return;
        }

        World? world = Find.World;
        if (world?.info == null)
        {
            LastDrawnBarRect = default;
            return;
        }

        IntVec3 worldInitial = world.info.initialMapSize;
        int selectedPreset = GameComponent_GravshipLandingSize.ActivePickerSelectedSize;
        CellRect shipBounds = GameComponent_GravshipLandingSize.ActivePickerHullBounds;
        int minSafeSide = GameComponent_GravshipLandingSize.ActivePickerMinSafeSide;

        PlanetTile inspectTile = ResolveInspectedTile();
        string? statusLine = inspectTile.Valid
            ? BuildTileStatusLine(world, worldInitial, selectedPreset, shipBounds, inspectTile)
            : null;

        Rect vanillaRect = ComputeVanillaBottomBarRect(UI.screenWidth, UI.screenHeight, buttonCount);
        Rect barRect = ComputeSelectorBarRect(vanillaRect, !string.IsNullOrEmpty(statusLine));
        LastDrawnBarRect = barRect;

        Widgets.DrawWindowBackground(barRect);

        Rect buttonRect = new Rect(barRect.x + 8f, barRect.y + 6f, barRect.width - 16f, 34f);
        string shortPreset = GravshipLandingSizeLogic.FormatShortPresetLabel(selectedPreset, worldInitial.x);
        string buttonLabel = "WGGravshipMapSize.ButtonLabel".Translate(shortPreset);

        if (Widgets.ButtonText(buttonRect, buttonLabel))
        {
            SoundDefOf.Click.PlayOneShotOnCamera();
            OpenPresetMenu(worldInitial.x, minSafeSide);
        }

        TooltipHandler.TipRegion(
            buttonRect,
            "WGGravshipMapSize.PickerTooltip".Translate(shipBounds.Size.x, shipBounds.Size.z, minSafeSide));

        if (!string.IsNullOrEmpty(statusLine))
        {
            GameFont oldFont = Text.Font;
            TextAnchor oldAnchor = Text.Anchor;
            Color oldColor = GUI.color;

            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = new Color(0.82f, 0.86f, 0.92f);
            Rect statusRect = new Rect(barRect.x + 6f, buttonRect.yMax + 2f, barRect.width - 12f, 22f);
            Widgets.Label(statusRect, statusLine);

            GUI.color = oldColor;
            Text.Anchor = oldAnchor;
            Text.Font = oldFont;
        }

        // Prevent world-map clicks/drags directly beneath our bar from falling through to WorldSelector
        if (Mouse.IsOver(barRect) && (Event.current.type == EventType.MouseDown || Event.current.type == EventType.MouseUp))
        {
            Event.current.Use();
        }
    }

    private static PlanetTile ResolveInspectedTile()
    {
        PlanetTile selected = Find.WorldInterface.SelectedTile;
        if (selected.Valid)
        {
            return selected;
        }

        WorldObject? singleObj = Find.WorldSelector.SingleSelectedObject;
        if (singleObj != null && singleObj.Tile.Valid)
        {
            return singleObj.Tile;
        }

        return PlanetTile.Invalid;
    }

    private static string BuildTileStatusLine(
        World world,
        IntVec3 worldInitial,
        int selectedPreset,
        CellRect shipBounds,
        PlanetTile tile)
    {
        MapParent? mapParent = world.worldObjects.MapParentAt(tile);
        IntVec3 predicted = GravshipLandingSizeLogic.PredictLandingMapSize(
            worldInitial,
            selectedPreset,
            shipBounds,
            tile,
            mapParent,
            out EffectiveSizeReason reason);

        return reason switch
        {
            EffectiveSizeReason.ExistingMap => "WGGravshipMapSize.TileStatusExisting".Translate(predicted.x, predicted.z),
            EffectiveSizeReason.VanillaFixedOrDynamic => "WGGravshipMapSize.TileStatusFixed".Translate(predicted.x, predicted.z),
            EffectiveSizeReason.RaisedBySiteMinimum => "WGGravshipMapSize.TileStatusSiteRaised".Translate(predicted.x, predicted.z),
            _ => "WGGravshipMapSize.TileStatusEffective".Translate(predicted.x, predicted.z)
        };
    }

    private static void OpenPresetMenu(int worldDefaultSide, int minSafeSide)
    {
        List<FloatMenuOption> options = new List<FloatMenuOption>
        {
            new FloatMenuOption(
                "WGGravshipMapSize.WorldDefaultMenu".Translate(worldDefaultSide, worldDefaultSide * worldDefaultSide),
                () => GameComponent_GravshipLandingSize.SetActivePickerSelection(0))
        };

        foreach (int preset in GravshipLandingSizeLogic.GetAvailableVanillaPresets())
        {
            int captured = preset;
            bool safe = GravshipLandingSizeLogic.IsPresetSafe(captured, minSafeSide, worldDefaultSide);
            string label = GravshipLandingSizeLogic.FormatPresetMenuLabel(captured);
            if (!safe)
            {
                options.Add(new FloatMenuOption(
                    label + "WGGravshipMapSize.TooSmallSuffix".Translate(minSafeSide),
                    null));
            }
            else
            {
                options.Add(new FloatMenuOption(
                    label,
                    () => GameComponent_GravshipLandingSize.SetActivePickerSelection(captured)));
            }
        }

        Find.WindowStack.Add(new FloatMenu(options));
    }
}
