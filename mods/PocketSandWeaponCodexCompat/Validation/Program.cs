using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

internal static partial class Program
{
    private static Assembly pocket = null!, asel = null!, patch = null!;
    private static Type equip = null!, drop = null!, memoryType = null!;
    private static MethodInfo enumerate = null!, find = null!, order = null!, orderDrop = null!, preferred = null!;
    private static int red, green, ids;
    private static Job? ordered;
    private static JobCondition ended;
    private static bool placement, forbid;
    private static string? warning;

    internal static int RunChecks(string[] args)
    {
        pocket = Assembly.LoadFrom(args[3]);
        bool drift = args.Length == 8;
        asel = Assembly.LoadFrom(args[4]);
        patch = Assembly.LoadFrom(args[6]);
        Run(args[0], args[5], drift);
        Console.WriteLine($"PASS: RED {red}; GREEN {green}.");
        return 0;
    }

}

internal static class Bootstrap
{
    public static int Main(string[] args)
    {
        if (args.Length is < 7 or > 8) return 2;
        try
        {
            AssemblyLoadContext.Default.Resolving += (_, name) => new[] { args[0], args[1] }
                .Select(root => Path.Combine(root, name.Name + ".dll"))
                .Where(File.Exists).Select(Assembly.LoadFrom).FirstOrDefault();
            Assembly.LoadFrom(args[2]);
            return InvokeChecks(args);
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int InvokeChecks(string[] args) => Program.RunChecks(args);
}

internal static partial class Program
{

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string scratch, string reservationDll, bool drift)
    {
        var hooks = new Harmony("weaponcodex.offline.fixture");
        var install = patch.GetType("WhiteGiver.PocketSandWeaponCodexCompat.CodexCompat", true)!.GetMethod("Install")!;
        equip = pocket.GetType("PocketSand.JobDriver_Equip", true)!;
        drop = pocket.GetType("PocketSand.JobDriver_DropEquipment", true)!;
        var extensions = pocket.GetType("PocketSand.PawnExtensions", true)!;
        enumerate = extensions.GetMethod("EnumerateWeapons")!;
        find = extensions.GetMethod("TryFindInInventory")!;
        order = extensions.GetMethod("EquipFromInventory")!;
        orderDrop = extensions.GetMethod("DropFromInventory")!;
        if (drift)
        {
            Hook(hooks, AccessTools.Method(typeof(Log), nameof(Log.Warning), [typeof(string)]), nameof(Warning));
            Check(!(bool)install.Invoke(null, null)! && warning?.Contains("ASEL.CompWeaponCodexStorage.weapons", StringComparison.Ordinal) == true
                && Harmony.GetPatchInfo(enumerate) == null, "missing upstream contract logs a diagnostic and leaves no integration patches");
            return;
        }

        Hook(hooks, AccessTools.PropertyGetter(typeof(Prefs), nameof(Prefs.DevMode)), nameof(False));
        Hook(hooks, AccessTools.PropertyGetter(typeof(Prefs), nameof(Prefs.LogVerbose)), nameof(False));
        Hook(hooks, AccessTools.Method(typeof(Pawn_JobTracker), "TryTakeOrderedJob", [typeof(Job), typeof(JobTag?), typeof(bool)]), nameof(CaptureOrder));
        Hook(hooks, AccessTools.Method(typeof(JobDriver), nameof(JobDriver.EndJobWith)), nameof(CaptureEnd));
        Hook(hooks, AccessTools.Method(typeof(DesignationManager), nameof(DesignationManager.RemoveAllDesignationsOn)), nameof(Skip));
        // Exercise the mod's real transactional callback, replacing only the
        // map-placement and renderer boundary, including an explicit failure.
        Hook(hooks, AccessTools.Method(typeof(GenPlace), nameof(GenPlace.TryPlaceThing), [typeof(Thing), typeof(IntVec3), typeof(Map),
            typeof(ThingPlaceMode), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>), typeof(Predicate<IntVec3>), typeof(Rot4?), typeof(int)]), nameof(Place));
        Hook(hooks, AccessTools.Method(typeof(ForbidUtility), nameof(ForbidUtility.SetForbidden), [typeof(Thing), typeof(bool), typeof(bool)]), nameof(Forbid));
        var psEquip = new JobDef { defName = "PS_Equip", driverClass = equip };
        var psDrop = new JobDef { defName = "PS_Drop", driverClass = drop };
        DefDatabase<JobDef>.Add(psEquip);
        DefDatabase<JobDef>.Add(psDrop);
        JobDefOf.Hunt = new JobDef { defName = "FixtureHunt" };

        var baseline = new Fixture();
        var lamp = baseline.Storage(2);
        var a = Weapon("A"); lamp.Weapons.Add(a);
        Check(!Enumerate(baseline).Contains(a), "enumeration cannot see a stored weapon", true);
        Check(Find(baseline, a.def) == null, "lookup cannot find a stored weapon", true);
        ordered = null; order.Invoke(null, [baseline.Pawn, a]);
        Check(ordered == null, "equip order rejects a stored weapon", true);
        RunAction(baseline, psDrop, a);
        Check(lamp.Weapons.Contains(a) && !a.Spawned, "drop Toil cannot drop a stored weapon", true);

        Check((bool)install.Invoke(null, null)! && (bool)install.Invoke(null, null)!, "real Harmony integration installs idempotently");
        var reservation = Assembly.LoadFrom(reservationDll).GetType("WhiteGiver.PocketSandEquipReservationFix.EquipReservationFix", true)!;
        reservation.GetMethod("Apply")!.Invoke(null, null);
        memoryType = patch.GetType("WhiteGiver.PocketSandWeaponCodexCompat.ReturnMemory", true)!;
        preferred = memoryType.GetMethod("Preferred", AccessTools.all)!;

        var f = new Fixture();
        var c2 = f.Storage(2); var c3 = f.Storage(3);
        var held = Weapon("Held", value: 1); f.Pawn.equipment.AddEquipment(held);
        var heldRich = Weapon("unused", held.def, 100); c3.Weapons.Add(heldRich);
        var low = Weapon("Repeat", value: 5); f.Pawn.inventory.innerContainer.TryAdd(low);
        var rich = Weapon("unused", low.def, 35); c2.Weapons.Add(rich);
        var sacred = Weapon("Sacred"); c3.Weapons.Add(sacred);
        var coded = Weapon("Other", coded: baseline.Pawn); c3.Weapons.Add(coded);
        var listed = Enumerate(f);
        Check(listed.First() == held && listed.Contains(sacred) && !listed.Contains(coded)
            && Array.IndexOf(listed, rich) < Array.IndexOf(listed, low) && Find(f, low.def) == rich && Find(f, coded.def) == null,
            "2-slot and 3-slot storage, primary priority, value sorting and biocoding");

        foreach (var mode in new[] { "empty", "swap", "return", "full", "unarmed", "unarmed-full", "dogma", "removed", "ground", "moved", "removed-before", "stale-primary", "rollback" })
        {
            f = new Fixture(); c2 = f.Storage(2); a = Weapon("A"); var c = Weapon("C"); var b = Weapon("NewB"); var d = Weapon("D");
            c2.Weapons.AddRange([a,c]);
            var h = Weapon("H", dogma: mode is "dogma" or "rollback");
            if (mode is "swap" or "dogma" or "moved" or "removed-before" or "stale-primary" or "rollback") f.Pawn.equipment.AddEquipment(h);
            ordered = null; order.Invoke(null, [f.Pawn, a]);
            if (ordered?.targetA.Thing != a || ordered.def != psEquip) throw new Exception("Original PS_Equip order was not issued.");
            var job = ordered;
            if (mode == "moved") c2.Weapons.Remove(a);
            if (mode == "removed-before") RemoveStorage(f, c2);
            if (mode == "stale-primary") { f.Pawn.equipment.Remove(h); f.Pawn.equipment.AddEquipment(d); }
            if (mode == "rollback") Set(f.Pawn.inventory.innerContainer, "maxStacks", 0);
            RunAction(f, job);
            if (mode is "moved" or "removed-before" or "stale-primary" or "rollback")
            {
                Check(ended == JobCondition.Incompletable && f.Pawn.equipment.Primary == (mode == "stale-primary" ? d : h)
                    && (mode == "moved" ? !c2.Weapons.Contains(a) : c2.Weapons.SequenceEqual(new[] { a, c })), $"{mode} aborts without changing ownership");
                continue;
            }
            if (mode == "empty") Check(f.Pawn.equipment.Primary == a && c2.Weapons.SequenceEqual(new[] { c }) && Origin(f,a) == c2.Apparel, "empty-hand extraction remembers A2 origin");
            if (mode == "swap") Check(f.Pawn.equipment.Primary == a && c2.Weapons.SequenceEqual(new[] { c,h }) && !f.Pawn.inventory.innerContainer.Contains(h), "full lamp performs an atomic swap");
            if (mode == "dogma") Check(f.Pawn.equipment.Primary == a && c2.Weapons.SequenceEqual(new[] { c }) && f.Pawn.inventory.innerContainer.Contains(h), "Dogma stays out of the lamp");
            if (mode is "empty" or "swap" or "dogma") continue;

            if (mode is "full" or "unarmed-full") c2.Weapons.Add(b);
            if (mode == "removed") { RemoveStorage(f, c2); f.Storage(3); }
            bool unarmed = mode is "unarmed" or "unarmed-full";
            if (mode == "ground") { f.Spawn(f.Pawn); f.Spawn(d); }
            else if (!unarmed) f.Pawn.inventory.innerContainer.TryAdd(d);
            RunAction(f, psEquip, unarmed ? null : d, floor: mode == "ground");
            bool returned = mode is "return" or "unarmed" or "ground";
            Check(f.Pawn.equipment.Primary == (unarmed ? null : d) && Origin(f,a) == null
                && (returned ? c2.Weapons.SequenceEqual(new[] { c,a }) : !c2.Weapons.Contains(a) && f.Pawn.inventory.innerContainer.Contains(a))
                && (mode is not ("full" or "unarmed-full") || c2.Weapons.SequenceEqual(new[] { c,b })), $"A2 {mode}: return only to the original available storage, otherwise inventory");
        }

        f = new Fixture(); c2 = f.Storage(2); a = Weapon("Throw"); c2.Weapons.Add(a); f.Spawn(f.Pawn);
        ordered = null; orderDrop.Invoke(null, [f.Pawn, a]);
        if (ordered?.targetA.Thing != a || ordered.def != psDrop) throw new Exception("Original PS_Drop order was not issued.");
        placement = false; RunAction(f, ordered);
        Check(ended == JobCondition.Incompletable && c2.Weapons.SequenceEqual(new[] { a }) && !a.Spawned, "failed map placement restores the exact original slot");
        placement = true; forbid = true; RunAction(f, psDrop, a);
        Check(c2.Weapons.Count == 0 && a.Spawned && !forbid, "right-click drops the weapon near the pawn, not forbidden");

        f = new Fixture(); c2 = f.Storage(2); a = Weapon("Storage"); c2.Weapons.Add(a);
        f.Spawn(f.Pawn); var ground = Weapon("Ground"); f.Spawn(ground);
        var floorJob = NewJob(psEquip, ground, null);
        Check(floorJob.TryMakePreToilReservations(f.Pawn,false) && f.Map.reservationManager.ReservedBy(ground,f.Pawn,floorJob), "existing sidecar reserves the ground weapon");
        var storageJob = NewJob(psEquip, a, null);
        Check(storageJob.TryMakePreToilReservations(f.Pawn,false) && !f.Map.reservationManager.IsReserved(a), "codex target remains unreserved");
        var stand = new Building_OutfitStand { def = new ThingDef { defName = "FixtureStand", category = ThingCategory.Building } };
        f.Spawn(stand);
        var rack = new ThingOwner<Thing>(stand); var rackWeapon = Weapon("Rack");
        rack.InnerListForReading.Add(rackWeapon); rackWeapon.holdingOwner = rack;
        var rackJob = NewJob(psEquip, rackWeapon, null);
        Check(rackJob.TryMakePreToilReservations(f.Pawn, false) && f.Map.reservationManager.ReservedBy(stand, f.Pawn, rackJob), "existing sidecar still reserves the outfit stand");

        f = new Fixture(); c2 = f.Storage(2); a = Weapon("Skill"); c2.Weapons.Add(a);
        MenuCases.Run(asel, f.Memory, f.Pawn, c2.Comp, a, (ok, label) => Check(ok, label));

        // Non-humanlike pawns (e.g. FFF/DMS WeaponUsableMech) also execute PocketSand.JobDriver_Equip
        // and PocketSand.JobDriver_DropEquipment via vanilla JobDefOf.Equip / JobDefOf.DropEquipment;
        // CodexCompat must fall through to Pocket Sand's original action instead of aborting.
        var mech = new Fixture(Intelligence.ToolUser);
        mech.Spawn(mech.Pawn);
        var mechGun = Weapon("GAU8");
        mech.Spawn(mechGun);
        RunAction(mech, psEquip, mechGun, floor: true);
        Check(ended == JobCondition.Ongoing && mech.Pawn.equipment.Primary == mechGun && !mechGun.Spawned,
            "non-humanlike mech ground equip falls through to Pocket Sand instead of aborting");
        placement = true; forbid = false;
        RunAction(mech, psDrop, mechGun);
        Check(ended == JobCondition.Ongoing && mech.Pawn.equipment.Primary == null && mechGun.Spawned,
            "non-humanlike mech drop equipment falls through to Pocket Sand instead of aborting");

        var game = f.Game;
        PersistenceCases.Run(scratch, game, memoryType, () =>
        {
            var fixture = new Fixture(); var source = fixture.Storage(2); var weapon = Weapon("SavedWeapon");
            fixture.Pawn.equipment.AddEquipment(weapon);
            return (fixture.Pawn, weapon, source.Apparel);
        }, (ok, label) => Check(ok, label));
    }

