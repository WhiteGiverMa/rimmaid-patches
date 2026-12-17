using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WhiteGiver.AncotWeaponTurretFix.Patches;

/// <summary>
/// P2: a weapon mounted in a Building_TurretGun (including Weapon Station) is despawned, and
/// Building_TurretGun.Tick() only ticks <c>GunCompEq.verbTracker.VerbsTick()</c>. The gun's own
/// ThingComps never run, so CompWeaponCharge never recharges and never leaves the empty/reset
/// state while the turret sits idle.
///
/// The postfix ticks exactly that one comp, and only while the gun is an unspawned ThingWithComps
/// that actually carries CompWeaponCharge. Results are cached per gun in a weak table, so a normal
/// turret pays one weak-table probe per tick with no GetComp scan and no allocation. Nothing else
/// is ticked: CompSustainedShoot.CompTick() assumes Pawn.CurJob is non-null and must not run for a
/// turret.
/// </summary>
internal static class TurretWeaponChargeTickPatch
{
    private sealed class Entry
    {
        internal ThingComp? ChargeComp;
    }

    private static readonly ConditionalWeakTable<Thing, Entry> Cache = new();
    private static readonly ConditionalWeakTable<Thing, Entry>.CreateValueCallback EntryFactory = CreateEntry;

    internal static void Postfix(Building_TurretGun __instance)
    {
        if (__instance.Destroyed || !__instance.Spawned)
        {
            return;
        }

        if (__instance.gun is not ThingWithComps gun || gun.Destroyed || gun.Spawned)
        {
            return;
        }

        if (AncotReflection.WeaponChargeType == null)
        {
            return;
        }

        try
        {
            Cache.GetValue(gun, EntryFactory).ChargeComp?.CompTick();
        }
        catch (Exception exception)
        {
            // Never let one broken charge comp abort Building_TurretGun.Tick for this turret.
            Log.ErrorOnce(AncotWeaponTurretFix.LogPrefix + " failed to tick the mounted CompWeaponCharge: " + exception, 0x1A0C7E55);
        }
    }

    private static Entry CreateEntry(Thing gun) => new() { ChargeComp = FindChargeComp(gun) };

    private static ThingComp? FindChargeComp(Thing gun)
    {
        if (gun is not ThingWithComps comps)
        {
            return null;
        }

        List<ThingComp> all = comps.AllComps;
        for (int i = 0; i < all.Count; i++)
        {
            if (AncotReflection.WeaponChargeType!.IsInstanceOfType(all[i]))
            {
                return all[i];
            }
        }

        return null;
    }
}
