using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace WhiteGiver.GravshipLandingMapSize;

public enum EffectiveSizeReason
{
    SelectedPreset,
    ExistingMap,
    VanillaFixedOrDynamic,
    RaisedBySiteMinimum
}

public static class GravshipLandingSizeLogic
{
    /// <summary>
    /// Conservative margin on top of max(hullSpanX, hullSpanZ):
    /// 2 * (NoBuildEdgeWidth 10 + ClearEdgeRadius 2 + irregular clearing lump / thruster clearance ~11) = 46.
    /// Hard geometric floor is +20; +46 leaves safe candidate room for GenStep_ReserveGravshipArea.SetStartSpot.
    /// </summary>
    public const int SafeHullMargin = 46;

    public const int MinVanillaPreset = 200;

    private static readonly int[] FallbackVanillaPresets = { 200, 225, 250, 275, 300, 325 };
    private static readonly int[] TestVanillaPresets = { 350, 400 };

    public static IReadOnlyList<int> GetAvailableVanillaPresets()
    {
        int[] baseSizes = Dialog_AdvancedGameConfig.MapSizes ?? FallbackVanillaPresets;
        bool includeTest = Prefs.TestMapSizes;
        List<int> result = new List<int>(baseSizes.Length + (includeTest ? TestVanillaPresets.Length : 0));
        for (int i = 0; i < baseSizes.Length; i++)
        {
            result.Add(baseSizes[i]);
        }

        if (includeTest)
        {
            for (int i = 0; i < TestVanillaPresets.Length; i++)
            {
                if (!result.Contains(TestVanillaPresets[i]))
                {
                    result.Add(TestVanillaPresets[i]);
                }
            }
        }

        return result;
    }

    public static CellRect ComputeSubstructureBounds(IEnumerable<IntVec3>? cells, IntVec3 enginePos)
    {
        if (cells == null)
        {
            return new CellRect(0, 0, 1, 1);
        }

        bool any = false;
        int minX = int.MaxValue;
        int maxX = int.MinValue;
        int minZ = int.MaxValue;
        int maxZ = int.MinValue;

        foreach (IntVec3 cell in cells)
        {
            IntVec3 local = cell - enginePos;
            if (local.x < minX) minX = local.x;
            if (local.x > maxX) maxX = local.x;
            if (local.z < minZ) minZ = local.z;
            if (local.z > maxZ) maxZ = local.z;
            any = true;
        }

        if (!any)
        {
            return new CellRect(0, 0, 1, 1);
        }

        return CellRect.FromLimits(new IntVec3(minX, 0, minZ), new IntVec3(maxX, 0, maxZ));
    }

    public static CellRect ComputeEngineBounds(Building_GravEngine? engine)
    {
        if (engine == null || !engine.Spawned || engine.Destroyed)
        {
            return new CellRect(0, 0, 1, 1);
        }

        return ComputeSubstructureBounds(engine.ValidSubstructureNoRegen, engine.Position);
    }

    public static int ComputeMinSafeSide(IntVec2 hullSize)
    {
        int maxSpan = Math.Max(Math.Max(1, hullSize.x), Math.Max(1, hullSize.z));
        return Math.Max(MinVanillaPreset, maxSpan + SafeHullMargin);
    }

    public static int ComputeMinSafeSide(CellRect bounds)
    {
        return ComputeMinSafeSide(bounds.Size);
    }

    public static bool IsPresetSafe(int presetSide, int minSafeSide, int worldDefaultMaxSide)
    {
        if (presetSide <= 0)
        {
            return true;
        }

        if (presetSide >= minSafeSide)
        {
            return true;
        }

        // If the ship is so huge that even standard presets fall below minSafeSide,
        // still allow selecting the world default ceiling if preset matches it.
        return worldDefaultMaxSide > 0 && presetSide >= worldDefaultMaxSide;
    }

    public static int SanitizeInitialPreset(int preferredPreset, int minSafeSide, int worldDefaultSide, out bool wasClamped)
    {
        wasClamped = false;
        if (preferredPreset <= 0)
        {
            return 0;
        }

        IReadOnlyList<int> presets = GetAvailableVanillaPresets();
        bool known = false;
        for (int i = 0; i < presets.Count; i++)
        {
            if (presets[i] == preferredPreset)
            {
                known = true;
                break;
            }
        }

        if (!known)
        {
            return 0;
        }

        if (IsPresetSafe(preferredPreset, minSafeSide, worldDefaultSide))
        {
            return preferredPreset;
        }

        wasClamped = true;
        for (int i = 0; i < presets.Count; i++)
        {
            if (presets[i] >= minSafeSide)
            {
                return presets[i];
            }
        }

        return 0;
    }

