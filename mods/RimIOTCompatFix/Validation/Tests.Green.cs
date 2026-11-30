using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WhiteGiver.RimIOTCompatFix;

internal static partial class GreenTests
{
    private static void RunGreenBehavior()
    {
        RegistrationIsExact();
        VanillaSearchFindsFullSlotPartialStacks();
        ValidDepositUsesVanilla();
        PartialDepositPreservesVanillaFallback();
        InvalidDepositsNeverDropAtFeet();
        NonDepositDropsPassThrough();
        PickUpAndHaulUnloadDepositsWithoutInventoryDrain();
        GuardedPickupsUseVanillaSafely();
        RedirectAllowlistIsEnforced();
        RunStorageGreen();
        Console.WriteLine("GREEN: vanilla search/drop/pickup semantics restored; guarded remote transfers, PUAH, redirect allowlist and storage sync passed.");
    }

    private static void RegistrationIsExact()
    {
        MethodBase[] own = Harmony.GetAllPatchedMethods().Where(method =>
            Harmony.GetPatchInfo(method)?.Owners.Contains(RimIOTCompatFix.HarmonyId) == true).ToArray();
        Qa.Check(own.Length == 11, $"Expected 11 sidecar target methods, found {own.Length}.");
        var api = new RimIOTReflection(Qa.ManagerType);
        bool upstreamGone = api.UpstreamPatches.All(spec =>
        {
            Patches? info = Harmony.GetPatchInfo(spec.Original);
            IEnumerable<HarmonyLib.Patch> patches = spec.Kind == UpstreamPatchKind.Prefix
                ? info?.Prefixes ?? Enumerable.Empty<HarmonyLib.Patch>()
                : info?.Postfixes ?? Enumerable.Empty<HarmonyLib.Patch>();
            return patches.All(patch => patch.PatchMethod != spec.PatchMethod);
        });
        Qa.Check(upstreamGone, "At least one exact RimIOT patch survived GREEN installation.");
        Qa.Check(Harmony.GetPatchInfo(AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.TryFindBestBetterStoreCellFor)))!
                .Postfixes.Any(patch => patch.owner == "validation.rimiot.engine"),
            "Exact-unpatch removed a neutral third-party ASF-style storage postfix.");
        Qa.Check(RimIOTCompatFix.Apply(RimIOTSentinel.BaselineCoreSha256) && own.Length == 11,
            "Idempotent re-apply changed registration.");
    }

    private static void VanillaSearchFindsFullSlotPartialStacks()
    {
        CarryScenario scenario = TestScenarios.Deposit(existing: 70);
        Qa.SteelDef.stackLimit = 750; // OgreStack-like large limit; the shelf still has one full item slot.
        Thing probe = Qa.NewUnspawnedItem(1);
        bool cell = StoreUtility.TryFindBestBetterStoreCellFor(probe, scenario.Pawn, Qa.Map, StoragePriority.Unstored,
            Qa.PlayerFaction, out IntVec3 foundCell, needAccurateResult: false);
        Qa.Check(cell && foundCell == CarryScenario.DestinationCell,
            "Vanilla cell search did not find the full-slot 70/750 shelf.");
        bool storage = StoreUtility.TryFindBestBetterStorageFor(probe, scenario.Pawn, Qa.Map, StoragePriority.Unstored,
            Qa.PlayerFaction, out foundCell, out IHaulDestination? destination, needAccurateResult: false);
        Qa.Check(storage && foundCell == CarryScenario.DestinationCell && ReferenceEquals(destination, scenario.Shelf),
            "Vanilla storage search did not return the full-slot 70/750 shelf.");
    }

    private static void ValidDepositUsesVanilla()
    {
        CarryScenario scenario = TestScenarios.Deposit();
        int placed = 0;
        Thing? callbackThing = null;
        bool result = scenario.Pawn.carryTracker.TryDropCarriedThing(CarryScenario.DestinationCell, ThingPlaceMode.Direct,
            out Thing? resulting, (thing, added) => { callbackThing = thing; placed += added; });
        Qa.Check(result && resulting != null && Qa.ItemsAt(CarryScenario.DestinationCell) == 100,
            "Valid guarded deposit did not place all 100 items at targetB.Cell.");
        Qa.Check(placed == 100 && callbackThing == resulting && scenario.Pawn.carryTracker.CarriedThing == null,
            "Valid guarded deposit did not preserve placedAction/carried ownership.");
        Qa.Check(!scenario.Job.targetC.IsValid && Qa.ItemsAt(CarryScenario.PawnCell) == 0,
            "Valid guarded deposit retained targetC or dropped items at the pawn's feet.");
    }

    private static void PartialDepositPreservesVanillaFallback()
    {
        CarryScenario scenario = TestScenarios.Deposit(existing: 70);
        int placed = 0;
        bool result = scenario.Pawn.carryTracker.TryDropCarriedThing(CarryScenario.DestinationCell, ThingPlaceMode.Direct,
            out _, (_, added) => placed += added);
        Qa.Check(!result && Qa.ItemsAt(CarryScenario.DestinationCell) == 100,
            "Partial deposit did not merge exactly 30 into the 70/100 target stack.");
        Qa.Check(placed == 30 && scenario.Pawn.carryTracker.CarriedThing == scenario.Carried &&
                 scenario.Carried.stackCount == 70 && scenario.Pawn.carryTracker.innerContainer.Contains(scenario.Carried),
            "Partial deposit did not preserve placedAction(30) and the remaining 70 in innerContainer.");
        Qa.Check(!scenario.Job.targetC.IsValid && Qa.ItemsAt(CarryScenario.PawnCell) == 0,
            "Partial deposit dumped its remainder at the pawn's feet or retained targetC.");
    }

    private static void InvalidDepositsNeverDropAtFeet()
    {
        (string Name, Action<CarryScenario> Arrange)[] cases =
        {
            ("unpowered", _ => Qa.PowerOn = false),
            ("non-adjacent", scenario => Qa.SetPosition(scenario.Pawn, new IntVec3(6, 0, 6))),
            ("haul destination disabled", _ => Qa.HaulDestinationEnabled = false),
            ("invalid storage", _ => Qa.NewItem(CarryScenario.DestinationCell, 1, Qa.OtherDef)),
            ("static fire", _ => Qa.NewFire(CarryScenario.DestinationCell)),
            ("forbidden", _ => Qa.CellForbidden = true),
        };
        foreach ((string name, Action<CarryScenario> arrange) in cases)
        {
            CarryScenario scenario = TestScenarios.Deposit();
            arrange(scenario);
            int placed = 0;
            bool result = scenario.Pawn.carryTracker.TryDropCarriedThing(CarryScenario.DestinationCell, ThingPlaceMode.Direct,
                out Thing? resulting, (_, added) => placed += added);
            Qa.Check(!result && resulting == null && placed == 0, $"Invalid deposit ({name}) was not rejected cleanly.");
            Qa.Check(scenario.Pawn.carryTracker.CarriedThing == scenario.Carried && scenario.Carried.stackCount == 100 &&
                     Qa.ItemsAt(CarryScenario.PawnCell) == 0 && !scenario.Job.targetC.IsValid,
                $"Invalid deposit ({name}) lost its carried stack, dropped at feet, or retained targetC.");
        }
    }

    private static void NonDepositDropsPassThrough()
    {
        CarryScenario near = TestScenarios.Deposit();
        bool nearResult = near.Pawn.carryTracker.TryDropCarriedThing(CarryScenario.PawnCell, ThingPlaceMode.Near, out _);
        Qa.Check(nearResult && near.Job.targetC.Thing == near.Interface && Qa.ItemsAt(CarryScenario.PawnCell) == 100,
            "ThingPlaceMode.Near was intercepted instead of passing to vanilla.");

        CarryScenario otherCell = TestScenarios.Deposit();
        bool otherResult = otherCell.Pawn.carryTracker.TryDropCarriedThing(CarryScenario.SecondCell, ThingPlaceMode.Direct, out _);
        Qa.Check(otherResult && otherCell.Job.targetC.Thing == otherCell.Interface && Qa.ItemsAt(CarryScenario.SecondCell) == 100,
            "A dropLoc != targetB.Cell was intercepted.");

        CarryScenario bill = TestScenarios.Deposit(jobDef: JobDefOf.DoBill);
        int billPlaced = 0;
        bool billResult = bill.Pawn.carryTracker.TryDropCarriedThing(CarryScenario.DestinationCell, ThingPlaceMode.Direct,
            out _, (_, added) => billPlaced += added);
        Qa.Check(billResult && billPlaced == 100 && bill.Job.targetC.Thing == bill.Interface,
            "DoBill deposit was intercepted or lost its callback/targetC.");

        CarryScenario nonStorage = TestScenarios.Deposit(haulMode: HaulMode.ToCellNonStorage);
        bool nonStorageResult = nonStorage.Pawn.carryTracker.TryDropCarriedThing(CarryScenario.DestinationCell, ThingPlaceMode.Direct, out _);
        Qa.Check(nonStorageResult && nonStorage.Job.targetC.Thing == nonStorage.Interface && Qa.ItemsAt(CarryScenario.DestinationCell) == 100,
            "ToCellNonStorage was intercepted.");
    }

    private static void PickUpAndHaulUnloadDepositsWithoutInventoryDrain()
    {
        JobDef unload = new() { defName = "UnloadYourHauledInventory", driverClass = typeof(JobDriver_HaulToCell) };
        CarryScenario scenario = TestScenarios.Deposit(jobDef: unload, haulMode: HaulMode.Undefined);
        Thing inventory = Qa.NewUnspawnedItem(7, Qa.OtherDef);
        var hauledInventory = new HashSet<Thing> { inventory };
        scenario.Pawn.inventory.innerContainer.TryAdd(inventory, canMergeWithExistingStacks: false);
        bool result = scenario.Pawn.carryTracker.TryDropCarriedThing(CarryScenario.DestinationCell, ThingPlaceMode.Direct, out _);
        Qa.Check(result && Qa.ItemsAt(CarryScenario.DestinationCell) == 100 && !scenario.Job.targetC.IsValid,
            "PUAH Undefined-mode unload was not accepted as a guarded deposit.");
        Qa.Check(scenario.Pawn.inventory.innerContainer.Contains(inventory) && inventory.stackCount == 7 &&
                 hauledInventory.Count == 1 && hauledInventory.Contains(inventory),
            "Guarded PUAH unload drained or mutated PUAH inventory/hashset state.");
    }

    private static void GuardedPickupsUseVanillaSafely()
    {
        CarryScenario normal = TestScenarios.Pickup();
        Thing source = normal.Carried;
        int result = normal.Pawn.carryTracker.TryStartCarry(source, 5, reserve: true);
        Qa.Check(result == 5 && normal.Pawn.carryTracker.CarriedThing?.stackCount == 5 && source.stackCount == 5 &&
                 source.Spawned && !normal.Job.targetC.IsValid,
            "Normal remote pickup did not use vanilla split/carry semantics or clear targetC.");
        Qa.Check(Qa.Map.reservationManager.IsReservedByAnyoneOf(normal.Pawn.carryTracker.CarriedThing, Qa.PlayerFaction),
            "Normal remote pickup did not honor reserve=true.");

        CarryScenario incompatible = TestScenarios.Pickup();
        Thing other = Qa.NewUnspawnedItem(1, Qa.OtherDef);
        Qa.GiveCarried(incompatible.Pawn, other);
        Thing incompatibleSource = incompatible.Carried;
        int rejected = incompatible.Pawn.carryTracker.TryStartCarry(incompatibleSource, 5, reserve: true);
        Qa.Check(rejected == 0 && incompatibleSource.stackCount == 10 && incompatibleSource.Spawned &&
                 incompatible.Pawn.carryTracker.CarriedThing == other && Qa.ItemsAt(CarryScenario.PawnCell) == 0,
            "Incompatible pickup split/dropped the source instead of rejecting before vanilla.");

        foreach (PawnHealthState state in new[] { PawnHealthState.Dead, PawnHealthState.Down })
        {
            CarryScenario scenario = TestScenarios.Pickup();
            Qa.SetHealth(scenario.Pawn, state);
            int taken = scenario.Pawn.carryTracker.TryStartCarry(scenario.Carried, 5, reserve: true);
            Qa.Check(taken == 0 && scenario.Carried.stackCount == 10 && scenario.Pawn.carryTracker.CarriedThing == null &&
                     Qa.ItemsAt(CarryScenario.PawnCell) == 0, $"{state} pickup bypassed vanilla's zero-carry guard.");
        }

        CarryScenario generic = TestScenarios.Pickup();
        generic.Pawn.jobs.curJob = new Job { def = JobDefOf.DoBill };
        int genericTaken = generic.Pawn.carryTracker.TryStartCarry(generic.Carried, 4, reserve: false);
        Qa.Check(genericTaken == 4 && generic.Pawn.carryTracker.CarriedThing?.stackCount == 4 && generic.Carried.stackCount == 6,
            "Generic non-HaulToCell network pickup did not pass through vanilla safely.");
    }

    private static void RedirectAllowlistIsEnforced()
    {
        CarryScenario bill = TestScenarios.Deposit(jobDef: JobDefOf.DoBill);
        IntVec3 ingredient = new(15, 0, 15);
        bill.Job.SetTarget(TargetIndex.C, ingredient);
        object?[] billArgs = TestScenarios.InvokeRedirect(bill, CarryScenario.DestinationCell);
        Qa.Check(bill.Job.targetC.Cell == ingredient && ((LocalTargetInfo)billArgs[1]!).Cell == CarryScenario.DestinationCell,
            "DoBill targetC/dest was redirected by GREEN.");

        CarryScenario nonStorage = TestScenarios.Deposit(haulMode: HaulMode.ToCellNonStorage);
        nonStorage.Job.SetTarget(TargetIndex.C, LocalTargetInfo.Invalid);
        object?[] nonStorageArgs = TestScenarios.InvokeRedirect(nonStorage, CarryScenario.DestinationCell);
        Qa.Check(!nonStorage.Job.targetC.IsValid && ((LocalTargetInfo)nonStorageArgs[1]!).Cell == CarryScenario.DestinationCell,
            "ToCellNonStorage was redirected by GREEN.");

        CarryScenario storage = TestScenarios.Deposit();
        storage.Job.SetTarget(TargetIndex.C, LocalTargetInfo.Invalid);
        object?[] storageArgs = TestScenarios.InvokeRedirect(storage, CarryScenario.DestinationCell);
        Qa.Check(storage.Job.targetC.Thing == storage.Interface && ((LocalTargetInfo)storageArgs[1]!).Cell == storage.Interface.Position,
            "HaulToCell + ToCellStorage was not redirected by GREEN.");

        JobDef unload = new() { defName = "UnloadYourHauledInventory", driverClass = typeof(JobDriver_HaulToCell) };
        CarryScenario puah = TestScenarios.Deposit(jobDef: unload, haulMode: HaulMode.Undefined);
        puah.Job.SetTarget(TargetIndex.C, LocalTargetInfo.Invalid);
        object?[] puahArgs = TestScenarios.InvokeRedirect(puah, CarryScenario.DestinationCell);
        Qa.Check(puah.Job.targetC.Thing == puah.Interface && ((LocalTargetInfo)puahArgs[1]!).Cell == puah.Interface.Position,
            "PUAH UnloadYourHauledInventory was not redirected by GREEN.");
    }
}
