using HarmonyLib;
using Verse;

namespace WhiteGiver.AncotWeaponTurretFix.Patches;

/// <summary>
/// P0: AncotLibrary.CompWeaponCharge.Notify_AISwitchSecondVerb() runs
/// <c>!CasterPawn.Faction.IsPlayer</c>. On a turret or weapon station the verb caster is a
/// Building, so CasterPawn is null and the AI switch throws a NullReferenceException inside
/// Verb.TryCastNextBurstShot(). That exception skips the burst tail (burstShotsLeft--,
/// state = Idle, castCompleteCallback()) and the turret re-fires every tick.
///
/// The AI mode switch only makes sense for a faction-owned Pawn, so anything else is skipped:
/// a player turret keeps whatever mode it has, an enemy turret cannot flip modes, and a Pawn
/// without a faction does not dereference a null Faction. A normal faction Pawn runs the
/// upstream method untouched.
/// </summary>
internal static class AiSwitchSecondVerbPatch
{
    internal static bool Prefix(ThingComp __instance)
    {
        Verb? verb = AncotReflection.WeaponVerb(__instance.parent);
        if (verb == null)
        {
            return false;
        }

        if (verb.caster is not Pawn pawn)
        {
            return false;
        }

        return pawn.Faction != null;
    }
}
