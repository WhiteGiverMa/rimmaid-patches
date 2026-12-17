using MiliraTheOneEntwinedWithYou.GameComponents;
using MiliraTheOneEntwinedWithYou.Recovery;
using Verse;

namespace WhiteGiver.MTOEWYStasisStorage;

internal static class IdealRecoveryLifecycleServicePatches
{
    internal sealed class CorpseHandoffState
    {
        internal required GameComponent_IdealTracker Tracker { get; init; }
        internal required IIdealStasisContainer Stasis { get; init; }
        internal required Corpse Corpse { get; init; }
    }

    internal static bool CanRecoverPrefix(IdealRecoveryLifecycleService __instance,
        ref bool __result, out string disabledReasonKey)
    {
        GameComponent_IdealTracker tracker = UpstreamLifecycleAccess.TrackerOf(__instance);
        if (!MTOEWYStasisStorageMod.Storage.HasStoredCurrent(tracker, IdealStasisContainer.Current))
        {
            disabledReasonKey = string.Empty;
            return true;
        }

        __result = MTOEWYStasisStorageMod.Storage.CanRecover(tracker, IdealStasisContainer.Current,
            out disabledReasonKey);
        return false;
    }

    internal static bool TryRecoverPrefix(IdealRecoveryLifecycleService __instance,
        ref bool __result, ref Pawn? recoveredPawn, out CorpseHandoffState? __state)
    {
        __state = null;
        GameComponent_IdealTracker tracker = UpstreamLifecycleAccess.TrackerOf(__instance);
        IIdealStasisContainer? stasis = IdealStasisContainer.Current;
        Corpse? corpse = stasis?.Contents.OfType<Corpse>().FirstOrDefault();
        StasisRecoveryResult result = MTOEWYStasisStorageMod.Storage.TryRecover(
            tracker, stasis, out Pawn? pawn);

        switch (result)
        {
            case StasisRecoveryResult.NotHandled:
                return true;
            case StasisRecoveryResult.PassToUpstream:
                if (corpse != null && stasis != null)
                {
                    __state = new CorpseHandoffState { Tracker = tracker, Stasis = stasis, Corpse = corpse };
                }
                return true;
            case StasisRecoveryResult.Succeeded:
                recoveredPawn = pawn;
                __result = true;
                return false;
            default:
                recoveredPawn = null;
                __result = false;
                return false;
        }
    }

    internal static void TryRecoverPostfix(CorpseHandoffState? __state, bool __result, Pawn? recoveredPawn)
    {
        if (!__result && recoveredPawn == null && __state != null)
        {
            MTOEWYStasisStorageMod.Storage.RollbackRejectedCorpseHandoff(
                __state.Tracker, __state.Stasis, __state.Corpse);
        }
    }
}
