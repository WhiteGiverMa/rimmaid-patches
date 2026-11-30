using System.Reflection;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

internal sealed class CarryScenario
{
    internal required Pawn Pawn { get; init; }
    internal required Building_Storage Shelf { get; init; }
    internal required Building Interface { get; init; }
    internal required object Network { get; init; }
    internal required Job Job { get; init; }
    internal required Thing Carried { get; init; }
    internal static readonly IntVec3 PawnCell = new(2, 0, 2);
    internal static readonly IntVec3 InterfaceCell = new(3, 0, 2);
    internal static readonly IntVec3 DestinationCell = new(10, 0, 10);
    internal static readonly IntVec3 SecondCell = new(12, 0, 10);
}

internal static class TestScenarios
{
    internal static CarryScenario Deposit(int existing = 0, ThingDef? existingDef = null, JobDef? jobDef = null,
        HaulMode haulMode = HaulMode.ToCellStorage)
    {
        Qa.ResetScenario();
        Building_Storage shelf = Qa.NewShelf(CarryScenario.DestinationCell);
        if (existing > 0) Qa.NewItem(CarryScenario.DestinationCell, existing, existingDef ?? Qa.SteelDef);
        Building iface = Qa.NewInterface(CarryScenario.InterfaceCell);
        object network = Qa.NewNetwork(iface, shelf);
        Pawn pawn = Qa.NewPawn(CarryScenario.PawnCell);
        Thing carried = Qa.NewUnspawnedItem(100);
        Qa.GiveCarried(pawn, carried);
        Job job = Qa.NewJob(pawn, jobDef ?? JobDefOf.HaulToCell, CarryScenario.DestinationCell, iface, haulMode);
        return new CarryScenario { Pawn = pawn, Shelf = shelf, Interface = iface, Network = network, Job = job, Carried = carried };
    }

    internal static CarryScenario Pickup(int sourceCount = 10)
    {
        Qa.ResetScenario();
        Building_Storage shelf = Qa.NewShelf(CarryScenario.DestinationCell);
        Thing source = Qa.NewItem(CarryScenario.DestinationCell, sourceCount);
        Building iface = Qa.NewInterface(CarryScenario.InterfaceCell);
        object network = Qa.NewNetwork(iface, shelf);
        Pawn pawn = Qa.NewPawn(CarryScenario.PawnCell);
        Job job = Qa.NewJob(pawn, JobDefOf.HaulToCell, CarryScenario.DestinationCell, iface);
        return new CarryScenario { Pawn = pawn, Shelf = shelf, Interface = iface, Network = network, Job = job, Carried = source };
    }

    internal static CarryScenario FeetDrop()
    {
        Qa.ResetScenario();
        Building_Storage target = Qa.NewShelf(CarryScenario.DestinationCell);
        Building_Storage blocked = Qa.NewShelf(CarryScenario.SecondCell);
        Qa.NewItem(CarryScenario.DestinationCell, 1, Qa.OtherDef);
        Qa.NewBlocker(CarryScenario.SecondCell);
        Building iface = Qa.NewInterface(CarryScenario.InterfaceCell);
        object network = Qa.NewNetwork(iface, target, blocked);
        Pawn pawn = Qa.NewPawn(CarryScenario.PawnCell);
        Thing carried = Qa.NewUnspawnedItem(100);
        Qa.GiveCarried(pawn, carried);
        Job job = Qa.NewJob(pawn, JobDefOf.HaulToCell, CarryScenario.DestinationCell, iface);
        return new CarryScenario { Pawn = pawn, Shelf = target, Interface = iface, Network = network, Job = job, Carried = carried };
    }

    internal static object?[] InvokeRedirect(CarryScenario scenario, LocalTargetInfo destination)
    {
        Type type = Qa.RimAssembly.GetType("RimIOT.Patch_StartPath_NetworkItemRedirect", true)!;
        MethodInfo method = AccessTools.Method(type, "TryRedirectCarryToInterface",
            new[] { typeof(Pawn), typeof(LocalTargetInfo).MakeByRefType(), typeof(Job) })!;
        object?[] args = { scenario.Pawn, destination, scenario.Job };
        try { method.Invoke(null, args); }
        catch (TargetInvocationException exception) when (exception.InnerException != null) { ExceptionDispatchInfo.Capture(exception.InnerException).Throw(); }
        return args;
    }

    internal static object?[] InvokeStorePrefix(string typeName, Thing thing, Pawn carrier, bool cellOnly)
    {
        Type type = Qa.RimAssembly.GetType(typeName, true)!;
        MethodInfo method = type.GetMethods(BindingFlags.Static | BindingFlags.NonPublic).Single(method => method.Name == "Prefix");
        object?[] args = cellOnly
            ? new object?[] { thing, carrier, Qa.Map, StoragePriority.Unstored, Qa.PlayerFaction, IntVec3.Invalid, false, false }
            : new object?[] { thing, carrier, Qa.Map, StoragePriority.Unstored, Qa.PlayerFaction, IntVec3.Invalid, null, false, false };
        try { method.Invoke(null, args); }
        catch (TargetInvocationException exception) when (exception.InnerException != null) { ExceptionDispatchInfo.Capture(exception.InnerException).Throw(); }
        return args;
    }

    internal static void ClearCarried(Pawn pawn) => pawn.carryTracker.innerContainer.Clear();
}
