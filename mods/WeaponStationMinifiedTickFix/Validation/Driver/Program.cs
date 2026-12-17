using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;
using WeaponStation;

internal static class Program
{
    private const string Owner = "whitegiver.weaponstation.minifiedtickfix";

    // Usage: Driver.dll <fix.dll | --red> [CombatExtended.dll WeaponStation_CE.dll]
    private static void Main(string[] args)
    {
        // 1.7 uses UnityStubs for upstream assemblies built against the Unity API.
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
            e.Name.StartsWith("UnityEngine", StringComparison.Ordinal) ? Assembly.Load("UnityStubs") : null;
        Run(args);
    }

    private static void Run(string[] args)
    {
        Current.Game = Blank<Game>();
        Current.Game.currentMapIndex = -1;
        Current.Game.tickManager = Blank<TickManager>();
        Current.Game.InitData = Blank<GameInitData>();
        Current.Game.InitData.playerFaction = Blank<Faction>();
        DefDatabase<DesignationDef>.Add(new DesignationDef { defName = "VortexWS_InstallWeaponDesignation" });
        DefDatabase<DesignationDef>.Add(new DesignationDef { defName = "VortexWS_UninstallWeaponDesignation" });
        var map = Blank<Map>();
        map.cellIndices = Blank<CellIndices>();
        map.designationManager = new DesignationManager(map);
        AccessTools.Field(typeof(Game), "maps").SetValue(Current.Game, new List<Map> { map });

        List<Type> stations = [typeof(Building_WeaponStation)];
        if (args.Length == 3)
        {
            Assembly.LoadFrom(args[1]);
            stations.Add(Assembly.LoadFrom(args[2]).GetType("WeaponStation_CE.Building_WeaponStationCE", true)!);
        }

        var installedPower = new Dictionary<Type, float>();
        foreach (Type type in stations)
        {
            var cold = Create(type, initialized: false);
            try
            {
                cold.Crate.DoTick();
                throw new Exception("Expected the unpatched battery exception.");
            }
            catch (NullReferenceException e) when (
                e.TargetSite?.DeclaringType == typeof(CompInternalBattery) &&
                e.TargetSite.Name == "CompTick" && e.StackTrace!.Contains("Verse.ThingOwner.DoTick()") &&
                e.StackTrace.Contains($"{type.FullName}.Tick()"))
            {
                Console.WriteLine($"PASS RED {type.Name}: MinifiedThing → ThingOwner → {type.Name}.Tick → CompInternalBattery.CompTick NRE");
            }

            var warm = Create(type, initialized: true);
            warm.Crate.DoTick();
            Check(Power(warm.Battery) < 100, $"RED {type.Name}: packed battery drains before reload");
            AccessTools.FieldRefAccess<Thing>(type, "_pendingWeapon")(warm.Station) = new ThingWithComps();
            try
            {
                warm.Crate.DoTick();
                throw new Exception("Expected the unpatched designation exception.");
            }
            catch (NullReferenceException e) when (e.TargetSite?.DeclaringType == type && e.TargetSite.Name == "Tick")
            {
                Console.WriteLine($"PASS RED {type.Name}: pending weapon triggers station Tick NRE even with initialized battery");
            }

            Install(cold.Crate, cold.Station, cold.Battery);
            cold.Station.DoTick();
            installedPower[type] = Power(cold.Battery);
            Check(cold.Station.Spawned && cold.Battery.BatteryRunning && installedPower[type] < 100,
                $"baseline {type.Name}: installed station consumes power");
        }
        if (args[0] == "--red") return;

        Assembly fix = Assembly.LoadFrom(args[0]);
        Check(!fix.GetReferencedAssemblies().Any(a => a.Name is "WeaponStation" or "WeaponStation_CE" or "CombatExtended"),
            "no upstream assembly references");
        Type startup = fix.GetTypes().Single(t => t.IsDefined(typeof(StaticConstructorOnStartup), false));
        RuntimeHelpers.RunClassConstructor(startup.TypeHandle);
        var patched = new Harmony(Owner).GetPatchedMethods().ToHashSet();
        Check(patched.SetEquals(stations.Select(t => AccessTools.DeclaredMethod(t, "Tick", Type.EmptyTypes))),
            $"GREEN exactly {stations.Count} station override(s) patched");

        foreach (Type type in stations)
        {
            var cold = Create(type, initialized: false);
            var warm = Create(type, initialized: true);
            var pending = new ThingWithComps();
            AccessTools.FieldRefAccess<Thing>(type, "_pendingWeapon")(warm.Station) = pending;
            for (int i = 0; i < 30; i++)
            {
                cold.Crate.DoTick();
                warm.Crate.DoTick();
            }
            Check(cold.Crate.InnerThing == cold.Station && Power(cold.Battery) == 100,
                $"GREEN {type.Name}: 30 packed ticks after reload, no exception");
            Check(Power(warm.Battery) == 100 && !warm.Battery.BatteryRunning &&
                ((IWeaponStation)warm.Station).PendingWeapon == pending,
                $"GREEN {type.Name}: 30 packed ticks before reload, no drain or pending weapon change");

            Install(cold.Crate, cold.Station, cold.Battery);
            cold.Station.DoTick();
            Check(cold.Station.Spawned && cold.Battery.BatteryRunning && Power(cold.Battery) == installedPower[type],
                $"GREEN {type.Name}: reinstalled station runs the original battery tick ({Power(cold.Battery)} Wd)");
        }
    }

    private static void Install(MinifiedThing crate, Building_Turret station, CompInternalBattery battery)
    {
        crate.InnerThing = null;
        AccessTools.Field(typeof(Thing), "mapIndexOrState").SetValue(station, (sbyte)0);
        battery.PostSpawnSetup(false);
    }

    private static (MinifiedThing Crate, Building_Turret Station, CompInternalBattery Battery) Create(Type type, bool initialized)
    {
        var station = (Building_Turret)Activator.CreateInstance(type)!;
        var gun = new ThingWithComps { def = new ThingDef { defName = "FixtureGun" } };
        station.def = new ThingDef
        {
            defName = "FixtureStation", tickerType = TickerType.Normal,
            building = new BuildingProperties { turretGunDef = gun.def }
        };
        station.thingIDNumber = 1;
        // Instance field refs avoid eagerly initializing turret materials in a headless process.
        AccessTools.FieldRefAccess<Thing>(type, station is Building_TurretGun ? "gun" : "gunInt")(station) = gun;
        var power = new CompPowerTrader { parent = station, props = new CompProperties_Power() };
        var battery = new CompInternalBattery { parent = station, props = new CompProperties_InternalBattery() };
        AccessTools.FieldRefAccess<CompPowerTrader>(type, "powerComp")(station) = power;
        AccessTools.Field(type, "comps").SetValue(station, new List<ThingComp> { battery, power });
        AccessTools.Field(typeof(CompInternalBattery), "_storedPower").SetValue(battery, 100f);
        if (initialized) battery.PostSpawnSetup(false);
        var crate = new MinifiedThing
        {
            def = new ThingDef { defName = "FixtureCrate", tickerType = TickerType.Normal },
            InnerThing = station
        };
        AccessTools.Field(typeof(Thing), "mapIndexOrState").SetValue(crate, (sbyte)0);
        if (!crate.Spawned || station.Spawned || crate.InnerThing != station) throw new Exception("Invalid packed fixture.");
        return (crate, station, battery);
    }

    private static float Power(CompInternalBattery battery) =>
        (float)AccessTools.Field(typeof(CompInternalBattery), "_storedPower").GetValue(battery)!;

    private static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }
}
