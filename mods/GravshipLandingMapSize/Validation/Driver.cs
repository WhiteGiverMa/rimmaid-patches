using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;
using WhiteGiver.GravshipLandingMapSize;

internal static class Driver
{
    private const string QaHarmonyId = "whitegiver.odyssey.gravshiplandingmapsize.qa";
    private static readonly Harmony QaHarmony = new(QaHarmonyId);

    private static int checks;
    private static IntVec3 lastGeneratedMapSize;
    private static int generateMapCallCount;
    private static bool interceptGenerateMap;
    private static bool simulateLandingConfirmation = true;

    private static readonly List<string> drawnButtons = new();
    private static readonly List<string> drawnLabels = new();
    private static string? buttonToClick;
    private static readonly List<Window> addedWindows = new();
    private static readonly List<string> loggedWarnings = new();
    private static readonly List<string> loggedErrors = new();

    private static World world = null!;
    private static PlanetLayer surfaceLayer = null!;
    private static PlanetLayer orbitLayer = null!;
    private static WorldObjectDef settlementDef = null!;
    private static WorldObjectDef spaceDef = null!;
    private static WorldObjectDef asteroidDef = null!;
    private static WorldObjectDef siteDef = null!;

    internal static void Run(string mod, bool withMapPreview)
    {
        SetupFixture(mod);

        TestRedBaselineBeforePatch(withMapPreview);

        // Apply actual mod patches + optional MapPreview startup
        GravshipLandingPatches.Apply();
        Check(GravshipLandingPatches.ArriveNewMapPatched, "ArriveNewMap transpiler anchor matched exactly once");

        GravshipLandingMapSizeSettings settings = new();
        typeof(GravshipLandingMapSizeMod).GetProperty("Settings")!.SetValue(null, settings);

        if (withMapPreview)
        {
            MapPreviewCompat.TryInstall();
            Check(MapPreviewCompat.IsInstalled, "MapPreviewCompat installed against real MapPreview 1.13.3 assemblies");
        }
        else
        {
            MapPreviewCompat.TryInstall();
            Check(!MapPreviewCompat.IsInstalled, "MapPreviewCompat stays cleanly inactive without MapPreview assemblies");
        }

        TestHullBoundsAndSafetyFloor();
        TestArriveNewMapPrecedenceAndIsolation();
        TestPilotConsolePickerUiAndCancelFlow();
        TestScribePersistenceAcrossSaveLoad();
        if (withMapPreview)
        {
            TestMapPreviewSyncAndInvalidation();
        }

        TestLandingFailureDiagnosticLog();

        Check(loggedErrors.Count == 0, $"no unexpected errors logged (got {loggedErrors.Count})");
        Console.WriteLine($"PASS: {checks} runtime checks succeeded (withMapPreview={withMapPreview}).");
    }

