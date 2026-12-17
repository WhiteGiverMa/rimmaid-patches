using System.Diagnostics.CodeAnalysis;
using MiliraTheOneEntwinedWithYou.Data;
using MiliraTheOneEntwinedWithYou.GameComponents;
using MiliraTheOneEntwinedWithYou.Lifecycle;
using MiliraTheOneEntwinedWithYou.Recovery;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace WhiteGiver.MTOEWYStasisStorage;

internal enum StasisRecoveryResult
{
    NotHandled,
    Succeeded,
    Failed,
    PassToUpstream,
}

/// <summary>
/// Moves the authoritative Ideal pawn between the world and a suspended ThingOwner.
/// No Harmony calls belong here; the lifecycle hooks only adapt this service.
/// </summary>
internal sealed class IdealStasisStorageService
{
    internal const string LogPrefix = "whitegiver.mtoewy.stasisstorage";
    internal const string TranslationPrefix = "MTOEWYStasisStorage_";
    private const string StoreFailedKey = TranslationPrefix + "StoreFailed";
    private const string RecoveryFailedKey = TranslationPrefix + "RecoveryFailed";
    private const string RecoveryNeedsMapKey = TranslationPrefix + "RecoveryDisabledNeedsMap";
    private const string RecoveryCorpseKey = TranslationPrefix + "RecoveryDisabledCorpse";
    private const string CorpseNeedsHomeKey = TranslationPrefix + "RecoveryDisabledCorpseNeedsHome";
    private const string CorpseNoBaseKey = TranslationPrefix + "RecoveryDisabledCorpseNoBase";
    private const string CorpseOwnershipKey = TranslationPrefix + "RecoveryDisabledCorpseOwnership";
    private const string CorpseHandoffFailedKey = TranslationPrefix + "RecoveryCorpseHandoffFailed";

    private readonly IIdealLifecycleAccess lifecycle;
    private string? lastRecoveryFailureReasonKey;

    internal IdealStasisStorageService(IIdealLifecycleAccess lifecycle)
    {
        this.lifecycle = lifecycle;
    }

    internal static bool IsMapView => Find.CurrentMap != null && !WorldRendererUtility.WorldSelected;

    internal string ConsumeRecoveryFailureReasonKey()
    {
        string? reason = lastRecoveryFailureReasonKey;
        lastRecoveryFailureReasonKey = null;
        return reason ?? "MTOEWY_RecoveryFailed";
    }

    internal bool CanStore(GameComponent_IdealTracker? tracker, IIdealStasisContainer? stasis,
        out string disabledReasonKey)
    {
        return TryGetStoreTarget(tracker, stasis, out _, out disabledReasonKey);
    }

    internal bool HasStoredCurrent(GameComponent_IdealTracker? tracker, IIdealStasisContainer? stasis)
    {
        return TryGetStoredCurrent(tracker, stasis, out _);
    }

    internal bool HasStoredLivingCurrent(GameComponent_IdealTracker? tracker, IIdealStasisContainer? stasis)
    {
        return TryGetStoredCurrent(tracker, stasis, out Thing? thing) && thing is Pawn { Dead: false };
    }

