using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace WhiteGiver.GravshipLandingMapSize;

public sealed class GameComponent_GravshipLandingSize : GameComponent
{
    private Dictionary<int, int> engineSizes = new Dictionary<int, int>();
    private Dictionary<int, int> gravshipSizes = new Dictionary<int, int>();
    private List<int> tmpKeys = new List<int>();
    private List<int> tmpValues = new List<int>();

    // Transient UI picker session state (TilePicker cannot save while active)
    internal static Building_GravEngine? ActivePickerEngine;
    internal static int ActivePickerSelectedSize;
    internal static CellRect ActivePickerHullBounds;
    internal static int ActivePickerMinSafeSide = GravshipLandingSizeLogic.MinVanillaPreset;
    internal static bool ActivePickerSessionOpen;

    public GameComponent_GravshipLandingSize(Game game)
    {
    }

    public static GameComponent_GravshipLandingSize? GetCurrent()
    {
        return Current.Game?.GetComponent<GameComponent_GravshipLandingSize>();
    }

    public static void BeginPickerSession(Building_GravEngine? engine, bool launching)
    {
        if (!launching || engine == null)
        {
            EndPickerSession(notifyPreview: true);
            return;
        }

        CellRect bounds = GravshipLandingSizeLogic.ComputeEngineBounds(engine);
        int minSafe = GravshipLandingSizeLogic.ComputeMinSafeSide(bounds);
        int worldDefault = Find.World?.info.initialMapSize.x ?? 0;

        GameComponent_GravshipLandingSize? comp = GetCurrent();
        int preferred = comp != null && comp.TryGetEngineSize(engine.thingIDNumber, out int existing)
            ? existing
            : (GravshipLandingMapSizeMod.Settings?.defaultLandingSize ?? 0);

        int sanitized = GravshipLandingSizeLogic.SanitizeInitialPreset(preferred, minSafe, worldDefault, out bool wasClamped);
        if (wasClamped && sanitized > 0)
        {
            Messages.Message(
                "WGGravshipMapSize.ClampedNotice".Translate(sanitized),
                MessageTypeDefOf.CautionInput,
                historical: false);
        }

        ActivePickerEngine = engine;
        ActivePickerHullBounds = bounds;
        ActivePickerMinSafeSide = minSafe;
        ActivePickerSelectedSize = sanitized;
        ActivePickerSessionOpen = true;

        comp?.RecordTakeoffSelection(engine, sanitized);
        MapPreviewCompat.NotifyActiveSelectionChanged();
    }

    public static void SetActivePickerSelection(int presetSide)
    {
        if (!ActivePickerSessionOpen)
        {
            return;
        }

        if (ActivePickerSelectedSize == presetSide)
        {
            return;
        }

        ActivePickerSelectedSize = presetSide;
        GetCurrent()?.RecordTakeoffSelection(ActivePickerEngine, presetSide);
        MapPreviewCompat.NotifyActiveSelectionChanged();
    }

    public static void CancelPickerSession()
    {
        if (ActivePickerEngine != null)
        {
            GetCurrent()?.RecordTakeoffSelection(ActivePickerEngine, 0);
        }

        EndPickerSession(notifyPreview: true);
    }

    public static void EndPickerSession(bool notifyPreview = true)
    {
        bool wasOpen = ActivePickerSessionOpen;
        ActivePickerSessionOpen = false;
        ActivePickerEngine = null;
        ActivePickerSelectedSize = 0;
        ActivePickerHullBounds = default;
        ActivePickerMinSafeSide = GravshipLandingSizeLogic.MinVanillaPreset;

        if (wasOpen && notifyPreview)
        {
            MapPreviewCompat.NotifyActiveSelectionChanged();
        }
    }

    public static bool IsGravshipLaunchPickerActive()
    {
        return ActivePickerSessionOpen
               && Current.ProgramState == ProgramState.Playing
               && Find.World != null
               && Find.TilePicker is { Active: true, ForGravship: true };
    }

