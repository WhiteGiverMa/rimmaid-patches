using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using Verse.Sound;
using WhiteGiver.RimIOTCompatFix;

internal sealed class QaStorage : Building_Storage;

internal static class Qa
{
    internal const int MapSize = 24;
    internal static readonly List<string> Logs = new();
    internal static int Assertions;
    internal static bool PowerOn = true;
    internal static bool HaulDestinationEnabled = true;
    internal static bool CellForbidden = false;
    internal static bool ManipulationCapable = true;
    internal static int BestStorageProbeCalls;
    internal static int SettingsChangedCalls = 0;

    internal static Assembly RimAssembly = null!;
    internal static Type ManagerType = null!;
    internal static Type NetworkType = null!;
    internal static Type InterfaceType = null!;
    internal static Map Map = null!;
    internal static Faction PlayerFaction = null!;
    internal static ThingDef SteelDef = null!;
    internal static ThingDef OtherDef = null!;
    internal static ThingDef HumanDef = null!;
    internal static ThingDef ShelfDef = null!;
    internal static ThingDef InterfaceDef = null!;
    internal static object Manager = null!;

    private static readonly Selector QaSelector = new();
    private static Harmony engine = null!;
    private static StorageSettings? everStorable;
    private static int nextId = 100;

    internal static void Check(bool condition, string message)
    {
        Assertions++;
        if (!condition) throw new InvalidOperationException($"Assertion {Assertions} failed: {message}\nLogs:\n{string.Join("\n", Logs)}");
    }

    internal static void ResetScenario()
    {
        PowerOn = true;
        HaulDestinationEnabled = true;
        CellForbidden = false;
        ManipulationCapable = true;
        BestStorageProbeCalls = 0;
        SettingsChangedCalls = 0;
        SteelDef.stackLimit = 100;
        OtherDef.stackLimit = 1;
        MakeWorldAndMap();
        Manager = Activator.CreateInstance(ManagerType, Map)!;
        Map.components.Add((MapComponent)Manager);
    }

    internal static void LoadAndSetup(string bound)
    {
        RimAssembly = Assembly.LoadFrom(Path.Combine(bound, "RimIOT.dll"));
        ManagerType = RimAssembly.GetType("RimIOT.MapComponent_NetworkManager", true)!;
        NetworkType = RimAssembly.GetType("RimIOT.StorageNetwork", true)!;
        InterfaceType = RimAssembly.GetType("RimIOT.Building_Interface", true)!;
        InstallEngineStubs();
        MakeWorldAndMap();
        MakeDefs();
        Manager = Activator.CreateInstance(ManagerType, Map)!;
        Map.components.Add((MapComponent)Manager);
        RuntimeHelpers.RunClassConstructor(RimAssembly.GetType("RimIOT.HarmonyPatches", true)!.TypeHandle);
        new RimIOTReflection(ManagerType).ValidateUpstreamPatchesInstalled();
    }