    internal bool TryStore(GameComponent_IdealTracker? tracker, IIdealStasisContainer? stasis,
        out string resultReasonKey)
    {
        if (!TryGetStoreTarget(tracker, stasis, out Pawn? pawn, out resultReasonKey))
        {
            return false;
        }

        Map? originalMap = pawn.Map;
        IntVec3 originalCell = pawn.Position;
        Rot4 originalRotation = pawn.Rotation;
        bool fromWorldPawns = !pawn.Spawned;
        bool wasForcefullyKept = fromWorldPawns && Find.WorldPawns.ForcefullyKeptPawns.Contains(pawn);
        string pawnId = pawn.GetUniqueLoadID();

        try
        {
            if (pawn.Spawned)
            {
                pawn.DeSpawn(DestroyMode.Vanish);
                if (pawn.Spawned)
                {
                    resultReasonKey = StoreFailedKey;
                    return false;
                }
            }
            else
            {
                Find.WorldPawns.RemovePawn(pawn);
                if (Find.WorldPawns.Contains(pawn))
                {
                    resultReasonKey = StoreFailedKey;
                    RestoreOrigin(pawn, originalMap, originalCell, originalRotation, fromWorldPawns, wasForcefullyKept);
                    return false;
                }
            }

            if (!stasis!.Contents.TryAddOrTransfer(pawn, canMergeWithExistingStacks: false)
                || !stasis.Contains(pawn))
            {
                RestoreOrigin(pawn, originalMap, originalCell, originalRotation, fromWorldPawns, wasForcefullyKept);
                resultReasonKey = StoreFailedKey;
                return false;
            }
        }
        catch (Exception exception)
        {
            Log.Error($"[{LogPrefix}] Could not detach Aidier for stasis: {exception}");
            RestoreOrigin(pawn, originalMap, originalCell, originalRotation, fromWorldPawns, wasForcefullyKept);
            resultReasonKey = StoreFailedKey;
            return false;
        }

        if (!tracker!.State.TryMarkRecoveryUnavailable(pawnId))
        {
            RestoreOrigin(pawn, originalMap, originalCell, originalRotation, fromWorldPawns, wasForcefullyKept);
            resultReasonKey = StoreFailedKey;
            return false;
        }

        lifecycle.EnterRecoveryUnavailable(tracker, pawnId);
        resultReasonKey = TranslationPrefix + "StoreSuccess";
        return true;
    }

    internal bool CanRecover(GameComponent_IdealTracker? tracker, IIdealStasisContainer? stasis,
        out string disabledReasonKey)
    {
        if (!TryGetStoredCurrent(tracker, stasis, out Thing? thing))
        {
            disabledReasonKey = RecoveryFailedKey;
            return false;
        }

        if (thing is Pawn { Dead: true })
        {
            disabledReasonKey = RecoveryCorpseKey;
            return false;
        }

        if (!IsMapView)
        {
            disabledReasonKey = RecoveryNeedsMapKey;
            return false;
        }

        if (thing is Corpse && !CanPrepareCorpseHandoff(tracker!, (Corpse)thing, requireRecoveryBase: false,
                out disabledReasonKey))
        {
            return false;
        }

        disabledReasonKey = string.Empty;
        return true;
    }

    internal StasisRecoveryResult TryRecover(GameComponent_IdealTracker? tracker,
        IIdealStasisContainer? stasis, out Pawn? recoveredPawn)
    {
        recoveredPawn = null;
        lastRecoveryFailureReasonKey = null;
        if (!TryGetStoredCurrent(tracker, stasis, out Thing? thing))
        {
            return StasisRecoveryResult.NotHandled;
        }

        if (!IsMapView)
        {
            return FailRecovery(RecoveryNeedsMapKey);
        }

        if (thing is Pawn { Dead: true })
        {
            return FailRecovery(RecoveryCorpseKey);
        }

        if (thing is Corpse && !CanPrepareCorpseHandoff(tracker!, (Corpse)thing, requireRecoveryBase: true,
                out string corpseReasonKey))
        {
            return FailRecovery(corpseReasonKey);
        }

        if (!IdealStasisRecoveryCellFinder.TryFindCell(Find.CurrentMap, thing, out IntVec3 cell))
        {
            return FailRecovery(TranslationPrefix + "RecoveryDisabledNoSafeCell");
        }

        Thing spawned;
        try
        {
            // GenSpawn removes the thing from holdingOwner exactly once; do not Remove it here.
            spawned = GenSpawn.Spawn(thing, cell, Find.CurrentMap, Rot4.South, WipeMode.Vanish);
        }
        catch (Exception exception)
        {
            Log.Error($"[{LogPrefix}] Could not place Aidier from stasis: {exception}");
            ReturnFailedSpawnToStasis(tracker!, stasis!, thing);
            return FailRecovery(RecoveryFailedKey);
        }

        if (spawned != thing || !thing.Spawned || thing.Map != Find.CurrentMap)
        {
            ReturnFailedSpawnToStasis(tracker!, stasis!, thing);
            return FailRecovery(RecoveryFailedKey);
        }

        if (thing is Corpse corpse)
        {
            // The corpse is now visible to the stock locator and dead-pawn recovery pipeline.
            if (tracker!.State.P4Phase == IdealP4Phase.RecoveryUnavailable)
            {
                tracker.RecoveryLifecycleService.NotifyCorpseAppeared(corpse);
            }
            if (tracker.State.P4Phase != IdealP4Phase.RecoveryReadyOriginal
                && !lifecycle.HasRecoveryTransaction(tracker))
            {
                ReturnFailedSpawnToStasis(tracker, stasis!, corpse);
                return FailRecovery(CorpseHandoffFailedKey);
            }
            return StasisRecoveryResult.PassToUpstream;
        }

        Pawn pawn = (Pawn)thing;
        if (tracker!.State.P4Phase != IdealP4Phase.Active || !tracker.RuntimeCache.Matches(pawn))
        {
            // IdealPawnSpawnSetupPatch normally did this already. This is a harmless fallback.
            tracker.RecoveryLifecycleService.NotifyPawnAppeared(pawn);
        }

        if (tracker.State.P4Phase != IdealP4Phase.Active || !tracker.RuntimeCache.Matches(pawn))
        {
            ReturnFailedSpawnToStasis(tracker, stasis!, pawn);
            return FailRecovery(RecoveryFailedKey);
        }

        recoveredPawn = pawn;
        return StasisRecoveryResult.Succeeded;
    }

