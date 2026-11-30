using System.Collections.Generic;
using RimWorld;
using Verse;

namespace WhiteGiver.RimIOTCompatFix;

internal static class StorageSyncFix
{
    // Replaces RimIOT.OnItemAdded without its dead StoreUtility.IsInValidBestStorage search.
    internal static bool CleanOnItemAdded(object __instance, Thing thing, ISlotGroupParent container)
    {
        if (RimIOTCompatFix.Api != null && thing != null && container != null)
            AddItem(RimIOTCompatFix.Api, __instance, thing, container);
        return false;
    }

    internal static void RegisterStorageThing(Thing t, IntVec3 c, Map ___map) =>
        ChangeBuildingStorage(t, c, ___map, added: true);

    internal static void DeregisterStorageThing(Thing t, IntVec3 c, Map ___map) =>
        ChangeBuildingStorage(t, c, ___map, added: false);

    private static void ChangeBuildingStorage(Thing? thing, IntVec3 cell, Map? map, bool added)
    {
        RimIOTReflection? api = RimIOTCompatFix.Api;
        if (api == null || thing?.def == null || !thing.def.EverStorable(false) || map?.haulDestinationManager == null) return;
        SlotGroup? slotGroup = map.haulDestinationManager.SlotGroupAt(cell);
        if (slotGroup?.parent is not Building_Storage parent) return;
        object? manager = api.Manager(map);
        if (manager == null) return;
        if (added) AddItem(api, manager, thing, parent);
        else api.RemoveItem(manager, thing, parent);
    }

    private static void AddItem(RimIOTReflection api, object manager, Thing thing, ISlotGroupParent container)
    {
        object? network = api.GetNetworkForContainer(manager, container);
        if (network == null) return;
        api.AddToIndex(network, thing);
        api.ContainerItemDelta(network, container, 1);
        if (api.ShouldEnqueue(manager, network, thing, container)) api.Enqueue(network, thing);
    }

    internal static void PropagateStorageGroupPriority(StorageSettings __instance)
    {
        RimIOTReflection? api = RimIOTCompatFix.Api;
        if (api == null || Current.ProgramState != ProgramState.Playing ||
            __instance.owner is not StorageGroup group || group.Map == null) return;
        object? manager = api.Manager(group.Map);
        if (manager == null) return;

        var notifiedNetworks = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (IStorageGroupMember member in group.members)
        {
            if (member is not ISlotGroupParent parent) continue;
            object? network = api.GetNetworkForContainer(manager, parent);
            if (network != null && notifiedNetworks.Add(network)) api.StorageSettingsChanged(manager, parent);
        }
    }

    internal static void ZoneCellAdded(Zone_Stockpile __instance, IntVec3 sq) => SyncZoneCell(__instance, sq);

    internal static void ZoneCellRemoved(Zone_Stockpile __instance, IntVec3 sq) => SyncZoneCell(__instance, sq);

    private static void SyncZoneCell(Zone_Stockpile zone, IntVec3 cell)
    {
        RimIOTReflection? api = RimIOTCompatFix.Api;
        Map? map = zone.Map;
        object? manager = api?.Manager(map);
        if (api == null || map == null || manager == null) return;

        if (cell.InBounds(map) && map.thingGrid != null)
        {
            List<Thing> things = map.thingGrid.ThingsListAt(cell);
            for (int i = 0; i < things.Count; i++)
            {
                if (!api.IsInputConnector(things[i])) continue;
                api.TopologyChanged(manager);
                return;
            }
        }

        object? network = api.GetNetworkForContainer(manager, zone);
        if (network == null) return;
        object? summary = api.GetSummary(network, zone);
        if (summary != null) api.RecalculateSummary(summary);
        api.MarkDirty(network);
    }

    internal static void GuardReservedDequeue(ref Thing? __result)
    {
        Thing? thing = __result;
        Map? map = thing?.Map;
        if (thing != null && thing.Spawned && map?.reservationManager != null &&
            map.reservationManager.IsReservedByAnyoneOf(thing, Faction.OfPlayer)) __result = null;
    }
}