    private static void InstallEngineStubs()
    {
        engine = new Harmony("validation.rimiot.engine");
        Patch(typeof(Log), nameof(Log.Message), new[] { typeof(string) }, nameof(CaptureMessage));
        Patch(typeof(Log), nameof(Log.Warning), new[] { typeof(string) }, nameof(CaptureWarning));
        Patch(typeof(Log), nameof(Log.Error), new[] { typeof(string) }, nameof(CaptureError));
        Patch(typeof(DefOfHelper), nameof(DefOfHelper.EnsureInitializedInCtor), new[] { typeof(Type) }, nameof(Skip));
        Patch(typeof(ResourceCounter), nameof(ResourceCounter.UpdateResourceCounts), Type.EmptyTypes, nameof(Skip));
        Patch(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.MaxStackSpaceEver), new[] { typeof(ThingDef) }, nameof(MaxStack));
        Patch(typeof(PawnCapacitiesHandler), nameof(PawnCapacitiesHandler.CapableOf), new[] { typeof(PawnCapacityDef) }, nameof(Capable));
        Patch(typeof(Selector), nameof(Selector.IsSelected), new[] { typeof(object) }, nameof(NotSelected));
        Patch(typeof(Selector), nameof(Selector.Select), new[] { typeof(object), typeof(bool), typeof(bool) }, nameof(Skip));
        Patch(typeof(Selector), nameof(Selector.Deselect), new[] { typeof(object) }, nameof(Skip));
        Patch(typeof(Selector), nameof(Selector.ClearSelection), Type.EmptyTypes, nameof(Skip));
        Patch(typeof(Building_Storage), "get_HaulDestinationEnabled", Type.EmptyTypes, nameof(DestinationEnabled));
        Patch(typeof(CompPowerTrader), "get_PowerOn", Type.EmptyTypes, nameof(Powered));
        Patch(typeof(Thing), nameof(Thing.SpawnSetup), new[] { typeof(Map), typeof(bool) }, nameof(SpawnMinimal));
        Patch(typeof(Thing), nameof(Thing.DeSpawn), new[] { typeof(DestroyMode) }, nameof(DespawnMinimal));
        Patch(typeof(Thing), nameof(Thing.Destroy), new[] { typeof(DestroyMode) }, nameof(DestroyMinimal));
        Patch(typeof(Thing), "DirtyMapMesh", new[] { typeof(Map) }, nameof(Skip));
        Patch(typeof(LessonAutoActivator), nameof(LessonAutoActivator.TeachOpportunity), new[] { typeof(ConceptDef), typeof(OpportunityType) }, nameof(Skip));
        Patch(typeof(AutoHomeAreaMaker), nameof(AutoHomeAreaMaker.Notify_ZoneCellAdded), new[] { typeof(IntVec3), typeof(Zone) }, nameof(Skip));
        Patch(typeof(BillUtility), nameof(BillUtility.Notify_ISlotGroupRemoved), new[] { typeof(ISlotGroup) }, nameof(Skip));

