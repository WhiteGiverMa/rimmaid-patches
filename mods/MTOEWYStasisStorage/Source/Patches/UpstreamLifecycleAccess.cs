using System.Reflection;
using HarmonyLib;
using MiliraTheOneEntwinedWithYou.GameComponents;
using MiliraTheOneEntwinedWithYou.Recovery;
using MiliraTheOneEntwinedWithYou.Runtime;

namespace WhiteGiver.MTOEWYStasisStorage;

/// <summary>Small reflection boundary for upstream members that are internal in the sidecar build.</summary>
internal sealed class UpstreamLifecycleAccess : IIdealLifecycleAccess
{
    private static readonly PropertyInfo HasTransactionProperty = AccessTools.Property(
        typeof(GameComponent_IdealTracker), "HasOriginalRecoveryTransaction")
        ?? throw new MissingMemberException(typeof(GameComponent_IdealTracker).FullName, "HasOriginalRecoveryTransaction");

    private static readonly PropertyInfo RecoveryVaultVerifiedProperty = AccessTools.Property(
        typeof(GameComponent_IdealTracker), "RecoveryVaultOwnershipVerified")
        ?? throw new MissingMemberException(typeof(GameComponent_IdealTracker).FullName, "RecoveryVaultOwnershipVerified");

    private static readonly MethodInfo ClearResolvedMethod = AccessTools.Method(
        typeof(GameComponent_IdealTracker), "ClearResolvedCurrentForMissingScan")
        ?? throw new MissingMemberException(typeof(GameComponent_IdealTracker).FullName, "ClearResolvedCurrentForMissingScan");

    private static readonly MethodInfo CancelTaskMethod = AccessTools.Method(
        typeof(IdealRuntimeScheduler), "Cancel")
        ?? throw new MissingMethodException(typeof(IdealRuntimeScheduler).FullName, "Cancel");

    private static readonly FieldInfo LifecycleTrackerField = AccessTools.Field(
        typeof(IdealRecoveryLifecycleService), "tracker")
        ?? throw new MissingFieldException(typeof(IdealRecoveryLifecycleService).FullName, "tracker");

    internal static GameComponent_IdealTracker TrackerOf(IdealRecoveryLifecycleService service)
    {
        return (GameComponent_IdealTracker)(LifecycleTrackerField.GetValue(service)
            ?? throw new InvalidOperationException("Upstream recovery service has no tracker."));
    }

    public bool HasRecoveryTransaction(GameComponent_IdealTracker tracker)
    {
        return (bool)(HasTransactionProperty.GetValue(tracker) ?? false);
    }

    public bool HasVerifiedRecoveryVault(GameComponent_IdealTracker tracker)
    {
        return (bool)(RecoveryVaultVerifiedProperty.GetValue(tracker) ?? false);
    }

    public bool EnterRecoveryUnavailable(GameComponent_IdealTracker tracker, string pawnId)
    {
        if (!tracker.State.TryMarkRecoveryUnavailable(pawnId))
        {
            return false;
        }

        ClearResolvedMethod.Invoke(tracker, null);
        CancelTaskMethod.Invoke(tracker.RuntimeScheduler, new object[] { IdealRecoveryLifecycleService.MissingScanTaskId });
        return true;
    }
}