    private static void Hook(Harmony harmony, MethodBase method, string prefix) => harmony.Patch(method, prefix: new HarmonyMethod(typeof(Program), prefix));
    private static bool False(ref bool __result) { __result = false; return false; }
    private static bool Skip() => false;
    private static bool Warning(string __0) { warning = __0; return false; }
    private static bool CaptureOrder(Job __0, ref bool __result) { ordered = __0; __result = true; return false; }
    private static bool CaptureEnd(JobCondition __0) { ended = __0; return false; }
    private static bool Place(Thing __0, IntVec3 __1, ThingPlaceMode __3, ref Thing? __4, ref bool __result)
    {
        if (__3 != ThingPlaceMode.Near) throw new Exception("Expected a near drop.");
        __result = placement; __4 = placement ? __0 : null;
        if (placement) { Set(__0, "positionInt", __1); Set(__0, "mapIndexOrState", (sbyte)0); }
        return false;
    }
    private static bool Forbid(bool __1) { forbid = __1; return false; }

    private static ThingWithComps[] Enumerate(Fixture f) => ((IEnumerable<ThingWithComps>)enumerate.Invoke(null,[f.Pawn,true])!).ToArray();
    private static ThingWithComps? Find(Fixture f, ThingDef def)
    {
        object?[] args = [f.Pawn,def,false,null];
        return (bool)find.Invoke(null,args)! ? (ThingWithComps?)args[3] : null;
    }
    private static object? Origin(Fixture f, ThingWithComps weapon) => preferred.Invoke(f.Memory, [f.Pawn, weapon]);
    private static void RemoveStorage(Fixture f, (Apparel Apparel, ThingComp Comp, List<Thing> Weapons) storage)
    {
        var worn = (ThingOwner<Apparel>)f.Pawn.apparel.GetDirectlyHeldThings();
        worn.InnerListForReading.Remove(storage.Apparel);
        storage.Apparel.holdingOwner = null;
    }
    private static Job NewJob(JobDef def, Thing? target, Thing? primary) => new(def, target, primary);
    private static void RunAction(Fixture f, JobDef job, Thing? target, bool floor = false) => RunAction(f, NewJob(job,target,f.Pawn.equipment.Primary),floor);
    private static void RunAction(Fixture f, Job job, bool floor = false)
    {
        var driver = (JobDriver)Activator.CreateInstance(job.def.driverClass)!;
        driver.pawn = f.Pawn; driver.job = job;
        if (floor) Set(driver,"fromFloor",true);
        if (driver.GetType() == drop) Set(driver, "isEquipment", f.Pawn.equipment.Primary == job.targetA.Thing);
        ended = JobCondition.Ongoing;
        var toils = (IEnumerable<Toil>)AccessTools.Method(driver.GetType(),"MakeNewToils").Invoke(driver,null)!;
        toils.Last().initAction();
    }

