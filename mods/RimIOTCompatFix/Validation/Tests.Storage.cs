using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

internal static partial class GreenTests
{
    private static void RunStorageGreen()
    {
        foreach (bool subclass in new[] { false, true }) ShelfUpdatesAreImmediate(subclass);
        StorageGroupPriorityPropagatesOncePerNetwork();
        ZoneCellsAndConnectorsSynchronize();
        ReservedThingsAreNotDequeuedForTeleport();
        Console.WriteLine("GREEN: shelf/subclass real-time sync, dead-search removal, grouped priorities, zone mutations/topology and reserved dequeue guard passed.");
    }

    private static void ShelfUpdatesAreImmediate(bool subclass)
    {
        Qa.ResetScenario();
        Building_Storage shelf = Qa.NewShelf(CarryScenario.DestinationCell, subclass: subclass);
        Building iface = Qa.NewInterface(CarryScenario.InterfaceCell);
        object network = Qa.NewNetwork(iface, shelf);
        Qa.Invoke(network, "RebuildIndexIfDirty");
        Qa.BestStorageProbeCalls = 0;

        Thing item = Qa.NewItem(CarryScenario.DestinationCell, 5);
        Qa.Check((bool)Qa.Invoke(network, "HasDef", Qa.SteelDef)!,
            $"Shelf registration (subclass={subclass}) did not immediately index the item def.");
        object? summary = Qa.Summary(network, shelf);
        Qa.Check(summary != null && Qa.Field<int>(summary, "storedItemCount") == 1,
            $"Shelf registration (subclass={subclass}) did not immediately increment storedItemCount.");
        Qa.Check(Qa.BestStorageProbeCalls == 0,
            $"Shelf registration (subclass={subclass}) invoked the dead IsInValidBestStorage search.");

        item.DeSpawn();
        summary = Qa.Summary(network, shelf);
        Qa.Check(!(bool)Qa.Invoke(network, "HasDef", Qa.SteelDef)! && summary != null &&
                 Qa.Field<int>(summary, "storedItemCount") == 0,
            $"Shelf deregistration (subclass={subclass}) did not immediately remove index/summary state.");
        Qa.Check(Qa.BestStorageProbeCalls == 0,
            $"Shelf deregistration (subclass={subclass}) unexpectedly invoked storage search.");
    }

    private static void StorageGroupPriorityPropagatesOncePerNetwork()
    {
        Qa.ResetScenario();
        Building_Storage first = Qa.NewShelf(CarryScenario.DestinationCell);
        Building_Storage second = Qa.NewShelf(CarryScenario.SecondCell);
        IntVec3 thirdCell = new(14, 0, 10);
        Building_Storage third = Qa.NewShelf(thirdCell);
        Building firstIface = Qa.NewInterface(CarryScenario.InterfaceCell);
        Building secondIface = Qa.NewInterface(new IntVec3(5, 0, 2));
        object firstNetwork = Qa.NewNetwork(firstIface, first, second);
        object secondNetwork = Qa.NewNetwork(secondIface, third);

        StorageGroup group = Qa.Map.storageGroups.NewGroup("QaGroup");
        foreach (Building_Storage shelf in new[] { first, second, third })
        {
            shelf.storageGroup = group;
            group.members.Add(shelf);
        }
        foreach (object network in new[] { firstNetwork, secondNetwork })
        {
            Qa.Invoke(network, "RebuildContainerSummaries");
            Qa.Invoke(network, "RebuildAcceptedContainersIndex");
        }

        Qa.SettingsChangedCalls = 0;
        group.GetStoreSettings().Priority = StoragePriority.Critical;
        Qa.Check(Qa.SettingsChangedCalls == 2,
            $"StorageGroup priority propagated {Qa.SettingsChangedCalls} times instead of once per each of two networks.");
        Qa.Check((StoragePriority)AccessTools.Property(Qa.NetworkType, "MaxPriority").GetValue(firstNetwork)! == StoragePriority.Critical &&
                 (StoragePriority)AccessTools.Property(Qa.NetworkType, "MaxPriority").GetValue(secondNetwork)! == StoragePriority.Critical,
            "StorageGroup priority did not update MaxPriority on both networks.");
        bool summariesUpdated = new[] { (firstNetwork, first), (firstNetwork, second), (secondNetwork, third) }.All(pair =>
        {
            object? summary = Qa.Summary(pair.Item1, pair.Item2);
            return summary != null && Qa.Field<StoragePriority>(summary, "priority") == StoragePriority.Critical;
        });
        Qa.Check(summariesUpdated, "StorageGroup priority did not update every member ContainerSummary.");
    }

