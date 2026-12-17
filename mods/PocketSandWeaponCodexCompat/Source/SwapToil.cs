using System;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace WhiteGiver.PocketSandWeaponCodexCompat;

internal static class SwapToil
{
    internal static void Equip(JobDriver driver, UpstreamContract contract, bool fromFloor)
    {
        if (!TryEquip(driver, contract, fromFloor)) driver.EndJobWith(JobCondition.Incompletable);
        else if (!driver.job.targetA.HasThing) driver.EndJobWith(JobCondition.Succeeded);
    }

    private static bool TryEquip(JobDriver driver, UpstreamContract contract, bool fromFloor)
    {
        var pawn = driver.pawn;
        if (!CodexCompat.CanUse(pawn) || driver.job == null) return false;

        var equipment = pawn.equipment;
        var inventory = pawn.inventory.innerContainer;
        var held = equipment.Primary;
        var target = driver.job.targetA;
        var next = target.Thing as ThingWithComps;
        if (target.IsValid && next == null) return false;
        if (held != driver.job.targetB.Thing) return false;
        bool orderedFromStorage = driver.job.count == CodexCompat.StoredTargetMarker;
        if ((fromFloor && orderedFromStorage) || (next == null && (fromFloor || orderedFromStorage))) return false;
        if (next != null && (next.Destroyed || next.Discarded || next.GetComp<CompEquippable>() == null
            || equipment.Contains(next))) return false;

        Codex? source = null;
        ThingOwner? nextOwner = next?.holdingOwner;
        if (next != null)
        {
            if (fromFloor)
            {
                if (!next.Spawned || next.Map != pawn.Map) return false;
            }
            else if (nextOwner == inventory)
            {
                if (!inventory.Contains(next) || !CodexCompat.ValidWeapon(pawn, next)) return false;
            }
            else if (nextOwner?.Owner is Building_OutfitStand stand)
            {
                // Stock right-click on an outfit stand uses JobDefOf.Equip, which
                // Pocket Sand also replaces. Keep that real holder path intact.
                if (orderedFromStorage || !stand.Spawned || stand.Map != pawn.Map || !nextOwner.Contains(next)) return false;
            }
            else
            {
                source = CodexCompat.Locate(pawn, next);
                if (source == null || !CodexCompat.ValidWeapon(pawn, next)) return false;
            }
        }

        var memory = ReturnMemory.Current;
        var preferred = held == null ? null : memory?.Preferred(pawn, held);
        bool split = next != null && next.def.stackLimit > 1 && next.stackCount > 1;
        var originCell = fromFloor ? next!.Position : IntVec3.Invalid;
        var originMap = fromFloor ? next!.Map : null;
        int sourceIndex = source?.Weapons.IndexOf(next!) ?? -1;
        Codex? returned = null;
        ThingWithComps? detached = null;
        bool equipped = false;

        try
        {
            // Vacate before stowing held, so a full codex can swap in place.
            if (source != null)
            {
                if (split) detached = (ThingWithComps)next!.SplitOff(1);
                else
                {
                    source.Weapons.RemoveAt(sourceIndex);
                    detached = next;
                }
            }

            if (held != null)
            {
                // Switching to a codex always prefers the new source. A missing
                // or full remembered origin never redirects to another codex.
                var destination = source ?? (preferred == null ? null : contract.WornCodices(pawn)
                    .FirstOrDefault(c => c.Apparel == preferred && c.CanStore(held)));
                if (destination?.CanStore(held) == true)
                {
                    // Notify_Unequipped is user mod code and can throw after
                    // the vanilla owner has already detached the item.
                    try { equipment.Remove(held); }
                    finally
                    {
                        if (IsDetached(held) && !destination.Weapons.Contains(held))
                        {
                            destination.Weapons.Add(held);
                            returned = destination;
                        }
                    }
                    if (returned == null) return false;
                }
                else if (!StowInInventoryOrOnFloor(pawn, held, preferred))
                {
                    return false;
                }
                if (equipment.Primary != null) return false;
                memory?.Forget(pawn, held);
            }

            if (next == null)
            {
                equipped = true;
                return true;
            }

            if (detached == null)
            {
                if (split) detached = (ThingWithComps)next.SplitOff(1);
                else if (fromFloor)
                {
                    next.DeSpawn();
                    detached = next;
                }
                else if (nextOwner?.Remove(next) == true) detached = next;
                else return false;
            }

            equipment.MakeRoomFor(detached);
            equipment.AddEquipment(detached);
            equipped = equipment.Contains(detached);
            if (!equipped) return false;
            if (source != null) memory?.Remember(pawn, detached, source.Apparel);
            if (pawn.Spawned && pawn.Map is { } map)
                detached.def.soundInteract?.PlayOneShot(new TargetInfo(pawn.Position, map));
            return true;
        }
        finally
        {
            // AddEquipment can likewise throw after the owner has taken the item.
            // The actual owner's state decides whether rolling back is still legal.
            if (!equipped && (detached == null || !equipment.Contains(detached)))
            {
                try
                {
                    if (returned != null && held != null && equipment.Primary == null && returned.Weapons.Remove(held))
                    {
                        try { equipment.AddEquipment(held); }
                        finally
                        {
                            if (equipment.Contains(held) && preferred != null) memory?.Remember(pawn, held, preferred);
                            else if (IsDetached(held)) returned.Weapons.Add(held);
                        }
                    }
                }
                finally
                {
                    if (detached != null && IsDetached(detached))
                    {
                        if (split && !next!.Destroyed) next.TryAbsorbStack(detached, respectStackLimit: false);
                        if (IsDetached(detached))
                        {
                            if (source != null) source.Weapons.Insert(Math.Min(sourceIndex, source.Weapons.Count), detached);
                            else if (nextOwner?.TryAdd(detached, canMergeWithExistingStacks: false) != true
                                && (originMap == null || !GenPlace.TryPlaceThing(detached, originCell, originMap, ThingPlaceMode.Near)))
                            {
                                // Last resort if another mod changed the owner during AddEquipment.
                                if (!inventory.TryAdd(detached, canMergeWithExistingStacks: false) && pawn.MapHeld is { } map)
                                    GenPlace.TryPlaceThing(detached, pawn.Position, map, ThingPlaceMode.Near);
                            }
                        }
                    }
                }
            }
        }
    }

