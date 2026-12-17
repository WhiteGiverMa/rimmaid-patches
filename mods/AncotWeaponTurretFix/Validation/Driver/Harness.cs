using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using RimWorld;
using Verse;

/// <summary>
/// Builds a real RimWorld object graph (ThingDef/ThingWithComps/CompEquippable/Verb/turret)
/// wired to the real Ancot Library comps. Only the minimum world state needed by the audited
/// code paths is stubbed.
/// </summary>
internal static class Harness
{
    internal static Assembly Ancot = null!;
    internal static Assembly WeaponStationAssembly = null!;

    internal static Type WeaponChargeType = null!;
    internal static Type WeaponChargePropsType = null!;
    internal static Type VerbSwitchType = null!;
    internal static Type VerbSwitchPropsType = null!;
    internal static Type EnergyPassiveType = null!;
    internal static Type EnergyPassivePropsType = null!;
    internal static Type SustainedShootType = null!;
    internal static Type SustainedShootPropsType = null!;
    internal static Type SustainedShootVerbType = null!;
    internal static Type EquipmentUtilityType = null!;
    internal static Type WeaponStationBuildingType = null!;

    private static int nextId = 5000;

    internal static void Bind(Assembly ancot, Assembly weaponStation)
    {
        Ancot = ancot;
        WeaponStationAssembly = weaponStation;

        WeaponChargeType = RequireType(ancot, "AncotLibrary.CompWeaponCharge");
        WeaponChargePropsType = RequireType(ancot, "AncotLibrary.CompProperties_WeaponCharge");
        VerbSwitchType = RequireType(ancot, "AncotLibrary.CompRangeWeaponVerbSwitch");
        VerbSwitchPropsType = RequireType(ancot, "AncotLibrary.CompProperties_RangeWeaponVerbSwitch");
        EnergyPassiveType = RequireType(ancot, "AncotLibrary.CompRangeWeaponVerbSwitch_EnergyPassive");
        EnergyPassivePropsType = RequireType(ancot, "AncotLibrary.CompProperties_RangeWeaponVerbSwitch_EnergyPassive");
        SustainedShootType = RequireType(ancot, "AncotLibrary.CompSustainedShoot");
        SustainedShootPropsType = RequireType(ancot, "AncotLibrary.CompProperties_SustainedShoot");
        SustainedShootVerbType = RequireType(ancot, "AncotLibrary.Verb_ShootSustained");
        EquipmentUtilityType = RequireType(ancot, "AncotLibrary.EquipmentUtility");
        WeaponStationBuildingType = RequireType(weaponStation, "WeaponStation.Building_WeaponStation");

        ConfigureGame();
        ConfigureDesignationDefs();
        ConfigureChargeStats();
    }

    private static Type RequireType(Assembly assembly, string name) =>
        assembly.GetType(name, throwOnError: false) ?? throw new InvalidOperationException("Missing type " + name + " in " + assembly.GetName().Name);

    private static void ConfigureGame()
    {
        Game game = (Game)RuntimeHelpers.GetUninitializedObject(typeof(Game));
        SetField(typeof(Game), "maps", game, new List<Map>());
        game.tickManager = new TickManager();
        Current.Game = game;
        Current.ProgramState = ProgramState.Playing;
    }