    private static void ZoneCellsAndConnectorsSynchronize()
    {
        Qa.ResetScenario();
        Building_Storage shelf = Qa.NewShelf(CarryScenario.DestinationCell);
        Building iface = Qa.NewInterface(CarryScenario.InterfaceCell);
        object network = Qa.NewNetwork(iface, shelf);
        Zone_Stockpile zone = Qa.NewZone(network);
        IntVec3 normalCell = new(14, 0, 12);
        IntVec3 connectorCell = new(15, 0, 12);
        Qa.NewItem(normalCell, 4);

        zone.AddCell(normalCell);
        object? summary = Qa.Summary(network, zone);
        Qa.Check(summary != null && Qa.Field<int>(summary, "totalCells") == 1 &&
                 Qa.Field<int>(summary, "storedItemCount") == 1 && Qa.Field<bool>(network, "dirty"),
            "Zone AddCell did not recalculate summary and dirty the item index.");
        Qa.BestStorageProbeCalls = 0; // Exclude vanilla ListerHaulables' independent AddCell recalculation.
        Qa.Check((bool)Qa.Invoke(network, "HasDef", Qa.SteelDef)! && Qa.BestStorageProbeCalls == 0,
            "Zone item registration did not use the clean immediate index path.");

        zone.RemoveCell(normalCell);
        summary = Qa.Summary(network, zone);
        Qa.Check(summary != null && Qa.Field<int>(summary, "totalCells") == 0 &&
                 Qa.Field<int>(summary, "storedItemCount") == 0 && Qa.Field<bool>(network, "dirty") &&
                 !(bool)Qa.Invoke(network, "HasDef", Qa.SteelDef)!,
            "Zone RemoveCell did not evict left-behind items from summary/index state.");

        Qa.NewConnector(connectorCell, network, input: true);
        AccessTools.Field(Qa.ManagerType, "topologyDirty").SetValue(Qa.Manager, false);
        zone.AddCell(connectorCell);
        Qa.Check(Qa.Field<bool>(Qa.Manager, "topologyDirty"),
            "Adding a zone cell containing an InputConnector did not mark topology dirty.");
        AccessTools.Field(Qa.ManagerType, "topologyDirty").SetValue(Qa.Manager, false);
        zone.RemoveCell(connectorCell);
        Qa.Check(Qa.Field<bool>(Qa.Manager, "topologyDirty"),
            "Removing a zone cell containing an InputConnector did not mark topology dirty.");
    }

    private static void ReservedThingsAreNotDequeuedForTeleport()
    {
        Qa.ResetScenario();
        Building_Storage shelf = Qa.NewShelf(CarryScenario.DestinationCell);
        Thing item = Qa.NewItem(CarryScenario.DestinationCell, 5);
        Building iface = Qa.NewInterface(CarryScenario.InterfaceCell);
        object network = Qa.NewNetwork(iface, shelf);
        Pawn pawn = Qa.NewPawn(CarryScenario.PawnCell);
        Job job = Qa.NewJob(pawn, JobDefOf.HaulToCell, CarryScenario.DestinationCell, iface);
        job.SetTarget(TargetIndex.A, item);
        Qa.Check(pawn.Reserve(item, job), "Could not establish the reserved-item fixture.");
        Qa.Invoke(network, "EnqueueForRebalance", item);
        Qa.Check(Qa.Invoke(network, "DequeueForRebalance") == null,
            "Reserved item was returned for RimIOT background teleport.");

        Qa.Map.reservationManager.Release(item, pawn, job);
        Qa.Invoke(network, "EnqueueForRebalance", item);
        Qa.Check(ReferenceEquals(Qa.Invoke(network, "DequeueForRebalance"), item),
            "Unreserved item was not returned normally by DequeueForRebalance.");
    }
}
