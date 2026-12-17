using System;
using HarmonyLib;
using Verse;

namespace WhiteGiver.AncotWeaponTurretFix.Patches;

/// <summary>
/// P1: AncotLibrary.CompSustainedShoot.VerbReset() calls
/// <c>((Verb)Verb).CasterPawn.stances.CancelBusyStanceSoft()</c>. With a turret caster there is
/// no CasterPawn, so the method throws right after Verb.Reset() already wiped the turret burst
/// callback.
///
/// The upstream body is kept for real Pawns with a stance tracker. Every other case performs the
/// same reset itself, preserves castCompleteCallback and mirrors the cached-field reset.
/// </summary>
internal static class SustainedShootResetPatch
{
    internal static bool Prefix(ThingComp __instance)
    {
        Verb? verb = AncotReflection.WeaponVerb(__instance.parent);
        if (verb == null || !AncotReflection.IsSustainedShootVerb(verb))
        {
            AncotReflection.ResetSustainedShootFields(__instance);
            return false;
        }

        Pawn? pawn = verb.caster as Pawn;
        if (pawn?.stances == null)
        {
            Action? savedCallback = verb.castCompleteCallback;
            verb.Reset();
            if (savedCallback != null && verb.castCompleteCallback == null)
            {
                verb.castCompleteCallback = savedCallback;
            }

            AncotReflection.ResetSustainedShootFields(__instance);
            return false;
        }

        return true;
    }
}