    private static FixtureWeapon Weapon(string name, ThingDef? same = null, float value = 10, bool dogma = false, Pawn? coded = null)
    {
        var thing = new FixtureWeapon(value) { def = same ?? new ThingDef { defName = name, label = name, category = ThingCategory.Item,
            stackLimit = 1, equipmentType = EquipmentType.Primary, tools = [new Tool()], weaponTags = dogma ? ["Dogma"] : [] },
            stackCount = 1, thingIDNumber = ++ids };
        var eq = new CompEquippable { parent = thing };
        Set(eq.verbTracker, "verbs", new List<Verb>());
        List<ThingComp> comps = [eq];
        if (coded != null)
        {
            var bio = new CompBiocodable { parent = thing };
            Set(bio,"biocoded",true); Set(bio,"codedPawn",coded); comps.Add(bio);
        }
        Set(thing,"comps",comps);
        return thing;
    }

    private sealed class FixtureWeapon(float value) : ThingWithComps
    {
        public override float MarketValue => value;
        // Map registration and its renderer notifications are outside this driver harness.
        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish) => Set(this, "mapIndexOrState", (sbyte)-1);
    }

    private sealed class Fixture
    {
        public Game Game { get; } = Bare<Game>();
        public Map Map { get; } = Bare<Map>();
        public Pawn Pawn { get; }
        public GameComponent Memory { get; } = null!;
        public Fixture(Intelligence intelligence = Intelligence.Humanlike)
        {
            Current.Game = Game;
            Set(Game,"maps",new List<Map>());
            Set(Game,"tickManager",new TickManager());
            Set(Game,"uniqueIDsManager",new UniqueIDsManager());
            if (memoryType != null) Memory = (GameComponent)Activator.CreateInstance(memoryType, Game)!;
            Set(Game,"components",Memory == null ? new List<GameComponent>() : new List<GameComponent> { Memory });
            Map.events = new MapEvents(Map);
            Map.physicalInteractionReservationManager = new PhysicalInteractionReservationManager();
            Map.reservationManager = new ReservationManager(Map);
            Map.pawnDestinationReservationManager = new PawnDestinationReservationManager();
            Map.enrouteManager = new EnrouteManager(Map);
            Map.attackTargetReservationManager = new AttackTargetReservationManager(Map);
            Pawn = new Pawn { def = new ThingDef { defName = intelligence == Intelligence.Humanlike ? "FixturePawn" : "FixtureMech",
                category = ThingCategory.Pawn, race = new RaceProperties { intelligence = intelligence } }, thingIDNumber = ++ids };
            Pawn.health = Bare<Pawn_HealthTracker>();
            var healthState = AccessTools.Field(typeof(Pawn_HealthTracker),"healthState");
            healthState.SetValue(Pawn.health,Enum.Parse(healthState.FieldType,"Mobile"));
            Pawn.equipment = new Pawn_EquipmentTracker(Pawn);
            Pawn.apparel = new Pawn_ApparelTracker(Pawn);
            Pawn.inventory = new Pawn_InventoryTracker(Pawn);
            Pawn.jobs = new Pawn_JobTracker(Pawn);
            Pawn.stances = new Pawn_StanceTracker(Pawn);
            Pawn.mindState = Bare<Pawn_MindState>();
        }

        internal void Spawn(Thing item)
        {
            var maps = (List<Map>)AccessTools.Field(typeof(Game),"maps").GetValue(Game)!;
            if (maps.Count == 0)
            {
                maps.Add(Map);
                Map.info = new MapInfo { Size = new IntVec3(20,1,20) };
                Map.designationManager = Bare<DesignationManager>();
            }
            Set(item,"positionInt",new IntVec3(3,0,3));
            Set(item,"mapIndexOrState",(sbyte)0);
        }

        internal (Apparel Apparel, ThingComp Comp, List<Thing> Weapons) Storage(int capacity)
        {
            var props = (CompProperties)Activator.CreateInstance(asel.GetType("ASEL.CompProperties_WeaponCodexStorage",true)!)!;
            Set(props,"storage",capacity);
            var apparel = new Apparel { def = new ThingDef { defName = capacity == 2 ? "MonolynWhiteLantern" : "MonolynWeaponCodex",
                category = ThingCategory.Item, apparel = new ApparelProperties(), comps = [props] }, stackCount = 1, thingIDNumber = ++ids };
            apparel.InitializeComps();
            var comp = apparel.AllComps.Single();
            var worn = (ThingOwner<Apparel>)Pawn.apparel.GetDirectlyHeldThings();
            worn.InnerListForReading.Add(apparel);
            apparel.holdingOwner = worn;
            return (apparel, comp, (List<Thing>)AccessTools.Field(comp.GetType(),"weapons").GetValue(comp)!);
        }
    }

    private static T Bare<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    private static void Set(object owner, string name, object value) => (AccessTools.Field(owner.GetType(),name)
        ?? throw new MissingFieldException(owner.GetType().Name,name)).SetValue(owner,value);
    private static void Check(bool ok, string label, bool isRed = false)
    {
        string phase = isRed ? "RED" : "GREEN";
        if (!ok) throw new InvalidOperationException($"{phase} FAIL: {label}");
        if (isRed) red++; else green++;
        Console.WriteLine($"{phase} PASS: {label}");
    }
}