    internal void RollbackRejectedCorpseHandoff(GameComponent_IdealTracker tracker,
        IIdealStasisContainer stasis, Corpse corpse)
    {
        if (!corpse.Spawned || stasis.Contains(corpse))
        {
            return;
        }

        ReturnFailedSpawnToStasis(tracker, stasis, corpse);
        lastRecoveryFailureReasonKey = CorpseHandoffFailedKey;
    }

    private bool CanPrepareCorpseHandoff(GameComponent_IdealTracker tracker, Corpse corpse,
        bool requireRecoveryBase, out string disabledReasonKey)
    {
        if (Current.Game.PlayerHomeMaps.Count == 0)
        {
            disabledReasonKey = CorpseNeedsHomeKey;
            return false;
        }
        if (!lifecycle.HasVerifiedRecoveryVault(tracker))
        {
            disabledReasonKey = CorpseOwnershipKey;
            return false;
        }
        if (requireRecoveryBase && !new IdealBaseSelectionService().TryFindWealthiestRecoveryBase(
                corpse.InnerPawn, out _, out _))
        {
            disabledReasonKey = CorpseNoBaseKey;
            return false;
        }

        disabledReasonKey = string.Empty;
        return true;
    }

    private bool TryGetStoreTarget(GameComponent_IdealTracker? tracker, IIdealStasisContainer? stasis,
        [NotNullWhen(true)] out Pawn? pawn, out string disabledReasonKey)
    {
        pawn = null;
        if (Current.Game == null || tracker == null || stasis == null
            || Current.Game.GetComponent<GameComponent_IdealTracker>() != tracker)
        {
            disabledReasonKey = TranslationPrefix + "StoreDisabledNoGame";
            return false;
        }

        IdealTrackerState state = tracker.State;
        string? pawnId = state?.CurrentIdealPawnId;
        if (state == null || string.IsNullOrWhiteSpace(pawnId))
        {
            disabledReasonKey = TranslationPrefix + "StoreDisabledNoTarget";
            return false;
        }

        if (HasStoredCurrent(tracker, stasis))
        {
            disabledReasonKey = TranslationPrefix + "StoreDisabledAlreadyStored";
            return false;
        }

        if (lifecycle.HasRecoveryTransaction(tracker) || state.P4Phase == IdealP4Phase.RecoveringOriginal)
        {
            disabledReasonKey = TranslationPrefix + "StoreDisabledBusy";
            return false;
        }

        if (state.P4Phase != IdealP4Phase.Active)
        {
            disabledReasonKey = TranslationPrefix + "StoreDisabledUnavailable";
            return false;
        }

        pawn = tracker.RuntimeCache.ResolvedPawn;
        if (pawn == null || !state.IsCurrentIdeal(pawn.GetUniqueLoadID()))
        {
            var locator = new IdealPawnLocator();
            pawn = locator.TryLocate(pawnId, out IdealPawnLocation? location) ? location.Pawn : null;
        }

        if (pawn == null || !state.IsCurrentIdeal(pawn.GetUniqueLoadID()))
        {
            pawn = null;
            disabledReasonKey = TranslationPrefix + "StoreDisabledUnavailable";
            return false;
        }

        if (pawn.Dead || pawn.Destroyed || pawn.Discarded)
        {
            pawn = null;
            disabledReasonKey = TranslationPrefix + "StoreDisabledDead";
            return false;
        }

        if (CaravanUtility.GetCaravan(pawn) != null)
        {
            pawn = null;
            disabledReasonKey = TranslationPrefix + "StoreDisabledCaravan";
            return false;
        }

        if (!pawn.Spawned && (pawn.holdingOwner != null || !Find.WorldPawns.Contains(pawn)))
        {
            pawn = null;
            disabledReasonKey = TranslationPrefix + "StoreDisabledUnsafeLocation";
            return false;
        }

        disabledReasonKey = string.Empty;
        return true;
    }

