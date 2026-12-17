using MiliraTheOneEntwinedWithYou.GameComponents;

namespace WhiteGiver.MTOEWYStasisStorage;

/// <summary>
/// The only upstream internals needed by the storage service. The sidecar implements this
/// with reflection; an upstream integration can call its own internal methods directly.
/// </summary>
internal interface IIdealLifecycleAccess
{
    bool HasRecoveryTransaction(GameComponent_IdealTracker tracker);

    bool HasVerifiedRecoveryVault(GameComponent_IdealTracker tracker);

    bool EnterRecoveryUnavailable(GameComponent_IdealTracker tracker, string pawnId);
}