        Hook(AccessTools.PropertyGetter(typeof(Find), nameof(Find.Selector)), nameof(GetSelector));
        Hook(AccessTools.PropertyGetter(typeof(GenTypes), "AllActiveAssemblies"), nameof(GetActiveAssemblies));
        Hook(AccessTools.Method(typeof(StorageSettings), nameof(StorageSettings.EverStorableFixedSettings), Type.EmptyTypes), nameof(GetEverStorable));
        Hook(AccessTools.PropertyGetter(typeof(Selector), nameof(Selector.SelectedZone)), nameof(GetNoZone));
        Hook(AccessTools.Method(typeof(Reachability), nameof(Reachability.CanReach),
            new[] { typeof(IntVec3), typeof(LocalTargetInfo), typeof(PathEndMode), typeof(TraverseParms) }), nameof(Reachable));
        Hook(AccessTools.Method(typeof(ForbidUtility), nameof(ForbidUtility.IsForbidden),
            new[] { typeof(IntVec3), typeof(Pawn) }), nameof(ForbiddenCell));
        Hook(AccessTools.Method(typeof(FireUtility), nameof(FireUtility.ContainsStaticFire),
            new[] { typeof(IntVec3), typeof(Map) }), nameof(StaticFire));
        Hook(AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.IsInValidBestStorage),
            new[] { typeof(Thing) }), nameof(BestStorageProbe));
        engine.Patch(AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.TryFindBestBetterStoreCellFor)),
            postfix: new HarmonyMethod(typeof(Qa), nameof(ThirdPartyStoragePostfix)));
        Hook(AccessTools.Method(typeof(DesignationManager), nameof(DesignationManager.DesignationOn),
            new[] { typeof(Thing), typeof(DesignationDef) }), nameof(GetNoDesignation));
        Hook(AccessTools.Method(typeof(DesignationManager), nameof(DesignationManager.RemoveAllDesignationsOn),
            new[] { typeof(Thing), typeof(bool) }), nameof(Skip));
        Hook(AccessTools.Method(typeof(MapDrawer), "MapMeshDirty",
            new[] { typeof(IntVec3), typeof(ulong), typeof(bool), typeof(bool) }), nameof(Skip));
        Hook(AccessTools.Method(typeof(GenPlace), "TryFindPlaceSpotNear", new[]
        {
            typeof(IntVec3), typeof(Rot4), typeof(Map), typeof(Thing), typeof(bool),
            typeof(IntVec3).MakeByRefType(), typeof(Predicate<IntVec3>),
        }), nameof(NearSpot));

        Type? sound = AccessTools.TypeByName("Verse.Sound.SoundStarter") ?? AccessTools.TypeByName("Verse.SoundStarter");
        MethodInfo? play = sound == null ? null : AccessTools.Method(sound, "PlayOneShot", new[] { typeof(SoundDef), typeof(SoundInfo) });
        if (play != null) Hook(play, nameof(Skip));
        Type? steal = AccessTools.TypeByName("Verse.StealAIDebugDrawer") ?? AccessTools.TypeByName("RimWorld.StealAIDebugDrawer");
        MethodInfo? changed = steal == null ? null : AccessTools.Method(steal, "Notify_ThingChanged", new[] { typeof(Thing) });
        if (changed != null) Hook(changed, nameof(Skip));

        Hook(AccessTools.Method(ManagerType, "OnStorageSettingsChanged", new[] { typeof(ISlotGroupParent) }), nameof(SettingsChangedProbe));
        Type regionDistance = RimAssembly.GetType("RimIOT.RegionDistanceUtility", true)!;
        MethodInfo estimate = AccessTools.Method(regionDistance, "EstimateWalkDistanceSq",
            new[] { typeof(IntVec3), typeof(IntVec3), typeof(Map) })!;
        Hook(estimate, nameof(EstimateDistance));
    }

    private static void Patch(Type type, string name, Type[] parameters, string callback) =>
        Hook(AccessTools.Method(type, name, parameters), callback);

    private static void Hook(MethodBase? target, string callback)
    {
        if (target == null) throw new InvalidOperationException($"Missing QA hook target for {callback}.");
        engine.Patch(target, prefix: new HarmonyMethod(typeof(Qa), callback));
    }

    private static void MakeWorldAndMap()
    {
        Game game = (Game)RuntimeHelpers.GetUninitializedObject(typeof(Game));
        SetField(typeof(Game), "maps", game, new List<Map>());
        game.currentMapIndex = 0;
        game.tickManager = new TickManager();
        game.uniqueIDsManager = new UniqueIDsManager();
        game.components = new List<GameComponent>();
        Current.Game = game;
        Current.ProgramState = ProgramState.Playing;

        PlayerFaction = new Faction { def = new FactionDef { defName = "QaPlayer", isPlayer = true }, loadID = 1 };
        FactionManager factions = (FactionManager)RuntimeHelpers.GetUninitializedObject(typeof(FactionManager));
        SetField(typeof(FactionManager), "ofPlayer", factions, PlayerFaction);
        SetField(typeof(FactionManager), "allFactions", factions, new List<Faction> { PlayerFaction });
        World world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
        world.factionManager = factions;
        SetField(typeof(Game), "worldInt", game, world);

        Map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
        Map.uniqueID = 1;
        Map.info = new MapInfo { Size = new IntVec3(MapSize, 1, MapSize), isPocketMap = true };
        game.Maps.Add(Map);
        Map.cellIndices = new CellIndices(MapSize, MapSize);
        Map.events = new MapEvents(Map);
        Map.spawnedThings = new ThingOwner<Thing>(Map);
        Map.thingGrid = new ThingGrid(Map);
        Map.listerThings = new ListerThings(ListerThingsUse.Global);
        Map.edificeGrid = new EdificeGrid(Map);
        Map.mapPawns = new MapPawns(Map);
        Map.designationManager = (DesignationManager)RuntimeHelpers.GetUninitializedObject(typeof(DesignationManager));
        Map.lordManager = new LordManager(Map);
        Map.reservationManager = new ReservationManager(Map);
        Map.physicalInteractionReservationManager = new PhysicalInteractionReservationManager();
        Map.areaManager = new AreaManager(Map);
        Map.haulDestinationManager = new HaulDestinationManager(Map);
        Map.listerHaulables = new ListerHaulables(Map);
        Map.listerMergeables = new ListerMergeables(Map);
        Map.zoneManager = new ZoneManager(Map);
        Map.storageGroups = new StorageGroupManager(Map);
        Map.reachability = new Reachability(Map);
        Map.resourceCounter = (ResourceCounter)RuntimeHelpers.GetUninitializedObject(typeof(ResourceCounter));
        Map.mapDrawer = (MapDrawer)RuntimeHelpers.GetUninitializedObject(typeof(MapDrawer));
        Map.components = new List<MapComponent>();
    }

    private static void MakeDefs()
    {
        SteelDef = ItemDef("QaSteel", 100);
        OtherDef = ItemDef("QaOther", 1);
        HumanDef = new ThingDef
        {
            defName = "QaHuman",
            thingClass = typeof(Pawn),
            category = ThingCategory.Pawn,
            race = new RaceProperties { intelligence = Intelligence.Humanlike },
            destroyable = true,
        };
        ShelfDef = BuildingDef("QaShelf", typeof(Building_Storage), 1);
        InterfaceDef = BuildingDef("QaInterface", InterfaceType, 1);

        SetDef(typeof(JobDefOf), nameof(JobDefOf.HaulToCell), new JobDef { defName = "HaulToCell", driverClass = typeof(JobDriver_HaulToCell) });
        SetDef(typeof(JobDefOf), nameof(JobDefOf.DoBill), new JobDef { defName = "DoBill", driverClass = typeof(JobDriver_DoBill) });
        SetDef(typeof(JobDefOf), nameof(JobDefOf.Ingest), new JobDef { defName = "Ingest", driverClass = typeof(JobDriver_Ingest) });
        SetDef(typeof(JobDefOf), nameof(JobDefOf.RecolorApparel), new JobDef { defName = "RecolorApparel", driverClass = typeof(JobDriver_DoBill) });
        SetDef(typeof(JobDefOf), nameof(JobDefOf.RefuelAtomic), new JobDef { defName = "RefuelAtomic", driverClass = typeof(JobDriver_RefuelAtomic) });
        SetDef(typeof(JobDefOf), nameof(JobDefOf.RearmTurretAtomic), new JobDef { defName = "RearmTurretAtomic", driverClass = typeof(JobDriver_DoBill) });
        SetDef(typeof(PawnCapacityDefOf), nameof(PawnCapacityDefOf.Manipulation), new PawnCapacityDef { defName = "Manipulation", minForCapable = 0f });
        SetDef(typeof(ConceptDefOf), nameof(ConceptDefOf.Shelves), new ConceptDef { defName = "Shelves" });
        SetDef(typeof(DesignationDefOf), nameof(DesignationDefOf.Haul), new DesignationDef { defName = "Haul" });
    }

    private static ThingDef ItemDef(string name, int stackLimit) => new()
    {
        defName = name,
        thingClass = typeof(Thing),
        category = ThingCategory.Item,
        thingCategories = new List<ThingCategoryDef> { new() { defName = name + "Category" } },
        stackLimit = stackLimit,
        useHitPoints = false,
        destroyable = true,
        passability = Traversability.Standable,
        alwaysHaulable = true,
        drawerType = DrawerType.MapMeshOnly,
    };

    private static ThingDef BuildingDef(string name, Type thingClass, int maxItems) => new()
    {
        defName = name,
        thingClass = thingClass,
        category = ThingCategory.Building,
        passability = Traversability.Standable,
        surfaceType = SurfaceType.None,
        size = new IntVec2(1, 1),
        destroyable = true,
        building = new BuildingProperties { maxItemsInCell = maxItems },
        drawerType = DrawerType.MapMeshOnly,
    };

    private static void SetDef(Type holder, string field, Def value) =>
        AccessTools.Field(holder, field).SetValue(null, value);

    internal static Building_Storage NewShelf(IntVec3 cell, int maxItems = 1, bool subclass = false, StoragePriority priority = StoragePriority.Normal)
    {
        ThingDef def = BuildingDef($"QaShelf_{nextId}", subclass ? typeof(QaStorage) : typeof(Building_Storage), maxItems);
        Building_Storage shelf = subclass ? new QaStorage() : new Building_Storage();
        shelf.def = def;
        shelf.settings = new StorageSettings { owner = shelf };
        SetPriorityRaw(shelf.settings, priority);
        shelf.settings.filter.SetAllow(SteelDef, true);
        shelf.settings.filter.SetAllow(OtherDef, true);
        Register(shelf, cell, edifice: true);
        Map.haulDestinationManager.AddHaulDestination(shelf);
        return shelf;
    }

    internal static Building NewInterface(IntVec3 cell)
    {
        Building iface = (Building)Activator.CreateInstance(InterfaceType)!;
        iface.def = InterfaceDef;
        Register(iface, cell);
        CompPowerTrader power = new() { parent = iface };
        AccessTools.Field(typeof(ThingWithComps), "comps").SetValue(iface, new List<ThingComp> { power });
        AccessTools.Field(InterfaceType, "cachedPower").SetValue(iface, power);
        return iface;
    }

    internal static Thing NewItem(IntVec3 cell, int count = 1, ThingDef? def = null)
    {
        Thing thing = new() { def = def ?? SteelDef, stackCount = count, thingIDNumber = nextId++ };
        Register(thing, cell);
        return thing;
    }

    internal static Thing NewUnspawnedItem(int count = 1, ThingDef? def = null) =>
        new() { def = def ?? SteelDef, stackCount = count, thingIDNumber = nextId++ };

    internal static Thing NewBlocker(IntVec3 cell)
    {
        ThingDef def = new()
        {
            defName = $"QaBlocker_{nextId}",
            thingClass = typeof(Thing),
            category = ThingCategory.Building,
            passability = Traversability.Standable,
            entityDefToBuild = new ThingDef { passability = Traversability.Impassable },
            destroyable = true,
        };
        Thing thing = new() { def = def, stackCount = 1, thingIDNumber = nextId++ };
        Register(thing, cell);
        return thing;
    }

    internal static Fire NewFire(IntVec3 cell)
    {
        ThingDef def = new() { defName = $"QaFire_{nextId}", thingClass = typeof(Fire), category = ThingCategory.Filth, destroyable = true };
        Fire fire = new() { def = def, stackCount = 1, thingIDNumber = nextId++ };
        Register(fire, cell);
        return fire;
    }

    internal static Pawn NewPawn(IntVec3 cell)
    {
        Pawn pawn = new() { def = HumanDef, thingIDNumber = nextId++ };
        SetField(typeof(Thing), "factionInt", pawn, PlayerFaction);
        pawn.jobs = new Pawn_JobTracker(pawn);
        pawn.carryTracker = new Pawn_CarryTracker(pawn);
        pawn.inventory = new Pawn_InventoryTracker(pawn);
        pawn.health = (Pawn_HealthTracker)RuntimeHelpers.GetUninitializedObject(typeof(Pawn_HealthTracker));
        pawn.health.capacities = (PawnCapacitiesHandler)RuntimeHelpers.GetUninitializedObject(typeof(PawnCapacitiesHandler));
        SetHealth(pawn, PawnHealthState.Mobile);
        pawn.mindState = new Pawn_MindState(pawn);
        pawn.playerSettings = (Pawn_PlayerSettings)RuntimeHelpers.GetUninitializedObject(typeof(Pawn_PlayerSettings));
        Register(pawn, cell);
        return pawn;
    }

    internal static void SetPosition(Thing thing, IntVec3 cell)
    {
        if (thing.Spawned && thing.Position != cell)
        {
            Map map = thing.Map;
            map.thingGrid.Deregister(thing);
            SetField(typeof(Thing), "positionInt", thing, cell);
            map.thingGrid.Register(thing);
        }
        else SetField(typeof(Thing), "positionInt", thing, cell);
    }

    internal static void SetHealth(Pawn pawn, PawnHealthState state) =>
        AccessTools.Field(typeof(Pawn_HealthTracker), "healthState").SetValue(pawn.health, state);

    internal static void GiveCarried(Pawn pawn, Thing thing) => pawn.carryTracker.innerContainer.TryAdd(thing, canMergeWithExistingStacks: false);

    internal static Job NewJob(Pawn pawn, JobDef def, IntVec3 destination, Building? iface = null, HaulMode haulMode = HaulMode.ToCellStorage)
    {
        Job job = new() { def = def, haulMode = haulMode, count = 1 };
        job.SetTarget(TargetIndex.B, destination);
        if (iface != null) job.SetTarget(TargetIndex.C, iface);
        pawn.jobs.curJob = job;
        return job;
    }

    internal static object NewNetwork(Building iface, params ISlotGroupParent[] containers)
    {
        object network = Activator.CreateInstance(NetworkType)!;
        AccessTools.Field(NetworkType, "networkId").SetValue(network, $"qa-{nextId++}");
        ((HashSet<Building>)AccessTools.Field(NetworkType, "interfaces").GetValue(network)!).Add(iface);
        HashSet<ISlotGroupParent> connected = (HashSet<ISlotGroupParent>)AccessTools.Field(NetworkType, "connectedContainers").GetValue(network)!;
        foreach (ISlotGroupParent container in containers) connected.Add(container);
        ((IList)AccessTools.Property(ManagerType, "AllNetworks").GetValue(Manager)!).Add(network);
        ((IDictionary)AccessTools.Field(ManagerType, "buildingToNetwork").GetValue(Manager)!).Add(iface, network);
        IDictionary containerMap = (IDictionary)AccessTools.Field(ManagerType, "containerToNetwork").GetValue(Manager)!;
        foreach (ISlotGroupParent container in containers) containerMap[container] = network;
        FinalizeNetwork(network, containers);
        return network;
    }

    internal static void AddContainer(object network, ISlotGroupParent container)
    {
        ((HashSet<ISlotGroupParent>)AccessTools.Field(NetworkType, "connectedContainers").GetValue(network)!).Add(container);
        ((IDictionary)AccessTools.Field(ManagerType, "containerToNetwork").GetValue(Manager)!).Add(container, network);
        FinalizeNetwork(network, container);
    }

    private static void FinalizeNetwork(object network, params ISlotGroupParent[] containers)
    {
        HashSet<ThingDef> globals = (HashSet<ThingDef>)AccessTools.Field(ManagerType, "globalAcceptedDefs").GetValue(Manager)!;
        foreach (ISlotGroupParent container in containers)
        foreach (ThingDef def in container.GetStoreSettings().filter.AllowedThingDefs) globals.Add(def);
        Invoke(network, "RebuildInterfaceCache");
        Invoke(network, "RebuildContainerSummaries");
        Invoke(network, "RebuildAcceptedContainersIndex");
        Invoke(network, "RecalcTopologyHash");
        Invoke(network, "MarkDirty");
    }

    internal static Zone_Stockpile NewZone(object network)
    {
        Zone_Stockpile zone = new()
        {
            settings = null!,
            label = $"QaZone_{nextId++}",
        };
        AccessTools.Field(typeof(Zone), "zoneManager").SetValue(zone, Map.zoneManager);
        zone.settings = new StorageSettings { owner = zone };
        SetPriorityRaw(zone.settings, StoragePriority.Normal);
        zone.settings.filter.SetAllow(SteelDef, true);
        zone.settings.filter.SetAllow(OtherDef, true);
        Map.zoneManager.RegisterZone(zone);
        AddContainer(network, zone);
        return zone;
    }

    internal static Building NewConnector(IntVec3 cell, object network, bool input = true)
    {
        Type compType = RimAssembly.GetType("RimIOT.Comp_NetworkNode", true)!;
        Type propsType = RimAssembly.GetType("RimIOT.CompProperties_NetworkNode", true)!;
        Type roleType = RimAssembly.GetType("RimIOT.NetworkNodeRole", true)!;
        CompProperties props = (CompProperties)Activator.CreateInstance(propsType)!;
        AccessTools.Field(propsType, "role").SetValue(props, Enum.Parse(roleType, input ? "InputConnector" : "Cable"));
        ThingDef def = BuildingDef($"QaConnector_{nextId}", typeof(Building), 1);
        def.comps = new List<CompProperties> { props };
        Building building = new() { def = def, thingIDNumber = nextId++ };
        Register(building, cell, edifice: true);
        building.InitializeComps();
        ((HashSet<Building>)AccessTools.Field(NetworkType, input ? "inputConnectors" : "cables").GetValue(network)!).Add(building);
        Check(building.AllComps.Any(compType.IsInstanceOfType), "Connector fixture did not initialize Comp_NetworkNode.");
        return building;
    }

    internal static object? Summary(object network, ISlotGroupParent parent) => Invoke(network, "GetSummary", parent);

    internal static T Field<T>(object target, string name) => (T)AccessTools.Field(target.GetType(), name).GetValue(target)!;

    internal static object? Invoke(object target, string method, params object?[] args)
    {
        Type[] types = args.Select(arg => arg?.GetType() ?? typeof(object)).ToArray();
        MethodInfo? info = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .FirstOrDefault(candidate => candidate.Name == method && candidate.GetParameters().Length == args.Length &&
                (types.Length == 0 || candidate.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(types)));
        info ??= target.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .FirstOrDefault(candidate => candidate.Name == method && candidate.GetParameters().Length == args.Length);
        if (info == null) throw new MissingMethodException(target.GetType().FullName, method);
        try { return info.Invoke(target, args); }
        catch (TargetInvocationException exception) when (exception.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    internal static void SetPriorityRaw(StorageSettings settings, StoragePriority priority) =>
        AccessTools.Field(typeof(StorageSettings), "priorityInt").SetValue(settings, priority);

    internal static int ItemsAt(IntVec3 cell, ThingDef? def = null) => Map.thingGrid.ThingsListAt(cell)
        .Where(thing => thing.def.EverStorable(false) && (def == null || thing.def == def)).Sum(thing => thing.stackCount);

    private static void Register(Thing thing, IntVec3 cell, bool edifice = false)
    {
        if (thing.thingIDNumber == 0) thing.thingIDNumber = nextId++;
        if (thing.stackCount <= 0) thing.stackCount = 1;
        SetField(typeof(Thing), "positionInt", thing, cell);
        SetField(typeof(Thing), "mapIndexOrState", thing, (sbyte)0);
        if (thing.Faction == null && thing is Building) SetField(typeof(Thing), "factionInt", thing, PlayerFaction);
        Map.spawnedThings.TryAdd(thing, canMergeWithExistingStacks: false);
        Map.listerThings.Add(thing);
        Map.thingGrid.Register(thing);
        if (edifice && thing is Building building) Map.edificeGrid.Register(building);
    }

    private static void SetField(Type type, string name, object target, object? value) =>
        AccessTools.Field(type, name).SetValue(target, value);

    public static bool CaptureMessage(string text) { Logs.Add("MESSAGE: " + text); return false; }
    public static bool CaptureWarning(string text) { Logs.Add("WARNING: " + text); return false; }
    public static bool CaptureError(string text) { Logs.Add("ERROR: " + text); return false; }
    public static bool Skip() => false;
    public static bool Capable(ref bool __result) { __result = ManipulationCapable; return false; }
    public static bool MaxStack(ThingDef td, ref int __result) { __result = td.stackLimit; return false; }
    public static bool NotSelected(ref bool __result) { __result = false; return false; }
    public static bool DestinationEnabled(ref bool __result) { __result = HaulDestinationEnabled; return false; }
    public static bool Powered(ref bool __result) { __result = PowerOn; return false; }
    public static bool Reachable(ref bool __result) { __result = true; return false; }
    public static bool ForbiddenCell(ref bool __result) { __result = CellForbidden; return false; }
    public static bool StaticFire(IntVec3 c, Map map, ref bool __result)
    {
        __result = map.thingGrid.ThingsListAt(c).Any(thing => thing is Fire { parent: null });
        return false;
    }
    public static bool BestStorageProbe(ref bool __result) { BestStorageProbeCalls++; __result = true; return false; }
    public static void SettingsChangedProbe() => SettingsChangedCalls++;
    public static void ThirdPartyStoragePostfix() { }
    public static bool GetSelector(ref Selector __result) { __result = QaSelector; return false; }
    public static bool GetActiveAssemblies(ref IEnumerable<Assembly> __result) { __result = new[] { typeof(GenTypes).Assembly, RimAssembly }; return false; }
    public static bool GetEverStorable(ref StorageSettings __result)
    {
        everStorable ??= new StorageSettings();
        everStorable.filter.SetAllow(SteelDef, true);
        everStorable.filter.SetAllow(OtherDef, true);
        __result = everStorable;
        return false;
    }
    public static bool GetNoZone(ref Zone? __result) { __result = null; return false; }
    public static bool GetNoDesignation(ref Designation? __result) { __result = null; return false; }
    public static bool NearSpot(IntVec3 center, out IntVec3 bestSpot, ref bool __result)
    {
        bestSpot = center;
        __result = true;
        return false;
    }
    public static bool EstimateDistance(IntVec3 from, IntVec3 to, Map map, ref float __result)
    {
        __result = (from - to).LengthHorizontalSquared;
        return false;
    }

    public static bool SpawnMinimal(Thing __instance, Map map, bool respawningAfterLoad)
    {
        if (__instance.Spawned) return false;
        SetField(typeof(Thing), "mapIndexOrState", __instance, (sbyte)Find.Maps.IndexOf(map));
        map.spawnedThings.TryAdd(__instance, canMergeWithExistingStacks: false);
        map.listerThings.Add(__instance);
        map.thingGrid.Register(__instance);
        if (__instance is IHaulDestination destination) map.haulDestinationManager.AddHaulDestination(destination);
        return false;
    }

    public static bool DespawnMinimal(Thing __instance, DestroyMode mode)
    {
        if (!__instance.Spawned) return false;
        Map map = __instance.Map;
        map.spawnedThings.Remove(__instance);
        map.listerThings.Remove(__instance);
        map.thingGrid.Deregister(__instance);
        SetField(typeof(Thing), "mapIndexOrState", __instance, (sbyte)-1);
        return false;
    }

    public static bool DestroyMinimal(Thing __instance, DestroyMode mode)
    {
        if (__instance.Destroyed) return false;
        if (__instance.Spawned) DespawnMinimal(__instance, mode);
        __instance.holdingOwner?.Notify_ContainedItemDestroyed(__instance);
        SetField(typeof(Thing), "mapIndexOrState", __instance, (sbyte)-2);
        __instance.stackCount = 0;
        return false;
    }
}
