using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

/// <summary>
/// Builds a minimal but real RimWorld object graph around the audited ASEL code. Only world state
/// that the audited paths actually touch is stubbed; every game method they call is the real one,
/// except for the sandbox patches in Sandbox.cs (graphics, raycasts, damage application).
/// </summary>
internal static class Harness
{
    internal static Assembly Asel = null!;
    internal static Game Game = null!;
    internal static Map MapA = null!;
    internal static Map MapB = null!;
    internal static Faction Player = null!;
    internal static Faction Hostile = null!;
    internal static Selector Selector = null!;

    internal static int FrameCount;
    internal static int NextId = 1000;

    private static readonly Dictionary<string, Type> TypeCache = new();

    internal static void Bind(Assembly asel)
    {
        Asel = asel;
        ConfigureGame();
        ConfigureFactions();
        ConfigureStatistics();
        ConfigureDefs();
        Selector = new Selector();
    }

    // ---------------------------------------------------------------- world

    private static void ConfigureGame()
    {
        Game = (Game)RuntimeHelpers.GetUninitializedObject(typeof(Game));
        SetField(typeof(Game), "maps", Game, new List<Map>());
        SetField(typeof(Game), "components", Game, new List<GameComponent>());
        SetField(typeof(Game), "tickManager", Game, new TickManager());
        SetField(typeof(Game), "uniqueIDsManager", Game, new UniqueIDsManager());

        World world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
        FactionManager factions = (FactionManager)RuntimeHelpers.GetUninitializedObject(typeof(FactionManager));
        SetField(typeof(FactionManager), "allFactions", factions, new List<Faction>());
        SetField(typeof(World), "factionManager", world, factions);
        SetField(typeof(Game), "worldInt", Game, world);

        Current.Game = Game;
        Current.ProgramState = ProgramState.Playing;

        MapA = NewMap(1);
        MapB = NewMap(2);
        Game.Maps.Add(MapA);
        Game.Maps.Add(MapB);
        Game.currentMapIndex = 0;

        GameComponent asel = (GameComponent)Activator.CreateInstance(AselType("ASEL.ASELComponent"), Game)!;
        Game.components.Add(asel);
    }

    private static void ConfigureFactions()
    {
        Player = NewFaction("QA_Player", isPlayer: true, loadId: 1);
        Hostile = NewFaction("QA_Hostile", isPlayer: false, loadId: 2);

        FactionManager factions = Find.FactionManager;
        SetField(typeof(FactionManager), "ofPlayer", factions, Player);
        factions.AllFactionsListForReading.Add(Player);
        factions.AllFactionsListForReading.Add(Hostile);
    }

    private static Faction NewFaction(string defName, bool isPlayer, int loadId)
    {
        Faction faction = new()
        {
            def = new FactionDef { defName = defName, isPlayer = isPlayer },
            loadID = loadId,
            Name = defName,
        };
        return faction;
    }

    private static void ConfigureStatistics()
    {
        SetMiscStat("ForgeHeatCapacity", NewStat("QA_ForgeHeatCapacity", 100f));
        SetMiscStat("ForgeCoolingRate", NewStat("QA_ForgeCoolingRate", 5f));
        SetMiscStat("ForgeCoolingEfficiency", NewStat("QA_ForgeCoolingEfficiency", 0.07f));
        SetMiscStat("MNLightCapacity", NewStat("QA_MNLightCapacity", 500f));
        SetMiscStat("LightDecayAmount", NewStat("QA_LightDecayAmount", 8f));
        SetMiscStat("LightCollectionAmount", NewStat("QA_LightCollectionAmount", 3f));
    }

    private static void ConfigureDefs()
    {
        // Bandwidth cost used by P2.
        StatDef bandwidth = NewStat("QA_BandwidthCost", 3f);
        SetStatic(typeof(StatDefOf), "BandwidthCost", bandwidth);

        // Damage def used by P6's EMP hit.
        SetStatic(typeof(DamageDefOf), "EMP", new DamageDef { defName = "QA_EMP" });
        SetStatic(typeof(StatDefOf), "MaxHitPoints", NewStat("QA_MaxHitPoints", 100f));

        // UnitaryCohesion gene def used by P4.
        SetStatic(AselType("ASEL.MNGeneDefOf"), "UnitaryCohesion", new GeneDef { defName = "QA_UnitaryCohesion" });

        // Consanguinity relation def for DefDatabase lookups inside P4.
        PawnRelationDef relation = new()
        {
            defName = "Consanguinity",
            workerClass = typeof(PawnRelationWorker),
            reflexive = true,
            implied = false,
        };
        SeedDefDatabase(relation);
    }

    internal static StatDef NewStat(string defName, float value, bool cacheable = false)
    {
        StatDef stat = new()
        {
            defName = defName,
            defaultBaseValue = value,
            immutable = false,
            cacheable = cacheable,
            supressDisabledError = true,
            minValue = -9999999f,
            maxValue = 9999999f,
        };
        stat.Worker.SetCacheability(false);
        return stat;
    }

