using System;
using HarmonyLib;
using Verse;

namespace WhiteGiver.AncotWeaponTurretFix.Patches;

/// <summary>
/// P0 mechanism: Verse.Verb.Reset() clears <c>castCompleteCallback</c>. Turrets rely on
/// <c>verb.castCompleteCallback = BurstComplete</c> to start their burst cooldown, so any
/// Ancot Verb.Reset() during gameplay permanently removes turret fire control.
///
/// These guards wrap the Ancot entry points that reset a weapon verb while the weapon is not
/// held by a Pawn: CompWeaponCharge.ForceStopBurst(), CompWeaponCharge.Empty() and
/// EquipmentUtility.VerbRefresh(CompEquippable). Only a non-Pawn caster with a live callback is
/// touched; pawn-held weapons keep the vanilla clear-on-reset behaviour bit for bit.
///
/// ForceStopBurst is reached from Verb_ChargeShoot.TryCastShot() -> UsedOnce() in the middle of
/// Verb.TryCastNextBurstShot(). Restoring the callback inside the finalizer means the remaining
/// lines of TryCastNextBurstShot (burstShotsLeft--, state = Idle, castCompleteCallback()) run
/// exactly once, so the turret enters cooldown with no double invocation.
/// </summary>
internal static class WeaponChargeVerbResetGuard
{
    internal static void Prefix(ThingComp __instance, out Action? __state)
    {
        __state = Capture(AncotReflection.WeaponVerb(__instance.parent));
    }

    internal static void Finalizer(ThingComp __instance, Action? __state)
    {
        Restore(AncotReflection.WeaponVerb(__instance.parent), __state);
    }

    internal static Action? Capture(Verb? verb) =>
        verb != null && !verb.CasterIsPawn ? verb.castCompleteCallback : null;

    internal static void Restore(Verb? verb, Action? saved)
    {
        if (saved == null || verb == null)
        {
            return;
        }

        if (verb.castCompleteCallback == null)
        {
            verb.castCompleteCallback = saved;
        }
    }
}

/// <summary>Guard for the static AncotLibrary.EquipmentUtility.VerbRefresh(CompEquippable).</summary>
internal static class EquipmentVerbRefreshGuard
{
    internal static void Prefix(CompEquippable comp, out Action? __state)
    {
        __state = WeaponChargeVerbResetGuard.Capture(comp?.PrimaryVerb);
    }

    internal static void Finalizer(CompEquippable comp, Action? __state)
    {
        WeaponChargeVerbResetGuard.Restore(comp?.PrimaryVerb, __state);
    }
}