    public static void EnsureFallbackSelectionBeforeTakeoff(Building_GravEngine? engine)
    {
        if (engine == null)
        {
            return;
        }

        GameComponent_GravshipLandingSize? comp = GetCurrent();
        if (comp == null)
        {
            return;
        }

        // If skipGravshipTileSelection bypassed the picker UI, apply sanitized ModSettings default if any.
        if (!comp.engineSizes.ContainsKey(engine.thingIDNumber))
        {
            int preferred = GravshipLandingMapSizeMod.Settings?.defaultLandingSize ?? 0;
            if (preferred > 0)
            {
                CellRect bounds = GravshipLandingSizeLogic.ComputeEngineBounds(engine);
                int minSafe = GravshipLandingSizeLogic.ComputeMinSafeSide(bounds);
                int worldDefault = Find.World?.info.initialMapSize.x ?? 0;
                int sanitized = GravshipLandingSizeLogic.SanitizeInitialPreset(preferred, minSafe, worldDefault, out _);
                comp.RecordTakeoffSelection(engine, sanitized);
            }
        }
    }

    public void RecordTakeoffSelection(Building_GravEngine? engine, int requestedSize)
    {
        if (engine == null)
        {
            return;
        }

        if (requestedSize <= 0)
        {
            engineSizes.Remove(engine.thingIDNumber);
        }
        else
        {
            engineSizes[engine.thingIDNumber] = requestedSize;
        }
    }

    public bool TryGetEngineSize(int engineThingId, out int size)
    {
        return engineSizes.TryGetValue(engineThingId, out size) && size > 0;
    }

    public void TransferEngineToGravship(Building_GravEngine? engine, Gravship? gravship)
    {
        if (engine == null || gravship == null)
        {
            return;
        }

        if (engineSizes.TryGetValue(engine.thingIDNumber, out int size) && size > 0)
        {
            gravshipSizes[gravship.ID] = size;
            engineSizes.Remove(engine.thingIDNumber);
        }
        else
        {
            gravshipSizes.Remove(gravship.ID);
        }
    }

    public bool TryGetGravshipSize(Gravship? gravship, out int size)
    {
        size = 0;
        if (gravship == null)
        {
            return false;
        }

        if (gravshipSizes.TryGetValue(gravship.ID, out size) && size > 0)
        {
            return true;
        }

        if (gravship.Engine != null && engineSizes.TryGetValue(gravship.Engine.thingIDNumber, out size) && size > 0)
        {
            return true;
        }

        size = 0;
        return false;
    }

    public void ClearGravshipSize(Gravship? gravship)
    {
        if (gravship == null)
        {
            return;
        }

        gravshipSizes.Remove(gravship.ID);
        if (gravship.Engine != null)
        {
            engineSizes.Remove(gravship.Engine.thingIDNumber);
        }
    }

    public void PruneStaleEntries()
    {
        if (Find.WorldObjects == null)
        {
            return;
        }

        if (gravshipSizes.Count > 0)
        {
            tmpKeys.Clear();
            foreach (KeyValuePair<int, int> kv in gravshipSizes)
            {
                if (kv.Value <= 0)
                {
                    tmpKeys.Add(kv.Key);
                    continue;
                }

                bool existsInWorld = false;
                List<WorldObject> all = Find.WorldObjects.AllWorldObjects;
                for (int i = 0; i < all.Count; i++)
                {
                    if (all[i] is Gravship gs && gs.ID == kv.Key)
                    {
                        existsInWorld = true;
                        break;
                    }
                }

                if (!existsInWorld && Current.Game?.Gravship?.ID == kv.Key)
                {
                    existsInWorld = true;
                }

                if (!existsInWorld)
                {
                    tmpKeys.Add(kv.Key);
                }
            }

            for (int i = 0; i < tmpKeys.Count; i++)
            {
                gravshipSizes.Remove(tmpKeys[i]);
            }
        }
    }

    public override void ExposeData()
    {
        if (Scribe.mode == LoadSaveMode.Saving)
        {
            PruneStaleEntries();
        }

        Scribe_Collections.Look(ref engineSizes, "engineSizes", LookMode.Value, LookMode.Value, ref tmpKeys, ref tmpValues);
        Scribe_Collections.Look(ref gravshipSizes, "gravshipSizes", LookMode.Value, LookMode.Value, ref tmpKeys, ref tmpValues);

        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            engineSizes ??= new Dictionary<int, int>();
            gravshipSizes ??= new Dictionary<int, int>();
        }
    }
}