    /// <summary>
    /// Weapon Station's static fields resolve two designation defs while the type is initialized,
    /// so seed the def database before the first Building_WeaponStation is constructed.
    /// </summary>
    private static void ConfigureDesignationDefs()
    {
        Type database = typeof(DefDatabase<>).MakeGenericType(typeof(DesignationDef));
        FieldInfo byName = database.GetField("defsByName", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingFieldException(database.FullName, "defsByName");
        IDictionary dictionary = (IDictionary)byName.GetValue(null)!;

        foreach (string name in new[] { "VortexWS_InstallWeaponDesignation", "VortexWS_UninstallWeaponDesignation" })
        {
            dictionary[name] = new DesignationDef { defName = name };
        }
    }

    /// <summary>
    /// Ancot's charge comps read three StatDefs. Use immutable stats so StatWorker never touches
    /// Find.TickManager and the values are deterministic.
    /// </summary>
    private static void ConfigureChargeStats()
    {
        SetDefOfStat("Ancot_WeaponMaxCharge", NewStat("QA_AncotWeaponMaxCharge", 12f));
        SetDefOfStat("Ancot_WeaponChargeTick", NewStat("QA_AncotWeaponChargeTick", 1f));
        SetDefOfStat("Ancot_EnergyWeaponResetTime", NewStat("QA_AncotEnergyWeaponResetTime", 120f));
    }

    private static StatDef NewStat(string defName, float value)
    {
        StatDef stat = new()
        {
            defName = defName,
            defaultBaseValue = value,
            immutable = true,
            supressDisabledError = true,
        };
        stat.Worker.SetCacheability(immutable: true);
        return stat;
    }

    private static void SetDefOfStat(string fieldName, StatDef stat)
    {
        Type defOf = Ancot.GetType("AncotLibrary.AncotDefOf", throwOnError: false)
            ?? throw new InvalidOperationException("Missing AncotLibrary.AncotDefOf");
        FieldInfo field = defOf.GetField(fieldName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingFieldException(defOf.FullName, fieldName);
        field.SetValue(null, stat);
    }

    // ---------------------------------------------------------------- object graph

    internal sealed class Mount
    {
        internal ThingWithComps Weapon = null!;
        internal ThingDef WeaponDef = null!;
        internal CompEquippable Equippable = null!;
        internal Verb Verb = null!;
        internal Action Callback = null!;
        internal int BurstCompleteCount;
        internal ThingComp? Charge;
        internal ThingComp? Switch;
        internal ThingComp? Passive;
        internal ThingComp? Sustained;
        internal Building_TurretGun? Building;

        internal void OnBurstComplete() => BurstCompleteCount++;
    }

    /// <summary>
    /// Minimal verb whose TryCastShot can run a callback and report success, so the real
    /// Verse.Verb.TryCastNextBurstShot burst tail can be exercised offline.
    /// </summary>
    internal sealed class ProbeVerb : Verb
    {
        internal Action? CastShot;

        protected override bool TryCastShot()
        {
            CastShot?.Invoke();
            return true;
        }

        internal void RunBurst() => TryCastNextBurstShot();
    }

    internal static Mount CreateProbeMount(string name, bool charge = true)
    {
        Mount mount = CreateMount(name, typeof(ProbeVerb), charge: charge);
        mount.Verb.verbProps.muzzleFlashScale = 0f;
        return mount;
    }

    internal static Mount CreateMount(
        string name,
        Type verbClass,
        bool charge = false,
        bool verbSwitch = false,
        bool energyPassive = false,
        bool sustained = false,
        bool aiSwitch = false,
        bool resetVerbOnEmpty = false,
        bool autoRecharge = false)
    {
        List<CompProperties> comps = new()
        {
            new CompProperties { compClass = typeof(CompEquippable) },
        };

        if (charge)
        {
            comps.Add(NewChargeProps(aiSwitch, resetVerbOnEmpty, autoRecharge));
        }

        if (verbSwitch)
        {
            comps.Add(NewVerbSwitchProps());
        }

        if (energyPassive)
        {
            comps.Add(NewEnergyPassiveProps());
        }

        if (sustained)
        {
            comps.Add(NewSustainedShootProps());
        }

        ThingDef def = new()
        {
            defName = name,
            thingClass = typeof(ThingWithComps),
            description = string.Empty,
            equipmentType = EquipmentType.Primary,
            comps = comps,
            tools = new List<Tool>(),
        };
        SetField(typeof(ThingDef), "verbs", def, new List<VerbProperties>
        {
            new() { verbClass = verbClass, isPrimary = true, label = name + "_primary" },
        });

        ThingWithComps weapon = new() { def = def, thingIDNumber = NextId() };
        weapon.InitializeComps();

        CompEquippable equippable = weapon.GetComp<CompEquippable>()
            ?? throw new InvalidOperationException("CompEquippable was not created for " + name);

        Mount mount = new()
        {
            Weapon = weapon,
            WeaponDef = def,
            Equippable = equippable,
        };
        mount.Callback = mount.OnBurstComplete;
        mount.Verb = equippable.PrimaryVerb ?? throw new InvalidOperationException("No primary verb for " + name);
        mount.Charge = FindComp(weapon, WeaponChargeType);
        mount.Switch = FindComp(weapon, VerbSwitchType);
        mount.Passive = FindComp(weapon, EnergyPassiveType);
        mount.Sustained = FindComp(weapon, SustainedShootType);
        return mount;
    }

    private static CompProperties NewChargeProps(bool aiSwitch, bool resetVerbOnEmpty, bool autoRecharge)
    {
        CompProperties props = (CompProperties)Activator.CreateInstance(WeaponChargePropsType)!;
        SetField(props, "ai_SwitchSecondVerbOnlyIfChargeNotEmpty", aiSwitch);
        SetField(props, "resetVerbOnEmpty", resetVerbOnEmpty);
        SetField(props, "autoRecharge", autoRecharge);
        SetField(props, "resetAfterEmpty", true);
        SetField(props, "chargePerUse", 1);
        SetField(props, "chargeOnResetRatio", 1f);
        return props;
    }

    private static CompProperties NewVerbSwitchProps()
    {
        CompProperties props = (CompProperties)Activator.CreateInstance(VerbSwitchPropsType)!;
        SetField(props, "verbProps", new VerbProperties { label = "secondary", burstShotCount = 5, range = 33f, warmupTime = 0.5f });
        return props;
    }

    private static CompProperties NewEnergyPassiveProps()
    {
        CompProperties props = (CompProperties)Activator.CreateInstance(EnergyPassivePropsType)!;
        SetField(props, "verbProps", new VerbProperties { label = "passive", burstShotCount = 2, range = 21f });
        return props;
    }

    private static CompProperties NewSustainedShootProps() =>
        (CompProperties)Activator.CreateInstance(SustainedShootPropsType)!;

    internal static ThingComp? FindComp(ThingWithComps thing, Type type)    {
        foreach (ThingComp comp in thing.AllComps)
        {
            if (type.IsInstanceOfType(comp))
            {
                return comp;
            }
        }

        return null;
    }

    internal static void MountOn(Mount mount, Thing caster)
    {
        foreach (Verb verb in mount.Equippable.AllVerbs)
        {
            verb.caster = caster;
            verb.castCompleteCallback = mount.Callback;
        }

        mount.Verb = mount.Equippable.PrimaryVerb;
        mount.Building = caster as Building_TurretGun;
    }

    internal static Building_TurretGun NewTurret(Mount mount)
    {
        ThingDef def = new()
        {
            defName = "QA_Turret",
            thingClass = typeof(Building_TurretGun),
            building = new BuildingProperties { turretGunDef = mount.WeaponDef },
        };

        Building_TurretGun turret = new() { def = def, thingIDNumber = NextId() };
        MountOn(mount, turret);
        turret.gun = mount.Weapon;
        return turret;
    }

    internal static Building_TurretGun NewWeaponStation(Mount mount)
    {
        Building_TurretGun station = (Building_TurretGun)Activator.CreateInstance(WeaponStationBuildingType)!;
        station.def = new ThingDef
        {
            defName = "QA_WeaponStation",
            thingClass = WeaponStationBuildingType,
            building = new BuildingProperties { turretGunDef = mount.WeaponDef },
        };
        station.thingIDNumber = NextId();
        MountOn(mount, station);
        station.gun = mount.Weapon;
        return station;
    }

    internal static Pawn NewPawn(Faction? faction)
    {
        Pawn pawn = new()
        {
            def = new ThingDef { defName = "QA_Pawn", race = new RaceProperties { intelligence = Intelligence.Humanlike } },
            thingIDNumber = NextId(),
        };

        if (faction != null)
        {
            SetField(typeof(Thing), "factionInt", pawn, faction);
        }

        pawn.stances = new Pawn_StanceTracker(pawn);
        return pawn;
    }

    internal static Faction NewFaction(string defName, bool isPlayer) =>
        new() { def = new FactionDef { defName = defName, isPlayer = isPlayer }, loadID = NextId() };

    /// <summary>Makes parent.ParentHolder a Pawn_EquipmentTracker without running a real equip flow.</summary>
    internal static void SetPawnEquipmentHolder(Mount mount, Pawn pawn)
    {
        Pawn_EquipmentTracker tracker = new(pawn);
        mount.Weapon.holdingOwner = new ThingOwner<Thing>(tracker);
    }

    // ---------------------------------------------------------------- world state helpers

    internal static void MarkSpawned(Thing thing)
    {
        if (Find.Maps.Count == 0)
        {
            Find.Maps.Add(null!);
        }

        SetField(typeof(Thing), "mapIndexOrState", thing, (sbyte)0);
    }

    internal static int NextId() => ++nextId;

    // ---------------------------------------------------------------- reflection helpers

    internal static object? Invoke(object target, string method, params object?[] args)
    {
        MethodInfo info = ResolveInstanceMethod(target.GetType(), method, args);
        try
        {
            return info.Invoke(target, args);
        }
        catch (TargetInvocationException exception) when (exception.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    internal static object? InvokeStatic(Type type, string method, params object?[] args)
    {
        Type[] types = ArgTypes(args);
        MethodInfo info = AccessTools.Method(type, method, types)
            ?? throw new MissingMethodException(type.FullName, method);
        try
        {
            return info.Invoke(null, args);
        }
        catch (TargetInvocationException exception) when (exception.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static MethodInfo ResolveInstanceMethod(Type type, string method, object?[] args)
    {
        if (args.Length == 0)
        {
            return AccessTools.Method(type, method, Type.EmptyTypes) ?? AccessTools.Method(type, method)
                ?? throw new MissingMethodException(type.FullName, method);
        }

        return AccessTools.Method(type, method, ArgTypes(args)) ?? AccessTools.Method(type, method)
            ?? throw new MissingMethodException(type.FullName, method);
    }

    private static Type[] ArgTypes(object?[] args) =>
        args.Select(arg => arg?.GetType() ?? typeof(object)).ToArray();

    internal static Exception? Catch(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (TargetInvocationException exception) when (exception.InnerException != null)
        {
            return exception.InnerException;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    internal static void SetField(object target, string name, object? value) =>
        SetField(target.GetType(), name, target, value);

    internal static void SetField(Type owner, string name, object target, object? value)
    {
        FieldInfo field = AccessTools.Field(owner, name) ?? throw new MissingFieldException(owner.FullName, name);
        field.SetValue(target, value);
    }

    internal static object? GetField(object target, string name) =>
        GetField(target.GetType(), name, target);

    internal static object? GetField(Type owner, string name, object target)
    {
        FieldInfo field = AccessTools.Field(owner, name) ?? throw new MissingFieldException(owner.FullName, name);
        return field.GetValue(target);
    }

    internal static object? GetProperty(object target, string name)
    {
        PropertyInfo property = AccessTools.Property(target.GetType(), name)
            ?? throw new MissingMemberException(target.GetType().FullName, name);
        return property.GetValue(target);
    }
}