    private static void SetMiscStat(string fieldName, StatDef stat)
    {
        SetStatic(AselType("ASEL.MNMiscDefOf"), fieldName, stat);
    }

    private static void SeedDefDatabase(PawnRelationDef def)
    {
        Type database = typeof(DefDatabase<>).MakeGenericType(typeof(PawnRelationDef));
        FieldInfo byName = database.GetField("defsByName", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingFieldException(database.FullName, "defsByName");
        IDictionary dictionary = (IDictionary)byName.GetValue(null)!;
        dictionary[def.defName] = def;
    }

    // ---------------------------------------------------------------- maps & things

    internal static Map NewMap(int uniqueId)
    {
        Map map = new()
        {
            uniqueID = uniqueId,
            listerThings = new ListerThings(ListerThingsUse.Global),
            listerBuildings = new ListerBuildings(),
            components = new List<MapComponent>(),
        };
        map.mapPawns = new MapPawns(map);
        map.passingShipManager = new PassingShipManager(map);
        return map;
    }

    internal static void SetThingsInGroup(Map map, ThingRequestGroup group, List<Thing> things)
    {
        object? boxed = map.listerThings;
        FieldInfo arrayField = AccessTools.Field(typeof(ListerThings), "listsByGroup")
            ?? throw new MissingFieldException(typeof(ListerThings).FullName, "listsByGroup");
        List<Thing>[] lists = (List<Thing>[])arrayField.GetValue(boxed)!;
        int index = (int)group;
        if (index < 0 || index >= lists.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(group), "group index " + index + " outside lister array");
        }

        lists[index] = things;
    }

    internal static void Place(Thing thing, Map map, IntVec3 position)
    {
        SetField(typeof(Thing), "positionInt", thing, position);
        List<Map> maps = Current.Game?.Maps ?? Game.Maps;
        int index = maps.IndexOf(map);
        if (index < 0)
        {
            throw new InvalidOperationException("map not registered in Game.Maps");
        }

        SetField(typeof(Thing), "mapIndexOrState", thing, (sbyte)index);
    }

    internal static void Despawn(Thing thing)
    {
        SetField(typeof(Thing), "mapIndexOrState", thing, (sbyte)(-1));
    }

    internal static void Discard(Thing thing)
    {
        SetField(typeof(Thing), "mapIndexOrState", thing, (sbyte)(-3));
    }

    /// <summary>Builds a fresh, empty Game (new maps, tick manager, world/faction manager).</summary>
    internal static Game NewGame(Faction? playerFaction, int mapCount = 1)
    {
        Game game = (Game)RuntimeHelpers.GetUninitializedObject(typeof(Game));
        SetField(typeof(Game), "maps", game, new List<Map>());
        SetField(typeof(Game), "components", game, new List<GameComponent>());
        SetField(typeof(Game), "tickManager", game, new TickManager());
        SetField(typeof(Game), "uniqueIDsManager", game, new UniqueIDsManager());

        World world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
        FactionManager factions = (FactionManager)RuntimeHelpers.GetUninitializedObject(typeof(FactionManager));
        SetField(typeof(FactionManager), "allFactions", factions, new List<Faction>());
        SetField(typeof(World), "factionManager", world, factions);
        SetField(typeof(Game), "worldInt", game, world);

        if (playerFaction != null)
        {
            SetField(typeof(FactionManager), "ofPlayer", factions, playerFaction);
            factions.AllFactionsListForReading.Add(playerFaction);
        }

        for (int i = 0; i < mapCount; i++)
        {
            game.Maps.Add(NewMap(100 + i));
        }

        game.currentMapIndex = 0;
        return game;
    }

    internal static void AddFaction(Thing thing, Faction? faction)
    {
        SetField(typeof(Thing), "factionInt", thing, faction);
    }

    internal static ThingDef NewThingDef(string defName, Type thingClass)
    {
        return new ThingDef
        {
            defName = defName,
            thingClass = thingClass,
            description = string.Empty,
            statBases = new List<StatModifier>(),
            comps = new List<CompProperties>(),
        };
    }

    internal static ThingWithComps NewCompsThing(ThingDef def, params ThingComp[] comps)
    {
        return NewCompsThing(typeof(ThingWithComps), def, comps);
    }

    internal static ThingWithComps NewCompsThing(Type runtimeType, ThingDef def, params ThingComp[] comps)
    {
        ThingWithComps thing = (ThingWithComps)RuntimeHelpers.GetUninitializedObject(runtimeType);
        SetField(typeof(Thing), "def", thing, def);
        SetField(typeof(Thing), "thingIDNumber", thing, NextId++);
        SetField(typeof(ThingWithComps), "comps", thing, new List<ThingComp>(comps));
        foreach (ThingComp comp in comps)
        {
            comp.parent = thing;
        }

        return thing;
    }