    private static bool TryGetStoredCurrent(GameComponent_IdealTracker? tracker,
        IIdealStasisContainer? stasis, [NotNullWhen(true)] out Thing? thing)
    {
        thing = null;
        if (Current.Game == null || tracker?.State == null || stasis == null
            || string.IsNullOrWhiteSpace(tracker.State.CurrentIdealPawnId))
        {
            return false;
        }

        foreach (Thing candidate in stasis.Contents)
        {
            Pawn? pawn = candidate as Pawn ?? (candidate as Corpse)?.InnerPawn;
            if (pawn == null || candidate.Destroyed || candidate.Discarded || pawn.Discarded
                || !tracker.State.IsCurrentIdeal(pawn.GetUniqueLoadID()))
            {
                continue;
            }

            thing = candidate;
            return true;
        }

        return false;
    }

    private void ReturnFailedSpawnToStasis(GameComponent_IdealTracker tracker,
        IIdealStasisContainer stasis, Thing thing)
    {
        if (thing.Spawned)
        {
            thing.DeSpawn(DestroyMode.Vanish);
        }

        if (!stasis.Contains(thing))
        {
            stasis.Contents.TryAddOrTransfer(thing, canMergeWithExistingStacks: false);
        }

        if (!stasis.Contains(thing))
        {
            Log.Error($"[{LogPrefix}] Recovery failed and Aidier could not be returned to stasis.");
            return;
        }

        lifecycle.EnterRecoveryUnavailable(tracker, tracker.State.CurrentIdealPawnId);
    }

    private static void RestoreOrigin(Pawn pawn, Map? map, IntVec3 cell, Rot4 rotation, bool worldPawn,
        bool wasForcefullyKept)
    {
        if (worldPawn)
        {
            if (pawn.holdingOwner != null)
            {
                pawn.holdingOwner.Remove(pawn);
            }
            if (!Find.WorldPawns.Contains(pawn))
            {
                Find.WorldPawns.PassToWorld(pawn, wasForcefullyKept
                    ? PawnDiscardDecideMode.KeepForever
                    : PawnDiscardDecideMode.Decide);
            }
            return;
        }

        if (map != null && !pawn.Spawned)
        {
            GenSpawn.Spawn(pawn, cell, map, rotation, WipeMode.Vanish);
        }
    }

    private StasisRecoveryResult FailRecovery(string reasonKey)
    {
        lastRecoveryFailureReasonKey = reasonKey;
        return StasisRecoveryResult.Failed;
    }
}
