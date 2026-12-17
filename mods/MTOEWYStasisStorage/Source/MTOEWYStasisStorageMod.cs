using HarmonyLib;
using MiliraTheOneEntwinedWithYou;
using MiliraTheOneEntwinedWithYou.Recovery;
using Verse;

namespace WhiteGiver.MTOEWYStasisStorage;

public sealed class MTOEWYStasisStorageMod : Mod
{
    internal const string HarmonyId = IdealStasisStorageService.LogPrefix;

    internal static IdealStasisStorageService Storage { get; private set; } = null!;

    public MTOEWYStasisStorageMod(ModContentPack content) : base(content)
    {
        var harmony = new Harmony(HarmonyId);
        try
        {
            var storage = new IdealStasisStorageService(new UpstreamLifecycleAccess());
            var lifecycle = typeof(IdealRecoveryLifecycleService);
            var patches = typeof(IdealRecoveryLifecycleServicePatches);
            harmony.Patch(AccessTools.Method(lifecycle, nameof(IdealRecoveryLifecycleService.CanRecover)),
                prefix: new HarmonyMethod(patches, nameof(IdealRecoveryLifecycleServicePatches.CanRecoverPrefix)));
            harmony.Patch(AccessTools.Method(lifecycle, nameof(IdealRecoveryLifecycleService.TryRecover)),
                prefix: new HarmonyMethod(patches, nameof(IdealRecoveryLifecycleServicePatches.TryRecoverPrefix)),
                postfix: new HarmonyMethod(patches, nameof(IdealRecoveryLifecycleServicePatches.TryRecoverPostfix)));
            harmony.Patch(AccessTools.Method(typeof(MTOEWYMod), nameof(MTOEWYMod.DoSettingsWindowContents)),
                transpiler: new HarmonyMethod(typeof(MTOEWYSettingsPatches),
                    nameof(MTOEWYSettingsPatches.DoSettingsWindowContentsTranspiler)));
            harmony.Patch(MTOEWYSettingsPatches.RecoveryFailureCallbackMethod(),
                transpiler: new HarmonyMethod(typeof(MTOEWYSettingsPatches),
                    nameof(MTOEWYSettingsPatches.RecoveryFailureCallbackTranspiler)));
            Storage = storage;
            Log.Message($"[{HarmonyId}] Ideal stasis storage and settings integration loaded.");
        }
        catch (Exception exception)
        {
            harmony.UnpatchAll(HarmonyId);
            Log.Error($"[{HarmonyId}] Upstream contract changed; stasis integration was not installed: {exception}");
        }
    }
}