    internal static Pawn NewPawn(Faction? faction, bool spawn = false, Map? map = null, IntVec3 position = default)
    {
        ThingDef def = NewThingDef("QA_Pawn", typeof(Pawn));
        def.category = ThingCategory.Pawn;
        def.race = new RaceProperties { intelligence = Intelligence.Humanlike };

        Pawn pawn = new()
        {
            def = def,
            thingIDNumber = NextId++,
        };

        AddFaction(pawn, faction);
        pawn.relations = new Pawn_RelationsTracker(pawn);
        pawn.stances = new Pawn_StanceTracker(pawn);
        pawn.genes = new Pawn_GeneTracker(pawn);
        pawn.health = new Pawn_HealthTracker(pawn);

        if (spawn && map != null)
        {
            Place(pawn, map, position);
        }

        return pawn;
    }

    internal static void AddGene(Pawn pawn, GeneDef def, bool active)
    {
        Gene gene = (Gene)RuntimeHelpers.GetUninitializedObject(AselType("ASEL.Gene_UnitaryCohesion"));
        gene.def = def;
        gene.pawn = pawn;
        if (!active)
        {
            gene.overriddenByGene = new Gene { def = def, pawn = pawn };
        }

        pawn.genes!.Endogenes.Add(gene);
    }

    internal static PawnRelationDef Consanguinity =>
        DefDatabase<PawnRelationDef>.GetNamed("Consanguinity", true);

    // ---------------------------------------------------------------- ASEL fixtures

    internal static Type AselType(string name)
    {
        if (TypeCache.TryGetValue(name, out Type? cached))
        {
            return cached;
        }

        Type type = Asel.GetType(name, throwOnError: false)
            ?? throw new InvalidOperationException("ASEL type missing: " + name);
        TypeCache[name] = type;
        return type;
    }

    internal static object NewAsel(string name) => RuntimeHelpers.GetUninitializedObject(AselType(name));

    internal static object NewAsel(string name, params (string Field, object? Value)[] fields)
    {
        object instance = NewAsel(name);
        foreach ((string field, object? value) in fields)
        {
            SetField(instance.GetType(), field, instance, value);
        }

        return instance;
    }

    internal static ThingComp NewComp(string typeName, ThingWithComps parent)
    {
        ThingComp comp = (ThingComp)NewAsel(typeName);
        comp.parent = parent;
        return comp;
    }

    // ---------------------------------------------------------------- reflection helpers

    internal static void SetStatic(Type type, string field, object? value)
    {
        FieldInfo info = AccessTools.Field(type, field) ?? throw new MissingFieldException(type.FullName, field);
        info.SetValue(null, value);
    }

    internal static object? GetStatic(Type type, string field)
    {
        FieldInfo info = AccessTools.Field(type, field) ?? throw new MissingFieldException(type.FullName, field);
        return info.GetValue(null);
    }

    internal static object? GetField(object? target, string field)
    {
        if (target == null)
        {
            return null;
        }

        FieldInfo info = AccessTools.Field(target.GetType(), field)
            ?? throw new MissingFieldException(target.GetType().FullName, field);
        return info.GetValue(target);
    }

    internal static void SetField(object target, string field, object? value) =>
        SetField(target.GetType(), field, target, value);

    internal static void SetField(Type owner, string field, object target, object? value)
    {
        FieldInfo info = AccessTools.Field(owner, field) ?? throw new MissingFieldException(owner.FullName, field);
        info.SetValue(target, value);
    }

    internal static object? Invoke(object target, string method, params object?[] args)
    {
        MethodInfo info = AccessTools.Method(target.GetType(), method, ArgTypes(args))
            ?? AccessTools.Method(target.GetType(), method)
            ?? throw new MissingMethodException(target.GetType().FullName, method);
        return info.Invoke(target, args);
    }

    internal static object? InvokeStatic(Type type, string method, params object?[] args)
    {
        MethodInfo info = AccessTools.Method(type, method, ArgTypes(args))
            ?? AccessTools.Method(type, method)
            ?? throw new MissingMethodException(type.FullName, method);
        return info.Invoke(null, args);
    }

    internal static MethodInfo StaticMethod(Type type, string name, params Type[] parameters) =>
        AccessTools.Method(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);

    internal static MethodInfo InstanceMethod(Type type, string name, params Type[] parameters) =>
        AccessTools.Method(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);

    internal static PropertyInfo Property(Type type, string name) =>
        AccessTools.DeclaredProperty(type, name) ?? throw new MissingMemberException(type.FullName, name);

    internal static Type[] ArgTypes(object?[] args) => Array.ConvertAll(args, arg => arg?.GetType() ?? typeof(object));

    internal static void AdvanceTicks(int delta)
    {
        Game.tickManager.DebugSetTicksGame(Game.tickManager.TicksGame + delta);
    }

    internal static object? GetComp(Thing thing, Type compType)
    {
        if (thing is not ThingWithComps withComps)
        {
            return null;
        }

        List<ThingComp> comps = withComps.AllComps;
        for (int i = 0; i < comps.Count; i++)
        {
            ThingComp comp = comps[i];
            if (comp != null && compType.IsInstanceOfType(comp))
            {
                return comp;
            }
        }

        return null;
    }
}