    public static IntVec3 ResolveBaseLandingSize(IntVec3 worldInitialSize, int requestedSide, CellRect shipBounds)
    {
        if (requestedSide <= 0)
        {
            return worldInitialSize;
        }

        int minSafe = ComputeMinSafeSide(shipBounds);
        int worldMax = Math.Max(worldInitialSize.x, worldInitialSize.z);
        if (requestedSide < minSafe && requestedSide < worldMax)
        {
            int clamped = Math.Min(minSafe, worldMax);
            Log.Warning($"[GravshipLandingMapSize] Requested landing size {requestedSide} is below safe hull floor {minSafe} for ship bounds {shipBounds.Size}; clamping to {clamped}.");
            return new IntVec3(clamped, 1, clamped);
        }

        return new IntVec3(requestedSide, 1, requestedSide);
    }

    /// <summary>
    /// Exact mirror of GravshipUtility.ArriveNewMap lines 520-539 size precedence, without mutating world objects.
    /// </summary>
    public static IntVec3 PredictLandingMapSize(
        IntVec3 worldInitialSize,
        int requestedSide,
        CellRect shipBounds,
        PlanetTile tile,
        MapParent? existingMapParent,
        out EffectiveSizeReason reason)
    {
        if (existingMapParent != null && existingMapParent.HasMap && existingMapParent.Map != null)
        {
            reason = EffectiveSizeReason.ExistingMap;
            return existingMapParent.Map.Size;
        }

        WorldObjectDef? effectiveDef = existingMapParent?.def;
        if (effectiveDef == null && tile.Valid)
        {
            PlanetLayerDef? layerDef = tile.LayerDef;
            if (layerDef != null)
            {
                effectiveDef = layerDef.DefaultWorldObject;
            }
        }

        IntVec3 baseSize = ResolveBaseLandingSize(worldInitialSize, requestedSide, shipBounds);
        IntVec3 size = baseSize;
        reason = EffectiveSizeReason.SelectedPreset;

        if (effectiveDef != null)
        {
            if (effectiveDef.overrideMapSize.HasValue)
            {
                size = effectiveDef.overrideMapSize.Value;
                reason = EffectiveSizeReason.VanillaFixedOrDynamic;
            }
            else if (effectiveDef.canResizeToGravship)
            {
                size.x = Mathf.RoundToInt(Mathf.Ceil(shipBounds.maxX / 100f) * 100f);
                size.z = Mathf.RoundToInt(Mathf.Ceil(shipBounds.maxZ / 100f) * 100f);
                if (size.x <= 0) size.x = 100;
                if (size.z <= 0) size.z = 100;
                size.y = 1;
                reason = EffectiveSizeReason.VanillaFixedOrDynamic;
            }
        }

        if (existingMapParent is Site site)
        {
            IntVec3 preferred = site.PreferredMapSize;
            IntVec3 beforeSite = size;
            size = new IntVec3(
                Mathf.Max(size.x, preferred.x),
                Mathf.Max(size.y, preferred.y),
                Mathf.Max(size.z, preferred.z));
            if (site.MainSitePartDef?.minMapSize != null && site.MainSitePartDef.minMapSize.HasValue)
            {
                IntVec3 minVal = site.MainSitePartDef.minMapSize.Value;
                size = new IntVec3(
                    Mathf.Max(size.x, minVal.x),
                    Mathf.Max(size.y, minVal.y),
                    Mathf.Max(size.z, minVal.z));
            }

            if (reason == EffectiveSizeReason.SelectedPreset && (size.x > beforeSite.x || size.z > beforeSite.z))
            {
                reason = EffectiveSizeReason.RaisedBySiteMinimum;
            }
        }

        return size;
    }

    public static string FormatShortPresetLabel(int presetSide, int worldDefaultSide)
    {
        if (presetSide <= 0)
        {
            return worldDefaultSide > 0
                ? "WGGravshipMapSize.WorldDefaultShort".Translate(worldDefaultSide)
                : "WGGravshipMapSize.WorldDefaultNoWorld".Translate();
        }

        return "WGGravshipMapSize.PresetShort".Translate(presetSide);
    }

    public static string FormatSettingPresetLabel(int presetSide)
    {
        if (presetSide <= 0)
        {
            int worldDefault = Current.ProgramState == ProgramState.Playing && Find.World?.info != null
                ? Find.World.info.initialMapSize.x
                : 0;
            return worldDefault > 0
                ? "WGGravshipMapSize.WorldDefaultMenu".Translate(worldDefault, worldDefault * worldDefault)
                : "WGGravshipMapSize.WorldDefaultNoWorld".Translate();
        }

        return FormatPresetMenuLabel(presetSide);
    }

    public static string FormatPresetMenuLabel(int presetSide)
    {
        string category = GetVanillaSizeCategoryLabel(presetSide);
        string desc = "MapSizeDesc".Translate(presetSide, presetSide * presetSide);
        return string.IsNullOrEmpty(category)
            ? desc
            : (string)"WGGravshipMapSize.PresetMenu".Translate(category, desc);
    }

    public static string GetVanillaSizeCategoryLabel(int side)
    {
        if (side < 250) return "MapSizeSmall".Translate();
        if (side < 300) return "MapSizeMedium".Translate();
        if (side < 350) return "MapSizeLarge".Translate();
        return "MapSizeExtreme".Translate();
    }
}
