using RimWorld;
using Verse;
using Verse.AI;

internal static partial class RedTests
{
    private static void RunRedBehavior()
    {
        StoreSearchSkipsFullSummary();
        DepositDropsAtFeetAndSwallowsCallback();
        DepositCountLeavesRemainderAndSwallowsCallback();
        PickupLosesSplitStack();
        PickupIgnoresReservationAndHealth();
        RedirectClobbersBillTarget();
        Console.WriteLine("RED: confirmed upstream full-summary candidate skip, feet drop, callback/remainder loss, pickup split loss, missing reserve/health guards, and targetC clobbering.");
    }

    private static void StoreSearchSkipsFullSummary()
    {
        CarryScenario scenario = TestScenarios.Deposit(existing: 70);
        Thing probe = Qa.NewUnspawnedItem(1);
        object?[] cell = TestScenarios.InvokeStorePrefix("RimIOT.Patch_StoreUtility_TryFindBestCellFor", probe, scenario.Pawn, cellOnly: true);
        Qa.Check(!(bool)cell[7]! && !((IntVec3)cell[5]!).IsValid, "Upstream cell prefix did not skip the full-summary partial-stack shelf.");
        object?[] storage = TestScenarios.InvokeStorePrefix("RimIOT.Patch_StoreUtility_TryFindBest", probe, scenario.Pawn, cellOnly: false);
        Qa.Check(!(bool)storage[7]! && !((IntVec3)storage[5]!).IsValid && storage[6] == null,
            "Upstream storage prefix did not skip the full-summary partial-stack shelf.");
    }

    private static void DepositDropsAtFeetAndSwallowsCallback()
    {
        CarryScenario scenario = TestScenarios.FeetDrop();
        int placed = 0;
        bool result = scenario.Pawn.carryTracker.TryDropCarriedThing(CarryScenario.DestinationCell, ThingPlaceMode.Direct,
            out Thing? resulting, (_, added) => placed += added);
        Qa.Check(result, $"Upstream failed-deposit path did not falsely report success (carried={scenario.Pawn.carryTracker.CarriedThing?.stackCount}, target={Qa.ItemsAt(CarryScenario.DestinationCell)}, second={Qa.ItemsAt(CarryScenario.SecondCell)}, feet={Qa.ItemsAt(CarryScenario.PawnCell)}, resulting={resulting?.stackCount}).");
        Qa.Check(scenario.Pawn.carryTracker.CarriedThing == null && Qa.ItemsAt(CarryScenario.PawnCell, Qa.SteelDef) == 100,
            "Upstream failed deposit did not drop the whole stack at pawn.Position.");
        Qa.Check(placed == 0 && resulting != null && !scenario.Job.targetC.IsValid,
            "Upstream deposit preserved placedAction or the IOT marker unexpectedly.");
    }

    private static void DepositCountLeavesRemainderAndSwallowsCallback()
    {
        CarryScenario scenario = TestScenarios.Deposit();
        int placed = 0;
        bool result = scenario.Pawn.carryTracker.TryDropCarriedThing(CarryScenario.DestinationCell, 30, ThingPlaceMode.Direct,
            out Thing? resulting, (_, added) => placed += added);
        Qa.Check(result && Qa.ItemsAt(CarryScenario.DestinationCell) == 30 && scenario.Pawn.carryTracker.CarriedThing?.stackCount == 70,
            "Upstream count deposit did not expose the 30/70 remainder seam.");
        Qa.Check(placed == 0 && resulting != null && !scenario.Job.targetC.IsValid,
            "Upstream count deposit did not swallow placedAction as expected.");
    }

    private static void PickupLosesSplitStack()
    {
        CarryScenario scenario = TestScenarios.Pickup();
        Thing incompatible = Qa.NewUnspawnedItem(1, Qa.OtherDef);
        Qa.GiveCarried(scenario.Pawn, incompatible);
        Thing source = scenario.Carried;
        int result = scenario.Pawn.carryTracker.TryStartCarry(source, 5, reserve: true);
        Qa.Check(result == 0 && source.stackCount == 5 && scenario.Pawn.carryTracker.CarriedThing == incompatible,
            "Upstream incompatible pickup did not fail through the expected TryAdd seam.");
        Qa.Check(Qa.ItemsAt(CarryScenario.PawnCell, Qa.SteelDef) == 5,
            "Upstream incompatible pickup did not drop the split stack at pawn.Position.");
    }

    private static void PickupIgnoresReservationAndHealth()
    {
        CarryScenario normal = TestScenarios.Pickup();
        int result = normal.Pawn.carryTracker.TryStartCarry(normal.Carried, 5, reserve: true);
        Qa.Check(result == 5 && normal.Pawn.carryTracker.CarriedThing?.stackCount == 5 && !normal.Job.targetC.IsValid,
            "Upstream normal remote pickup fixture failed.");
        Qa.Check(!Qa.Map.reservationManager.IsReservedByAnyoneOf(normal.Pawn.carryTracker.CarriedThing, Qa.PlayerFaction),
            "Upstream pickup unexpectedly honored reserve=true.");

        foreach (PawnHealthState state in new[] { PawnHealthState.Dead, PawnHealthState.Down })
        {
            CarryScenario scenario = TestScenarios.Pickup();
            Qa.SetHealth(scenario.Pawn, state);
            int taken = scenario.Pawn.carryTracker.TryStartCarry(scenario.Carried, 5, reserve: true);
            Qa.Check(taken == 5 && scenario.Pawn.carryTracker.CarriedThing?.stackCount == 5,
                $"Upstream pickup unexpectedly guarded {state}.");
        }
    }

    private static void RedirectClobbersBillTarget()
    {
        CarryScenario scenario = TestScenarios.Deposit(jobDef: JobDefOf.DoBill);
        IntVec3 ingredientCell = new(15, 0, 15);
        scenario.Job.SetTarget(TargetIndex.C, ingredientCell);
        object?[] args = TestScenarios.InvokeRedirect(scenario, CarryScenario.DestinationCell);
        Qa.Check(scenario.Job.targetC.Thing == scenario.Interface && ((LocalTargetInfo)args[1]!).Cell == scenario.Interface.Position,
            "Upstream redirect did not clobber DoBill targetC as expected.");
    }
}
