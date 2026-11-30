using System;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace WhiteGiver.RimIOTCompatFix;

internal static class DepositFix
{
    internal static bool PrefixNoCount(Pawn_CarryTracker __instance, IntVec3 dropLoc, ThingPlaceMode mode,
        out Thing? resultingThing, ref bool __result) => Guard(__instance, dropLoc, mode, out resultingThing, ref __result);

    internal static bool PrefixCount(Pawn_CarryTracker __instance, IntVec3 dropLoc, int count, ThingPlaceMode mode,
        out Thing? resultingThing, ref bool __result) => Guard(__instance, dropLoc, mode, out resultingThing, ref __result);

    private static bool Guard(Pawn_CarryTracker tracker, IntVec3 dropLoc, ThingPlaceMode mode,
        out Thing? resultingThing, ref bool result)
    {
        resultingThing = null;
        RimIOTReflection? api = RimIOTCompatFix.Api;
        Pawn? pawn = tracker.pawn;
        Job? job = pawn?.jobs?.curJob;
        Thing? marker = job != null && job.targetC.HasThing ? job.targetC.Thing : null;
        if (api == null || pawn == null || job == null || marker == null || !api.InterfaceType.IsInstanceOfType(marker))
            return true; // Not an IOT-marked job: exact vanilla passthrough.

        if (!IsDepositCall(job, dropLoc, mode)) return true;

        // Consume RimIOT's marker exactly once. Later vanilla fallback cells may be redirected afresh by RedirectGuard.
        job.SetTarget(TargetIndex.C, LocalTargetInfo.Invalid);
        Thing? carried = tracker.CarriedThing;
        if (carried == null) return Reject(out resultingThing, ref result);

        Map? map = pawn.Map;
        if (!marker.Spawned || !api.IsPowered(marker) || !pawn.Position.AdjacentTo8WayOrInside(marker.Position) ||
            map == null || !dropLoc.InBounds(map)) return Reject(out resultingThing, ref result);

        SlotGroup? slotGroup = StoreUtility.GetSlotGroup(dropLoc, map);
        object? manager = api.Manager(map);
        if (slotGroup?.parent == null || manager == null || marker is not Building interfaceBuilding)
            return Reject(out resultingThing, ref result);

        object? interfaceNetwork = api.GetNetworkFor(manager, interfaceBuilding);
        object? destinationNetwork = api.GetNetworkForContainer(manager, slotGroup.parent);
        if (interfaceNetwork == null || !ReferenceEquals(interfaceNetwork, destinationNetwork))
            return Reject(out resultingThing, ref result);
        if (slotGroup.parent is IHaulDestination destination && !destination.HaulDestinationEnabled)
            return Reject(out resultingThing, ref result);
        if (!dropLoc.IsValidStorageFor(map, carried) || dropLoc.ContainsStaticFire(map) || dropLoc.IsForbidden(pawn))
            return Reject(out resultingThing, ref result);

        // Preserve the original count/mode/callback and all vanilla partial-stack/fallback semantics.
        return true;
    }

    private static bool IsDepositCall(Job job, IntVec3 dropLoc, ThingPlaceMode mode)
    {
        if (mode != ThingPlaceMode.Direct || !job.targetB.IsValid || job.targetB.HasThing || dropLoc != job.targetB.Cell ||
            job.haulMode == HaulMode.ToCellNonStorage || job.def == null) return false;
        if (job.def == JobDefOf.DoBill || job.def == JobDefOf.RecolorApparel || job.def == JobDefOf.RefuelAtomic ||
            job.def == JobDefOf.RearmTurretAtomic) return false;
        return !typeof(JobDriver_HaulToContainer).IsAssignableFrom(job.def.driverClass);
    }

    private static bool Reject(out Thing? resultingThing, ref bool result)
    {
        resultingThing = null;
        result = false;
        return false; // Keep the carried stack in innerContainer; never dump it at the pawn's feet.
    }
}

internal static class PickupFix
{
    internal static bool Prefix(Pawn_CarryTracker __instance, Thing item, int count, bool reserve, ref int __result)
    {
        RimIOTReflection? api = RimIOTCompatFix.Api;
        Pawn? pawn = __instance.pawn;
        if (api == null || pawn == null || item == null) return true;

        bool retrieve = api.IsRetrieveScenario(pawn, item);
        if (!retrieve && !IsGenericNetworkPickup(api, pawn, item)) return true;

        Job? job = pawn.jobs?.curJob;
        if (retrieve && job?.targetC.HasThing == true && api.InterfaceType.IsInstanceOfType(job.targetC.Thing))
            job.SetTarget(TargetIndex.C, LocalTargetInfo.Invalid);

        if (pawn.Dead || pawn.Downed) return true; // Preserve vanilla's normal error and zero result.
        if (item.Destroyed)
        {
            __result = 0;
            return false;
        }
        int available = __instance.AvailableStackSpace(item.def);
        if (available <= 0 || count <= 0 || item.stackCount <= 0)
        {
            __result = 0;
            return false;
        }

        // Pawn_CarryTracker.innerContainer is oneStackOnly. Vanilla SplitOff precedes TryAdd and has no rollback
        // when an incompatible carried stack makes TryAdd return zero, so reject that unsafe case up front.
        if ((__instance.CarriedThing != null && !__instance.CarriedThing.CanStackWith(item)) ||
            !__instance.innerContainer.CanAcceptAnyOf(item, canMergeWithExistingStacks: true))
        {
            __result = 0;
            return false;
        }

        // Vanilla performs the actual split, add, reservation, selection and resource update, even at range.
        return true;
    }

    private static bool IsGenericNetworkPickup(RimIOTReflection api, Pawn pawn, Thing item)
    {
        Map? map = pawn.Map;
        if (map == null || !item.Spawned || pawn.jobs?.curJob?.def == JobDefOf.HaulToCell ||
            pawn.RaceProps?.ToolUser != true) return false;
        if (pawn.IsMutant && pawn.mutant?.Def?.disableEatingAtTable == true) return false;
        if (pawn.health?.capacities?.CapableOf(PawnCapacityDefOf.Manipulation) != true) return false;

        object? manager = api.Manager(map);
        SlotGroup? slotGroup = StoreUtility.GetSlotGroup(item.Position, map);
        object? network = manager == null || slotGroup?.parent == null
            ? null
            : api.GetNetworkForContainer(manager, slotGroup.parent);
        if (network == null || api.NetworkInterfaces.GetValue(network) is not IEnumerable<Building> interfaces) return false;

        foreach (Building building in interfaces)
        {
            if (api.InterfaceType.IsInstanceOfType(building) && building.Spawned && api.IsPowered(building) &&
                pawn.Position.AdjacentTo8WayOrInside(building.Position)) return true;
        }
        return false;
    }
}

internal static class RedirectGuard
{
    private const string PickUpAndHaulUnloadJob = "UnloadYourHauledInventory";

    internal static bool Prefix(Pawn pawn, ref LocalTargetInfo dest, Job curJob)
    {
        if (curJob == null || curJob.targetC.IsValid) return false;
        bool allowed = (curJob.def == JobDefOf.HaulToCell && curJob.haulMode == HaulMode.ToCellStorage) ||
                       curJob.def?.defName == PickUpAndHaulUnloadJob;
        if (!allowed || dest.HasThing || !curJob.targetB.IsValid || curJob.targetB.HasThing ||
            dest.Cell != curJob.targetB.Cell) return false;
        return true;
    }
}