    private static void SetupFixture(string mod)
    {
        // Set odysseyActive = true & Prefs.data
        SetStaticFieldOrProp(typeof(Prefs), "data", RuntimeHelpers.GetUninitializedObject(typeof(PrefsData)));
        SetStaticFieldOrProp(typeof(ModsConfig), "odysseyActive", true);
        Current.ProgramState = ProgramState.Playing;

        QaHarmony.Patch(
            AccessTools.Method(typeof(ColoredText), nameof(ColoredText.Resolve), new[] { typeof(TaggedString) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(PlainTextResolvePrefix)));

        LoadedLanguage language = new("ChineseSimplified");
        SetField(language, "dataIsLoaded", true);
        SetField(language, "workerInt", new LanguageWorker_English());
        LanguageDatabase.activeLanguage = language;
        LanguageDatabase.defaultLanguage = language;
        foreach (XElement entry in XDocument.Load(Path.Combine(mod, "Languages/ChineseSimplified/Keyed/GravshipLandingMapSize.xml")).Root!.Elements())
        {
            language.keyedReplacements[entry.Name.LocalName] = new LoadedLanguage.KeyedReplacement
            {
                key = entry.Name.LocalName,
                value = entry.Value
            };
        }

        Dictionary<string, string> coreKeys = new()
        {
            ["GravshipLandingSite"] = "{0}着陆点",
            ["NewSettlement"] = "新定居点",
            ["ChooseWhereToLand"] = "选择着陆地点",
            ["MessageNoLandingSiteSelected"] = "请先选择一个着陆点。",
            ["Cancel"] = "取消",
            ["Next"] = "下一步",
            ["SelectRandomSite"] = "随机选择",
            ["MustSelectStartingSite"] = "必须选择地点",
            ["MapSizeSmall"] = "小",
            ["MapSizeMedium"] = "中",
            ["MapSizeLarge"] = "大",
            ["MapSizeExtreme"] = "超大（测试）",
            ["MapSizeDesc"] = "{0}x{0}（{1}个方块）"
        };
        foreach (var kv in coreKeys)
        {
            language.keyedReplacements[kv.Key] = new LoadedLanguage.KeyedReplacement { key = kv.Key, value = kv.Value };
        }

        Game game = (Game)RuntimeHelpers.GetUninitializedObject(typeof(Game));
        SetField(game, "components", new List<GameComponent>());
        SetField(game, "maps", new List<Map>());
        Current.Game = game;
        game.components.Add(new GameComponent_GravshipLandingSize(game));

        UniqueIDsManager ids = new();
        SetField(game, "uniqueIDsManager", ids);
        SetField(game, "tickManager", (TickManager)RuntimeHelpers.GetUninitializedObject(typeof(TickManager)));

        FactionDef playerFactionDef = new() { defName = "PlayerColony", isPlayer = true, pawnsPlural = "colonists" };
        Faction playerFaction = (Faction)RuntimeHelpers.GetUninitializedObject(typeof(Faction));
        playerFaction.def = playerFactionDef;
        playerFaction.loadID = 1;
        FactionManager factionManager = (FactionManager)RuntimeHelpers.GetUninitializedObject(typeof(FactionManager));
        SetField(factionManager, "ofPlayer", playerFaction);

        settlementDef = new WorldObjectDef
        {
            defName = "Settlement",
            worldObjectClass = typeof(Settlement),
            canHaveFaction = true
        };
        WorldObjectDefOf.Settlement = settlementDef;
        KeyBindingDefOf.Accept = new KeyBindingDef { defName = "Accept" };
        KeyBindingDefOf.Cancel = new KeyBindingDef { defName = "Cancel" };

        spaceDef = new WorldObjectDef
        {
            defName = "Space",
            worldObjectClass = typeof(SpaceMapParent),
            canResizeToGravship = true
        };

        asteroidDef = new WorldObjectDef
        {
            defName = "AsteroidMiningSite",
            worldObjectClass = typeof(MapParent),
            overrideMapSize = new IntVec3(250, 1, 250)
        };

        siteDef = new WorldObjectDef
        {
            defName = "Site",
            worldObjectClass = typeof(Site)
        };

        PlanetLayerDef surfaceLayerDef = new() { defName = "Surface" };
        SetField(surfaceLayerDef, "defaultMapWorldObject", settlementDef);
        SetField(surfaceLayerDef, "settlementWorldObjectDef", settlementDef);

        PlanetLayerDef orbitLayerDef = new() { defName = "Orbit", isSpace = true };
        SetField(orbitLayerDef, "defaultMapWorldObject", spaceDef);
        SetField(orbitLayerDef, "settlementWorldObjectDef", new WorldObjectDef
        {
            defName = "SpaceSettlement",
            worldObjectClass = typeof(Settlement),
            overrideMapSize = new IntVec3(200, 1, 200)
        });

        surfaceLayer = (PlanetLayer)RuntimeHelpers.GetUninitializedObject(typeof(SurfaceLayer));
        SetField(surfaceLayer, "def", surfaceLayerDef);
        SetField(surfaceLayer, "layerId", 0);
        SetField(surfaceLayer, "isRootSurface", true);
        SetField(surfaceLayer, "tiles", new List<Tile>());

        orbitLayer = (PlanetLayer)RuntimeHelpers.GetUninitializedObject(typeof(PlanetLayer));
        SetField(orbitLayer, "def", orbitLayerDef);
        SetField(orbitLayer, "layerId", 1);
        SetField(orbitLayer, "isRootSurface", false);
        SetField(orbitLayer, "tiles", new List<Tile>());

        WorldGrid grid = (WorldGrid)RuntimeHelpers.GetUninitializedObject(typeof(WorldGrid));
        Dictionary<int, PlanetLayer> layers = new()
        {
            [0] = surfaceLayer,
            [1] = orbitLayer
        };
        SetField(grid, "planetLayers", layers);
        SetField(grid, "surface", surfaceLayer);
        SetField(grid, "orbit", orbitLayer);

        world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
        world.info = new WorldInfo { initialMapSize = new IntVec3(325, 1, 325), seedString = " rimmaid " };
        world.grid = grid;
        world.worldObjects = new WorldObjectsHolder();
        world.factionManager = factionManager;
        world.UI = (WorldInterface)RuntimeHelpers.GetUninitializedObject(typeof(WorldInterface));
        world.UI.selector = new WorldSelector();
        world.UI.tilePicker = new TilePicker();
        SetField(world, "components", new List<WorldComponent>());

        WorldComponent_GravshipController controller = (WorldComponent_GravshipController)RuntimeHelpers.GetUninitializedObject(typeof(WorldComponent_GravshipController));
        controller.world = world;
        world.components.Add(controller);

        Current.Game.World = world;

        UIRoot_Play uiRoot = (UIRoot_Play)RuntimeHelpers.GetUninitializedObject(typeof(UIRoot_Play));
        uiRoot.windows = new WindowStack();
        Root_Play rootPlay = (Root_Play)RuntimeHelpers.GetUninitializedObject(typeof(Root_Play));
        rootPlay.uiRoot = uiRoot;
        SetStaticFieldOrProp(typeof(Current), "rootInt", rootPlay);
        SetStaticFieldOrProp(typeof(Current), "rootPlayInt", rootPlay);
        UI.screenWidth = 1920;
        UI.screenHeight = 1080;

        // Stub out heavy Unity/World side effects in QA harness while driving real ArriveNewMap & TilePicker
        QaHarmony.Patch(
            AccessTools.Method(typeof(GetOrGenerateMapUtility), nameof(GetOrGenerateMapUtility.GetOrGenerateMap),
                new[] { typeof(PlanetTile), typeof(IntVec3), typeof(WorldObjectDef), typeof(IEnumerable<GenStepWithParams>), typeof(bool) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(GetOrGenerateMapStubPrefix)));

        QaHarmony.Patch(
            AccessTools.PropertySetter(typeof(WorldObject), nameof(WorldObject.Tile)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(WorldObjectSetTileStubPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(WorldObjectsAddStubPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(SettleUtility), nameof(SettleUtility.AddNewHome)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(AddNewHomeStubPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(TaleRecorder), nameof(TaleRecorder.RecordTale)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(RecordTaleStubPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(LongEventHandler), nameof(LongEventHandler.ExecuteWhenFinished)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(ExecuteWhenFinishedStubPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(GenWorld), nameof(GenWorld.MouseTile)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(MouseTileInvalidPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(GUI), nameof(GUI.DrawTexture), new[] { typeof(Rect), typeof(Texture) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(NoOpPrefix)));

        QaHarmony.Patch(
            AccessTools.PropertyGetter(typeof(Event), nameof(Event.current)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(EventCurrentStubPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(CameraJumper), nameof(CameraJumper.TryJump), new[] { typeof(GlobalTargetInfo), typeof(CameraJumper.MovementMode) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(CameraJumpStubPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(Widgets), nameof(Widgets.DrawWindowBackground), new[] { typeof(Rect) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(NoOpPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonText), new[] { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(ButtonTextStubPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(string) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(LabelStubPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(TooltipHandler), nameof(TooltipHandler.TipRegion), new[] { typeof(Rect), typeof(TipSignal) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(NoOpPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(SoundStarter), nameof(SoundStarter.PlayOneShotOnCamera)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(NoOpPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(Messages), nameof(Messages.Message), new[] { typeof(string), typeof(MessageTypeDef), typeof(bool) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(NoOpPrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(WindowStack), nameof(WindowStack.Add)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(WindowStackAddStubPrefix)));

        QaHarmony.Patch(
            AccessTools.PropertyGetter(typeof(Text), nameof(Text.Font)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(FontGetterStub)));
        QaHarmony.Patch(
            AccessTools.PropertySetter(typeof(Text), nameof(Text.Font)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(NoOpPrefix)));
        QaHarmony.Patch(
            AccessTools.PropertyGetter(typeof(Text), nameof(Text.Anchor)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(AnchorGetterStub)));
        QaHarmony.Patch(
            AccessTools.PropertySetter(typeof(Text), nameof(Text.Anchor)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(NoOpPrefix)));
        QaHarmony.Patch(
            AccessTools.Method(typeof(Text), nameof(Text.CalcSize)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(CalcSizeStubPrefix)));
        QaHarmony.Patch(
            AccessTools.Method(typeof(Mouse), nameof(Mouse.IsOver)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(MouseIsOverStubPrefix)));
        QaHarmony.Patch(
            AccessTools.PropertyGetter(typeof(Event), nameof(Event.mousePosition)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(MousePosZeroPrefix)));
        QaHarmony.Patch(
            AccessTools.PropertyGetter(typeof(Event), nameof(Event.type)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(EventTypeRepaintPrefix)));
        QaHarmony.Patch(
            AccessTools.PropertyGetter(typeof(KeyBindingDef), nameof(KeyBindingDef.KeyDownEvent)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(KeyDownFalsePrefix)));

        QaHarmony.Patch(
            AccessTools.Method(typeof(Log), nameof(Log.Warning), new[] { typeof(string) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(LogWarningPrefix)));
        QaHarmony.Patch(
            AccessTools.Method(typeof(Log), nameof(Log.Error), new[] { typeof(string) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(LogErrorPrefix)));
    }

    private static void TestRedBaselineBeforePatch(bool withMapPreview)
    {
        interceptGenerateMap = true;
        Gravship ship = CreateTestGravship(id: 101, engineId: 501, bounds: new CellRect(-12, -10, 25, 22), destTile: new PlanetTile(10, 0));
        GameComponent_GravshipLandingSize.GetCurrent()!.RecordTakeoffSelection(ship.Engine, 250);
        GameComponent_GravshipLandingSize.GetCurrent()!.TransferEngineToGravship(ship.Engine, ship);

        GravshipUtility.ArriveNewMap(ship);
        Equal(new IntVec3(325, 1, 325), lastGeneratedMapSize, "RED: unpatched ArriveNewMap ignores per-flight 250 selection and generates 325x325");

        if (withMapPreview)
        {
            Type msu = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "MapPreview").GetType("MapPreview.MapSizeUtility")!;
            MethodInfo det = msu.GetMethod("DetermineMapSize", new[] { typeof(World), typeof(PlanetTile), typeof(MapParent) })!;
            IntVec2 mpSize = (IntVec2)det.Invoke(null, new object?[] { world, new PlanetTile(11, 0), null })!;
            Equal(new IntVec2(325, 325), mpSize, "RED: unpatched MapPreview DetermineMapSize returns 325x325 in Playing state");
        }

        GameComponent_GravshipLandingSize.GetCurrent()!.ClearGravshipSize(ship);
    }

    private static void TestHullBoundsAndSafetyFloor()
    {
        // Asymmetric off-center hull: engine at (100, 0, 100), cells spanning x:[60..119] (width 60), z:[85..179] (height 95)
        List<IntVec3> cells = new();
        for (int x = 60; x <= 119; x++)
        {
            for (int z = 85; z <= 179; z++)
            {
                if (x == 60 || x == 119 || z == 85 || z == 179 || (x == 100 && z == 100))
                {
                    cells.Add(new IntVec3(x, 0, z));
                }
            }
        }

        CellRect bounds = GravshipLandingSizeLogic.ComputeSubstructureBounds(cells, new IntVec3(100, 0, 100));
        Equal(new IntVec2(60, 95), bounds.Size, "hull bounds use true Width x Height span rather than maxX/maxZ");
        int minSafe = GravshipLandingSizeLogic.ComputeMinSafeSide(bounds);
        Equal(200, minSafe, "95-cell ship + 46 margin = 141, floored to vanilla min preset 200");

        // Larger hull: 190 x 80 -> minSafe = 190 + 46 = 236 -> disables 200 and 225, enables 250+
        CellRect wideBounds = new(-95, -40, 190, 80);
        int wideMinSafe = GravshipLandingSizeLogic.ComputeMinSafeSide(wideBounds);
        Equal(236, wideMinSafe, "190-wide hull requires >= 236 safe side");
        Check(!GravshipLandingSizeLogic.IsPresetSafe(200, wideMinSafe, 325), "200x200 disabled for 190-wide hull");
        Check(!GravshipLandingSizeLogic.IsPresetSafe(225, wideMinSafe, 325), "225x225 disabled for 190-wide hull");
        Check(GravshipLandingSizeLogic.IsPresetSafe(250, wideMinSafe, 325), "250x250 enabled for 190-wide hull");

        int clamped = GravshipLandingSizeLogic.SanitizeInitialPreset(200, wideMinSafe, 325, out bool wasClamped);
        Check(wasClamped && clamped == 250, "default 200 preset auto-clamps up to 250 for 190-wide hull");

        // Arrival safety clamp if somehow a too-small size was persisted
        loggedWarnings.Clear();
        IntVec3 safeBase = GravshipLandingSizeLogic.ResolveBaseLandingSize(new IntVec3(325, 1, 325), 200, wideBounds);
        Equal(new IntVec3(236, 1, 236), safeBase, "ResolveBaseLandingSize clamps unsafe persisted size up to minSafeSide");
        Check(loggedWarnings.Count == 1, "ResolveBaseLandingSize logs a warning when clamping");
        loggedWarnings.Clear();
    }

    private static void TestArriveNewMapPrecedenceAndIsolation()
    {
        GameComponent_GravshipLandingSize comp = GameComponent_GravshipLandingSize.GetCurrent()!;

        // 1. Custom 250x250 on ordinary blank surface tile
        Gravship ship250 = CreateTestGravship(201, 601, new CellRect(-15, -15, 31, 31), new PlanetTile(20, 0));
        comp.RecordTakeoffSelection(ship250.Engine, 250);
        comp.TransferEngineToGravship(ship250.Engine, ship250);
        GravshipUtility.ArriveNewMap(ship250);
        Equal(new IntVec3(250, 1, 250), lastGeneratedMapSize, "GREEN: ordinary surface tile generates selected 250x250");
        Equal(new IntVec3(325, 1, 325), world.info.initialMapSize, "World.info.initialMapSize remains untouched at 325x325");

        // 2. World default (0) on ordinary surface tile -> 325x325
        Gravship shipDefault = CreateTestGravship(202, 602, new CellRect(-15, -15, 31, 31), new PlanetTile(21, 0));
        GravshipUtility.ArriveNewMap(shipDefault);
        Equal(new IntVec3(325, 1, 325), lastGeneratedMapSize, "unconfigured / default flight keeps world 325x325");

        // 3. Non-gravship GetOrGenerateMap overload -> 325x325
        GetOrGenerateMapUtility.GetOrGenerateMap(new PlanetTile(22, 0), settlementDef);
        Equal(new IntVec3(325, 1, 325), lastGeneratedMapSize, "non-gravship GetOrGenerateMap stays 325x325");

        // 4. Asteroid with overrideMapSize = 250 when flight selected 200 -> stays 250!
        PlanetTile asteroidTile = new(23, 1);
        MapParent asteroid = CreateMapParent(asteroidDef, asteroidTile);
        world.worldObjects.MapParents.Add(asteroid);
        Gravship shipToAsteroid = CreateTestGravship(203, 603, new CellRect(-10, -10, 21, 21), asteroidTile);
        comp.RecordTakeoffSelection(shipToAsteroid.Engine, 200);
        comp.TransferEngineToGravship(shipToAsteroid.Engine, shipToAsteroid);
        GravshipUtility.ArriveNewMap(shipToAsteroid);
        Equal(new IntVec3(250, 1, 250), lastGeneratedMapSize, "WorldObjectDef.overrideMapSize (250) wins over selected 200");

        // 5. Empty Orbit tile (DefaultWorldObject = Space with canResizeToGravship) -> dynamic ceil(maxX/100)*100
        PlanetTile orbitTile = new(24, 1);
        Gravship shipToSpace = CreateTestGravship(204, 604, new CellRect(0, 0, 120, 80), orbitTile);
        comp.RecordTakeoffSelection(shipToSpace.Engine, 225);
        comp.TransferEngineToGravship(shipToSpace.Engine, shipToSpace);
        GravshipUtility.ArriveNewMap(shipToSpace);
        Equal(new IntVec3(200, 1, 100), lastGeneratedMapSize, "Space canResizeToGravship dynamic sizing preserved");

        // 6. Site with minMapSize = 275 when flight selected 200 -> raised to 275!
        PlanetTile siteTile = new(25, 0);
        Site site = CreateTestSite(siteTile, minSide: 275);
        world.worldObjects.MapParents.Add(site);
        Gravship shipToSite = CreateTestGravship(205, 605, new CellRect(-10, -10, 21, 21), siteTile);
        comp.RecordTakeoffSelection(shipToSite.Engine, 200);
        comp.TransferEngineToGravship(shipToSite.Engine, shipToSite);
        GravshipUtility.ArriveNewMap(shipToSite);
        Equal(new IntVec3(275, 1, 275), lastGeneratedMapSize, "Site minMapSize (275) raises selected 200 to 275");

        // 7. Site with minMapSize = 200 when flight selected 250 -> stays 250 (not 325, not 200)
        PlanetTile smallSiteTile = new(26, 0);
        Site smallSite = CreateTestSite(smallSiteTile, minSide: 200);
        world.worldObjects.MapParents.Add(smallSite);
        Gravship shipToSmallSite = CreateTestGravship(206, 606, new CellRect(-10, -10, 21, 21), smallSiteTile);
        comp.RecordTakeoffSelection(shipToSmallSite.Engine, 250);
        comp.TransferEngineToGravship(shipToSmallSite.Engine, shipToSmallSite);
        GravshipUtility.ArriveNewMap(shipToSmallSite);
        Equal(new IntVec3(250, 1, 250), lastGeneratedMapSize, "Site with minMapSize 200 uses selected 250 instead of 325");

        // 8. Existing map: ArriveExistingMap does NOT call GetOrGenerateMap
        int beforeCalls = generateMapCallCount;
        PlanetTile homeTile = new(1, 0);
        Map existingHomeMap = CreateDummyMap(homeTile, new IntVec3(325, 1, 325));
        Settlement homeSettlement = (Settlement)CreateMapParent(settlementDef, homeTile);
        world.worldObjects.MapParents.Add(homeSettlement);
        Current.Game.Maps.Add(existingHomeMap);
        existingHomeMap.info.parent = homeSettlement;
        Equal(new IntVec3(325, 1, 325), GravshipLandingSizeLogic.PredictLandingMapSize(
            world.info.initialMapSize, 200, new CellRect(0, 0, 20, 20), homeTile, homeSettlement, out EffectiveSizeReason homeReason),
            "PredictLandingMapSize reports existing home map stays 325x325");
        Equal(EffectiveSizeReason.ExistingMap, homeReason, "PredictLandingMapSize flags ExistingMap");
        Equal(beforeCalls, generateMapCallCount, "existing map check invoked zero map generations");
    }

    private static void TestPilotConsolePickerUiAndCancelFlow()
    {
        GameComponent_GravshipLandingSize comp = GameComponent_GravshipLandingSize.GetCurrent()!;
        GravshipLandingMapSizeMod.Settings!.defaultLandingSize = 250;

        Building_GravEngine engine = CreateDummyEngine(thingId: 777, hullSpanX: 40, hullSpanZ: 40);
        CompPilotConsole console = new() { parent = (ThingWithComps)RuntimeHelpers.GetUninitializedObject(typeof(Building)), engine = engine };
        Map consoleMap = CreateDummyMap(new PlanetTile(5, 0), new IntVec3(325, 1, 325));
        SetField(console.parent, "mapIndexOrState", (sbyte)0);
        Current.Game.Maps.Clear();
        Current.Game.Maps.Add(consoleMap);

        // 1. ViewRange (launching: false) must NOT open gravship size selector
        console.StartChoosingDestination_NewTemp(launching: false);
        Check(Find.TilePicker.Active && !GameComponent_GravshipLandingSize.IsGravshipLaunchPickerActive(),
            "ViewRange (launching: false) does not activate landing size selector");
        drawnButtons.Clear();
        Find.TilePicker.TileSelectorOnGUI();
        Check(!drawnButtons.Any(b => b.Contains("250")), "ViewRange draws no landing size button");
        Find.TilePicker.StopTargeting();

        // 2. Real launch picker (launching: true) opens selector with default 250x250
        console.StartChoosingDestination_NewTemp(launching: true);
        Check(GameComponent_GravshipLandingSize.IsGravshipLaunchPickerActive(), "launching: true activates landing size selector");
        Equal(250, GameComponent_GravshipLandingSize.ActivePickerSelectedSize, "initial picker preset honors ModSettings default 250");

        // Select a blank surface tile so status line also renders
        Find.WorldInterface.SelectedTile = new PlanetTile(30, 0);
        drawnButtons.Clear();
        drawnLabels.Clear();
        addedWindows.Clear();
        buttonToClick = "落地图：250×250";
        Find.TilePicker.TileSelectorOnGUI();

        Check(drawnButtons.Any(b => b.Contains("落地图：250×250")), "TileSelectorOnGUI renders translated landing size selector button above bottom bar");
        Check(drawnLabels.Any(l => l.Contains("250×250")), "TileSelectorOnGUI renders translated effective size status line for selected tile");
        FloatMenu? menu = addedWindows.OfType<FloatMenu>().SingleOrDefault();
        Check(menu != null, "clicking landing size button opens FloatMenu");

        List<FloatMenuOption> opts = (List<FloatMenuOption>)AccessTools.Field(typeof(FloatMenu), "options")!.GetValue(menu)!;
        Equal(7, opts.Count, "FloatMenu offers World Default + all 6 vanilla presets (200..325)");
        Check(opts.All(o => !o.Disabled), "all 6 presets enabled for 40x40 hull");

        // Pick 225x225 from the FloatMenu
        opts[2].action(); // index 0 = default, 1 = 200, 2 = 225
        Equal(225, GameComponent_GravshipLandingSize.ActivePickerSelectedSize, "selecting 225x225 updates active picker state");
        Check(comp.TryGetEngineSize(engine.thingIDNumber, out int recorded) && recorded == 225, "engine selection recorded as 225");

        // Simulate TilePicker confirmation sequence: StopTargetingInt() runs BEFORE tileChosen -> InitiateTakeoff -> GenerateGravship
        MethodInfo stopInt = AccessTools.Method(typeof(TilePicker), "StopTargetingInt")!;
        stopInt.Invoke(Find.TilePicker, null);
        Check(!GameComponent_GravshipLandingSize.IsGravshipLaunchPickerActive(), "StopTargetingInt closes transient UI session");
        Check(comp.TryGetEngineSize(engine.thingIDNumber, out int afterStopInt) && afterStopInt == 225,
            "chosen engine size survives StopTargetingInt so tileChosen/CheckConfirmSettle/InitiateTakeoff keeps 225");

        Gravship launchedShip = CreateTestGravship(301, engine.thingIDNumber, new CellRect(-20, -20, 40, 40), new PlanetTile(30, 0), engine);
        MethodInfo genPostfix = AccessTools.Method(typeof(GravshipLandingPatches), "GenerateGravshipPostfix")!;
        genPostfix.Invoke(null, new object?[] { engine, launchedShip });
        Check(comp.TryGetGravshipSize(launchedShip, out int onShip) && onShip == 225, "GenerateGravship transfers 225 selection from engine to Gravship");
        Check(!comp.TryGetEngineSize(engine.thingIDNumber, out _), "engine staging entry cleared after transfer to Gravship");

        // 3. Real CheckConfirmSettle proximity confirmation dialog -> Cancel / Escape reopens with 225 preserved!
        console.StartChoosingDestination_NewTemp(launching: true);
        GameComponent_GravshipLandingSize.SetActivePickerSelection(225);
        addedWindows.Clear();
        MethodInfo stopInt2 = AccessTools.Method(typeof(TilePicker), "StopTargetingInt")!;
        stopInt2.Invoke(Find.TilePicker, null);
        // Simulate CheckConfirmSettle opening a Dialog_MessageBox whose buttonBAction calls StartChoosingDestination_NewTemp()
        Dialog_MessageBox confirmDialog = Dialog_MessageBox.CreateConfirmation(
            new TaggedString("Proximity warning"),
            () => { },
            () => console.StartChoosingDestination_NewTemp(launching: true));
        // User cancels/Escapes confirmation dialog -> buttonBAction runs
        confirmDialog.buttonBAction();
        Check(GameComponent_GravshipLandingSize.IsGravshipLaunchPickerActive(), "CheckConfirmSettle Cancel reopens active gravship picker session");
        Equal(225, GameComponent_GravshipLandingSize.ActivePickerSelectedSize, "CheckConfirmSettle Cancel preserves previously selected 225x225");

        // 4. Subsequent Cancel button or WorldInterface hidden Escape clears staged engine size
        Find.TilePicker.StopTargeting();
        Check(!comp.TryGetEngineSize(engine.thingIDNumber, out _), "canceling TilePicker after reopened confirmation clears staged engine size");

        // 5. World-view Escape (WorldInterfaceUpdate -> tilePicker.StopTargeting()) also clears staged engine size
        console.StartChoosingDestination_NewTemp(launching: true);
        GameComponent_GravshipLandingSize.SetActivePickerSelection(200);
        world.UI.tilePicker.StopTargeting();
        Check(!GameComponent_GravshipLandingSize.IsGravshipLaunchPickerActive() && !comp.TryGetEngineSize(engine.thingIDNumber, out _),
            "closing world view via Escape clears active session and staged engine size");

        GravshipLandingMapSizeMod.Settings.defaultLandingSize = 0;
    }

    private static void TestScribePersistenceAcrossSaveLoad()
    {
        GameComponent_GravshipLandingSize comp = GameComponent_GravshipLandingSize.GetCurrent()!;
        Gravship inFlight = CreateTestGravship(401, 801, new CellRect(-12, -12, 25, 25), new PlanetTile(40, 0));
        world.worldObjects.AllWorldObjects.Add(inFlight);

        Gravship staleGone = CreateTestGravship(402, 802, new CellRect(-12, -12, 25, 25), new PlanetTile(41, 0));
        comp.RecordTakeoffSelection(inFlight.Engine, 225);
        comp.TransferEngineToGravship(inFlight.Engine, inFlight);
        comp.RecordTakeoffSelection(staleGone.Engine, 200);
        comp.TransferEngineToGravship(staleGone.Engine, staleGone);

        string tempXml = Path.Combine(Path.GetTempPath(), $"gravship-size-scribe-{Guid.NewGuid():N}.xml");
        try
        {
            Scribe.saver.InitSaving(tempXml, "save");
            comp.ExposeData();
            Scribe.saver.FinalizeSaving();

            GameComponent_GravshipLandingSize loaded = new(Current.Game);
            Scribe.loader.InitLoading(tempXml);
            loaded.ExposeData();
            Scribe.loader.FinalizeLoading();

            Check(loaded.TryGetGravshipSize(inFlight, out int savedSize) && savedSize == 225,
                "in-flight gravship landing size (225) survives Scribe save/load round-trip");
            Check(!loaded.TryGetGravshipSize(staleGone, out _),
                "stale gravship IDs not present in WorldObjects are pruned on save");

            // Also verify AbortLanding re-arrival preserves size until LandingEnded clears it
            Current.Game.components.RemoveAll(c => c is GameComponent_GravshipLandingSize);
            Current.Game.components.Add(loaded);
            Current.Game.Gravship = inFlight;

            GravshipUtility.ArriveNewMap(inFlight);
            Equal(new IntVec3(225, 1, 225), lastGeneratedMapSize, "first arrival after load uses 225x225");
            inFlight.destinationTile = new PlanetTile(42, 0);
            GravshipUtility.ArriveNewMap(inFlight);
            Equal(new IntVec3(225, 1, 225), lastGeneratedMapSize, "AbortLanding crash-site re-arrival still retains 225x225");

            MethodInfo landingEndedPrefix = AccessTools.Method(typeof(GravshipLandingPatches), "LandingEndedPrefix")!;
            landingEndedPrefix.Invoke(null, null);
            Check(!loaded.TryGetGravshipSize(inFlight, out _), "LandingEnded cleans up completed flight size");
            Current.Game.Gravship = null;
        }
        finally
        {
            if (File.Exists(tempXml))
            {
                File.Delete(tempXml);
            }
        }
    }

    private static void TestMapPreviewSyncAndInvalidation()
    {
        Assembly mpAsm = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "MapPreview");
        Assembly mpModAsm = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "MapPreviewMod");

        Type msu = mpAsm.GetType("MapPreview.MapSizeUtility")!;
        MethodInfo determine = msu.GetMethod("DetermineMapSize", new[] { typeof(World), typeof(PlanetTile), typeof(MapParent) })!;
        Type wim = mpModAsm.GetType("MapPreview.WorldInterfaceManager")!;
        FieldInfo tileIdField = wim.GetField("TileId", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        Type mpApi = mpAsm.GetType("MapPreview.MapPreviewAPI")!;
        EventInfo onWorldChanged = mpApi.GetEvent("OnWorldChanged")!;
        MethodInfo refreshPreview = wim.GetMethod("RefreshPreview", BindingFlags.Static | BindingFlags.Public)!;
        // Wire OnWorldChanged -> RefreshPreview since static cctor was stripped in isolated load
        onWorldChanged.AddEventHandler(null, Delegate.CreateDelegate(typeof(Action), refreshPreview));

        PlanetTile blankSurface = new(50, 0);
        PlanetTile asteroidTile = new(23, 1);
        MapParent? asteroid = world.worldObjects.MapParentAt(asteroidTile);

        // Outside gravship picker -> stays world default 325x325
        IntVec2 outsideSize = (IntVec2)determine.Invoke(null, new object?[] { world, blankSurface, null })!;
        Equal(new IntVec2(325, 325), outsideSize, "MapPreview stays 325x325 when gravship launch picker is inactive");

        // Enter gravship launch picker
        Building_GravEngine engine = CreateDummyEngine(901, 36, 36);
        Find.TilePicker.StartTargeting_NewTemp(_ => true, _ => { }, hideFormCaravanGizmo: true, canCancel: true);
        GameComponent_GravshipLandingSize.BeginPickerSession(engine, launching: true);

        tileIdField.SetValue(null, blankSurface);
        GameComponent_GravshipLandingSize.SetActivePickerSelection(250);

        PlanetTile invalidatedTile = (PlanetTile)tileIdField.GetValue(null)!;
        Check(!invalidatedTile.Valid, "switching landing size invalidates WorldInterfaceManager.TileId (-1) to force immediate redraw & discard stale request");

        IntVec2 syncedSurface = (IntVec2)determine.Invoke(null, new object?[] { world, blankSurface, null })!;
        Equal(new IntVec2(250, 250), syncedSurface, "MapPreview DetermineMapSize returns 250x250 on blank surface during gravship picker");

        IntVec2 syncedAsteroid = (IntVec2)determine.Invoke(null, new object?[] { world, asteroidTile, asteroid })!;
        Equal(new IntVec2(250, 250), syncedAsteroid, "MapPreview DetermineMapSize respects overrideMapSize (250) on asteroid even if 200 selected");

        GameComponent_GravshipLandingSize.SetActivePickerSelection(200);
        IntVec2 syncedAsteroid200 = (IntVec2)determine.Invoke(null, new object?[] { world, asteroidTile, asteroid })!;
        Equal(new IntVec2(250, 250), syncedAsteroid200, "asteroid preview stays 250x250 when flight preset is 200x200");

        // Verify StopTargetingInt (fired when clicking Next before CheckConfirmSettle) does NOT eagerly invalidate TileId to force a 325x325 regen behind confirmation dialog
        tileIdField.SetValue(null, blankSurface);
        MethodInfo stopInt = AccessTools.Method(typeof(TilePicker), "StopTargetingInt")!;
        stopInt.Invoke(Find.TilePicker, null);
        PlanetTile tileAfterNext = (PlanetTile)tileIdField.GetValue(null)!;
        Equal(blankSurface, tileAfterNext, "StopTargetingInt on Next does not trigger an eager 325x325 preview regeneration behind CheckConfirmSettle");

        // Reopen and explicitly Cancel -> MUST invalidate TileId so normal 325x325 preview refreshes
        Find.TilePicker.StartTargeting_NewTemp(_ => true, _ => { }, hideFormCaravanGizmo: true, canCancel: true);
        GameComponent_GravshipLandingSize.BeginPickerSession(engine, launching: true);
        GameComponent_GravshipLandingSize.SetActivePickerSelection(225);
        tileIdField.SetValue(null, blankSurface);
        Find.TilePicker.StopTargeting();
        PlanetTile tileAfterCancel = (PlanetTile)tileIdField.GetValue(null)!;
        Check(!tileAfterCancel.Valid, "explicit Cancel invalidates TileId so normal world preview refreshes");
        IntVec2 afterCancel = (IntVec2)determine.Invoke(null, new object?[] { world, blankSurface, null })!;
        Equal(new IntVec2(325, 325), afterCancel, "canceling gravship picker restores normal 325x325 MapPreview");
    }

    private static void TestLandingFailureDiagnosticLog()
    {
        simulateLandingConfirmation = false;
        loggedErrors.Clear();
        Gravship ship = CreateTestGravship(501, 951, new CellRect(-10, -10, 21, 21), new PlanetTile(60, 0));
        GravshipUtility.ArriveNewMap(ship);
        Check(loggedErrors.Count == 1 && loggedErrors[0].Contains("without an active landing marker confirmation"),
            "diagnostic postfix logs explicit error if LandingAreaConfirmationInProgress is false after ArriveNewMap");
        loggedErrors.Clear();
        simulateLandingConfirmation = true;
    }

    // --- Helpers & Stubs ---

    private static Building_GravEngine CreateDummyEngine(int thingId, int hullSpanX, int hullSpanZ)
    {
        Building_GravEngine engine = (Building_GravEngine)RuntimeHelpers.GetUninitializedObject(typeof(Building_GravEngine));
        engine.thingIDNumber = thingId;
        engine.def = new ThingDef { defName = "GravEngine", label = "grav engine" };
        SetField(engine, "mapIndexOrState", (sbyte)0);
        SetField(engine, "positionInt", new IntVec3(50, 0, 50));
        HashSet<IntVec3> validSub = new();
        for (int x = 0; x < hullSpanX; x++)
        {
            validSub.Add(new IntVec3(50 + x, 0, 50));
        }

        for (int z = 0; z < hullSpanZ; z++)
        {
            validSub.Add(new IntVec3(50, 0, 50 + z));
        }

        SetField(engine, "validSubstructure", validSub);
        SetField(engine, "substructureDirty", false);
        return engine;
    }

    private static Gravship CreateTestGravship(int id, int engineId, CellRect bounds, PlanetTile destTile, Building_GravEngine? existingEngine = null)
    {
        Building_GravEngine engine = existingEngine ?? CreateDummyEngine(engineId, Math.Max(1, bounds.Width), Math.Max(1, bounds.Height));
        ConstructorInfo privCtor = typeof(Gravship).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null)!;
        Gravship ship = (Gravship)privCtor.Invoke(null);
        ship.ID = id;
        ship.def = new WorldObjectDef { defName = "Gravship", label = "gravship" };
        ship.destinationTile = destTile;
        SetField(ship, "engine", engine);
        SetField(ship, "bounds", bounds);
        return ship;
    }

    private static MapParent CreateMapParent(WorldObjectDef def, PlanetTile tile)
    {
        MapParent mp = (MapParent)RuntimeHelpers.GetUninitializedObject(def.worldObjectClass);
        mp.def = def;
        mp.ID = Find.UniqueIDsManager.GetNextWorldObjectID();
        SetField(mp, "tile", tile);
        SetField(mp, "comps", new List<WorldObjectComp>());
        return mp;
    }

    private static Site CreateTestSite(PlanetTile tile, int minSide)
    {
        Site site = (Site)RuntimeHelpers.GetUninitializedObject(typeof(Site));
        site.def = siteDef;
        site.ID = Find.UniqueIDsManager.GetNextWorldObjectID();
        SetField(site, "tile", tile);
        SetField(site, "comps", new List<WorldObjectComp>());
        SitePartDef partDef = new()
        {
            defName = $"TestPart_{minSide}",
            minMapSize = new IntVec3(minSide, 1, minSide)
        };
        SitePart part = (SitePart)RuntimeHelpers.GetUninitializedObject(typeof(SitePart));
        part.def = partDef;
        site.parts = new List<SitePart> { part };
        return site;
    }

    private static Map CreateDummyMap(PlanetTile tile, IntVec3 size)
    {
        Map map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
        map.info = new MapInfo { Size = size };
        MapParent mp = CreateMapParent(settlementDef, tile);
        map.info.parent = mp;
        return map;
    }

    private static bool GetOrGenerateMapStubPrefix(PlanetTile tile, IntVec3 size, WorldObjectDef suggestedMapParentDef, ref Map __result)
    {
        if (!interceptGenerateMap)
        {
            return true;
        }

        generateMapCallCount++;
        lastGeneratedMapSize = size;
        Map map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
        map.info = new MapInfo { Size = size };
        MapParent? mp = world.worldObjects.MapParentAt(tile);
        if (mp == null)
        {
            mp = CreateMapParent(suggestedMapParentDef ?? settlementDef, tile);
            world.worldObjects.MapParents.Add(mp);
        }

        map.info.parent = mp;
        map.mapPawns = (MapPawns)RuntimeHelpers.GetUninitializedObject(typeof(MapPawns));

        GravshipLandingMarker? marker = simulateLandingConfirmation
            ? (GravshipLandingMarker)RuntimeHelpers.GetUninitializedObject(typeof(GravshipLandingMarker))
            : null;
        Find.GravshipController.Notify_LandingAreaConfirmationStarted(marker);

        __result = map;
        return false;
    }

    private static bool WorldObjectSetTileStubPrefix(WorldObject __instance, PlanetTile value)
    {
        SetField(__instance, "tile", value);
        return false;
    }

    private static bool WorldObjectsAddStubPrefix(WorldObjectsHolder __instance, WorldObject o)
    {
        if (!__instance.AllWorldObjects.Contains(o))
        {
            __instance.AllWorldObjects.Add(o);
        }

        if (o is MapParent mp && !__instance.MapParents.Contains(mp))
        {
            __instance.MapParents.Add(mp);
        }

        return false;
    }

    private static bool AddNewHomeStubPrefix(PlanetTile tile, Faction faction, ref Settlement __result)
    {
        Settlement s = (Settlement)CreateMapParent(tile.LayerDef.SettlementWorldObjectDef, tile);
        SetField(s, "factionInt", faction);
        world.worldObjects.MapParents.Add(s);
        __result = s;
        return false;
    }

    private static bool RecordTaleStubPrefix(ref Tale __result)
    {
        __result = (Tale)RuntimeHelpers.GetUninitializedObject(typeof(Tale));
        return false;
    }

    private static readonly Event DummyEvent = (Event)RuntimeHelpers.GetUninitializedObject(typeof(Event));

    private static bool EventCurrentStubPrefix(ref Event __result)
    {
        __result = DummyEvent;
        return false;
    }

    private static bool MouseTileInvalidPrefix(ref PlanetTile __result)
    {
        __result = PlanetTile.Invalid;
        return false;
    }

    private static bool ExecuteWhenFinishedStubPrefix() => false;
    private static bool CameraJumpStubPrefix() => false;
    private static bool NoOpPrefix() => false;

    private static bool ButtonTextStubPrefix(string label, ref bool __result)
    {
        drawnButtons.Add(label);
        if (buttonToClick != null && label.Contains(buttonToClick))
        {
            buttonToClick = null;
            __result = true;
        }
        else
        {
            __result = false;
        }

        return false;
    }

    private static bool LabelStubPrefix(string label)
    {
        drawnLabels.Add(label);
        return false;
    }

    private static bool PlainTextResolvePrefix(TaggedString taggedStr, ref string __result)
    {
        __result = taggedStr.RawText;
        return false;
    }

    private static bool WindowStackAddStubPrefix(Window window)
    {
        addedWindows.Add(window);
        return false;
    }

    private static bool TranslateSimpleStubPrefix(string key, ref TaggedString __result)
    {
        __result = new TaggedString(key);
        return false;
    }

    private static bool FontGetterStub(ref GameFont __result)
    {
        __result = GameFont.Small;
        return false;
    }

    private static bool AnchorGetterStub(ref TextAnchor __result)
    {
        __result = TextAnchor.UpperLeft;
        return false;
    }

    private static bool CalcSizeStubPrefix(string text, ref Vector2 __result)
    {
        __result = new Vector2((text?.Length ?? 0) * 7f, 20f);
        return false;
    }

    private static bool MousePosZeroPrefix(ref Vector2 __result)
    {
        __result = Vector2.zero;
        return false;
    }

    private static bool EventTypeRepaintPrefix(ref EventType __result)
    {
        __result = EventType.Repaint;
        return false;
    }

    private static bool MouseIsOverStubPrefix(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool KeyDownFalsePrefix(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool LogWarningPrefix(string text)
    {
        loggedWarnings.Add(text);
        return false;
    }

    private static bool LogErrorPrefix(string text)
    {
        loggedErrors.Add(text);
        return false;
    }

    private static void SetField(object target, string fieldName, object? value)
    {
        Type? t = target.GetType();
        while (t != null)
        {
            FieldInfo? f = t.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (f != null)
            {
                f.SetValue(target, value);
                return;
            }

            t = t.BaseType;
        }

        throw new MissingFieldException(target.GetType().FullName, fieldName);
    }

    private static void SetStaticFieldOrProp(Type type, string name, object? value)
    {
        FieldInfo? f = type.GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        if (f != null)
        {
            f.SetValue(null, value);
            return;
        }

        FieldInfo? backing = type.GetField($"<{name}>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        if (backing != null)
        {
            backing.SetValue(null, value);
            return;
        }

        PropertyInfo? p = type.GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        p?.SetValue(null, value);
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Check failed: {description}");
        }

        checks++;
    }

    private static void Equal<T>(T expected, T actual, string description)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Check failed: {description} (expected={expected}, actual={actual})");
        }

        checks++;
    }
}