    private static bool StowInInventoryOrOnFloor(Pawn pawn, ThingWithComps held, Apparel? preferred)
    {
        var equipment = pawn.equipment;
        var inventory = pawn.inventory.innerContainer;
        try
        {
            if (inventory.TryAddOrTransfer(held) || !equipment.Contains(held)) return !IsDetached(held);
            return pawn.MapHeld != null && equipment.TryDropEquipment(held, out _, pawn.Position, forbid: false);
        }
        finally
        {
            // A failed/throwing inventory transfer can have removed the weapon
            // and then restored it while firing the equipment-removal hook.
            if (IsDetached(held) && equipment.Primary == null) equipment.AddEquipment(held);
            if (equipment.Primary == held && preferred != null) ReturnMemory.Current?.Remember(pawn, held, preferred);
        }
    }

    internal static bool Drop(JobDriver driver, bool wasEquipment)
    {
        var pawn = driver.pawn;
        if (CodexCompat.CanUse(pawn) && driver.job != null && driver.job.targetA.Thing is ThingWithComps target && !target.Destroyed)
        {
            if (wasEquipment ? pawn.equipment.Contains(target) : pawn.inventory.innerContainer.Contains(target)) return true;
            if (!wasEquipment && CodexCompat.Locate(pawn, target) is { } source
                && pawn.Spawned && pawn.Map is { } map && pawn.Position.InBounds(map))
            {
                int index = source.Weapons.IndexOf(target);
                source.Weapons.RemoveAt(index);
                bool placed = false;
                try
                {
                    // A free slot (rather than a partial merge into a near-full
                    // ground stack) is required for unambiguous failure rollback.
                    placed = GenPlace.TryPlaceThing(target, pawn.Position, map, ThingPlaceMode.Near, out var dropped,
                        extraValidator: target.def.stackLimit <= 1 ? null : cell => cell.GetThingList(map)
                            .All(existing => !existing.CanStackWith(target)));
                    if (placed)
                    {
                        dropped?.SetForbidden(false, warnOnFail: false);
                        ReturnMemory.Current?.Forget(pawn, target);
                        return false;
                    }
                }
                finally
                {
                    if (!placed && IsDetached(target)) source.Weapons.Insert(Math.Min(index, source.Weapons.Count), target);
                }
            }
        }
        driver.EndJobWith(JobCondition.Incompletable);
        return false;
    }

    private static bool IsDetached(Thing thing) => !thing.Destroyed && !thing.Spawned && thing.holdingOwner == null;
}
