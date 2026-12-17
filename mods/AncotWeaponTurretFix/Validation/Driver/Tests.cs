using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using WhiteGiver.AncotWeaponTurretFix;
using WhiteGiver.AncotWeaponTurretFix.Patches;

internal static class Tests
{
    private static int failures;
    private static string phase = "RED";

    private static void Check(string label, bool ok, string? detail = null)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + "[" + phase + "] " + label + (detail == null ? string.Empty : " :: " + detail));
        if (!ok)
        {
            failures++;
        }
    }

    internal static int Run(Assembly ancot, Assembly weaponStation)
    {
        Harness.Bind(ancot, weaponStation);

        phase = "RED";
        Console.WriteLine("== RED: upstream Ancot Library baseline, sidecar not applied ==");
        RunRed();

        phase = "GREEN";
        Console.WriteLine("== GREEN: sidecar applied ==");
        Check("Apply() installs and reports applied", TryApply());
        VerifyPatchRegistration();
        RunGreenBehaviour();
        RunContractChecks();

        Console.WriteLine();
        Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : failures + " FAILURE(S)");
        return failures == 0 ? 0 : 1;
    }

    private static bool TryApply()
    {
        try
        {
            AncotWeaponTurretFix.Apply();
            return AncotWeaponTurretFix.IsApplied;
        }
        catch (Exception exception)
        {
            Console.WriteLine("Apply threw: " + exception);
            return false;
        }
    }

    // ------------------------------------------------------------------ RED

    private static void RunRed()
    {
        Harness.Mount station = Harness.CreateMount(
            "QA_RedSwitch", HarnessVerb(), charge: true, verbSwitch: true, aiSwitch: true);
        Harness.NewWeaponStation(station);
        Exception? red1 = Harness.Catch(() => Harness.Invoke(station.Charge!, "Notify_AISwitchSecondVerb"));
        Check("CompWeaponCharge.Notify_AISwitchSecondVerb throws NullReferenceException on a Weapon Station caster",
            red1 is NullReferenceException, Describe(red1));

        Harness.Mount burst = Harness.CreateMount("QA_RedBurst", HarnessVerb(), charge: true);
        Harness.NewWeaponStation(burst);
        Check("ForceStopBurst setup installs a turret castCompleteCallback", burst.Verb.castCompleteCallback != null);
        Exception? red2 = Harness.Catch(() => Harness.Invoke(burst.Charge!, "ForceStopBurst"));
        Check("CompWeaponCharge.ForceStopBurst wipes castCompleteCallback",
            red2 == null && burst.Verb.castCompleteCallback == null, Describe(red2));

        Harness.Mount switchMount = Harness.CreateMount("QA_RedVerbSwitch", HarnessVerb(), charge: true, verbSwitch: true);
        Harness.NewWeaponStation(switchMount);
        Exception? red3 = Harness.Catch(() => Harness.Invoke(switchMount.Switch!, "Notify_VerbSwitch", true));
        Check("CompRangeWeaponVerbSwitch.Notify_VerbSwitch throws NullReferenceException with a null parent holder",
            red3 is NullReferenceException, Describe(red3));

        Harness.Mount sustained = Harness.CreateMount(
            "QA_RedSustained", Harness.SustainedShootVerbType, charge: true, sustained: true);
        Harness.NewWeaponStation(sustained);
        Exception? red4 = Harness.Catch(() => Harness.Invoke(sustained.Sustained!, "VerbReset"));
        Check("CompSustainedShoot.VerbReset throws NullReferenceException on a non-Pawn caster",
            red4 is NullReferenceException, Describe(red4));

        Harness.Mount probe = Harness.CreateProbeMount("QA_RedBurstTail");
        Harness.NewWeaponStation(probe);
        Harness.ProbeVerb redProbe = (Harness.ProbeVerb)probe.Verb;
        redProbe.CastShot = () => Harness.Invoke(probe.Charge!, "ForceStopBurst");
        Exception? red5 = Harness.Catch(redProbe.RunBurst);
        Check("Verb.TryCastNextBurstShot loses the turret callback after ForceStopBurst",
            red5 == null && probe.BurstCompleteCount == 0 && probe.Verb.castCompleteCallback == null,
            Describe(red5) + ", burstComplete=" + probe.BurstCompleteCount);
    }

    private static Type HarnessVerb() => typeof(Verb_Shoot);

    private static string Describe(Exception? exception) =>
        exception == null ? "no exception" : exception.GetType().Name + ": " + exception.Message;

    // ------------------------------------------------------------------ GREEN binding

    private static void VerifyPatchRegistration()
    {
        string owner = AncotWeaponTurretFix.HarmonyId;

        CheckPatched("CompWeaponCharge.Notify_AISwitchSecondVerb",
            AccessTools.Method(Harness.WeaponChargeType, "Notify_AISwitchSecondVerb", Type.EmptyTypes));
        CheckPatched("CompRangeWeaponVerbSwitch.Notify_VerbSwitch",
            AccessTools.Method(Harness.VerbSwitchType, "Notify_VerbSwitch", new[] { typeof(bool) }));
        CheckPatched("CompSustainedShoot.VerbReset",
            AccessTools.Method(Harness.SustainedShootType, "VerbReset", Type.EmptyTypes));
        CheckPatched("CompWeaponCharge.ForceStopBurst",
            AccessTools.Method(Harness.WeaponChargeType, "ForceStopBurst", Type.EmptyTypes));
        CheckPatched("CompWeaponCharge.Empty",
            AccessTools.Method(Harness.WeaponChargeType, "Empty", Type.EmptyTypes));
        CheckPatched("EquipmentUtility.VerbRefresh",
            AccessTools.Method(Harness.EquipmentUtilityType, "VerbRefresh", new[] { typeof(CompEquippable) }));
        CheckPatched("Building_TurretGun.Tick",
            AccessTools.Method(typeof(Building_TurretGun), "Tick", Type.EmptyTypes));

        Patches? finalizers = Harmony.GetPatchInfo(AccessTools.Method(Harness.WeaponChargeType, "ForceStopBurst", Type.EmptyTypes));
        Check("ForceStopBurst guard has prefix + finalizer",
            finalizers?.Prefixes?.Count(p => p.owner == owner) == 1 && finalizers?.Finalizers?.Count(f => f.owner == owner) == 1);

        void CheckPatched(string label, MethodBase? method)
        {
            Patches? info = method == null ? null : Harmony.GetPatchInfo(method);
            Check("patched: " + label, info != null && info.Owners.Contains(owner));
        }
    }

    // ------------------------------------------------------------------ GREEN behaviour

    private static void RunGreenBehaviour()
    {
        GreenOneToFour();
        GreenAiSwitchMatrix();
        GreenCallbackPreservation();
        GreenTurretTick();
    }

    private static void GreenOneToFour()
    {
        Harness.Mount switchMount = Harness.CreateMount(
            "QA_GreenSwitch", typeof(Verb_Shoot), charge: true, verbSwitch: true, aiSwitch: true);
        Harness.NewWeaponStation(switchMount);
        Exception? green1 = Harness.Catch(() => Harness.Invoke(switchMount.Charge!, "Notify_AISwitchSecondVerb"));
        Check("Notify_AISwitchSecondVerb is safe on a Weapon Station caster",
            green1 == null && !Switched(switchMount), Describe(green1));

        Harness.Mount burst = Harness.CreateMount("QA_GreenBurst", typeof(Verb_Shoot), charge: true);
        Harness.NewWeaponStation(burst);
        Exception? green2 = Harness.Catch(() => Harness.Invoke(burst.Charge!, "ForceStopBurst"));
        Check("ForceStopBurst is safe and keeps the turret callback",
            green2 == null && burst.Verb.castCompleteCallback == burst.Callback, Describe(green2));

        Harness.Mount verbSwitch = Harness.CreateMount("QA_GreenVerbSwitch", typeof(Verb_Shoot), charge: true, verbSwitch: true);
        Harness.NewWeaponStation(verbSwitch);
        Exception? green3 = Harness.Catch(() => Harness.Invoke(verbSwitch.Switch!, "Notify_VerbSwitch", true));
        Check("Notify_VerbSwitch is safe on a null parent holder and switches mode",
            green3 == null && Switched(verbSwitch), Describe(green3));

        Harness.Mount sustained = Harness.CreateMount(
            "QA_GreenSustained", Harness.SustainedShootVerbType, charge: true, sustained: true);
        Harness.NewWeaponStation(sustained);
        Exception? green4 = Harness.Catch(() => Harness.Invoke(sustained.Sustained!, "VerbReset"));
        Check("CompSustainedShoot.VerbReset is safe on a non-Pawn caster",
            green4 == null && sustained.Verb.castCompleteCallback == sustained.Callback, Describe(green4));

        Harness.Mount probe = Harness.CreateProbeMount("QA_GreenBurstTail");
        Harness.NewWeaponStation(probe);
        Harness.ProbeVerb greenProbe = (Harness.ProbeVerb)probe.Verb;
        greenProbe.CastShot = () => Harness.Invoke(probe.Charge!, "ForceStopBurst");
        Exception? green5 = Harness.Catch(greenProbe.RunBurst);
        Check("Verb.TryCastNextBurstShot calls the turret callback exactly once after ForceStopBurst",
            green5 == null && probe.BurstCompleteCount == 1 && probe.Verb.castCompleteCallback == probe.Callback,
            Describe(green5) + ", burstComplete=" + probe.BurstCompleteCount);
    }

    private static void GreenAiSwitchMatrix()
    {
        Faction? player = Harness.NewFaction("QA_Player", isPlayer: true);
        Faction enemy = Harness.NewFaction("QA_Enemy", isPlayer: false);

        Harness.Mount building = Harness.CreateMount("QA_BuildingCaster", typeof(Verb_Shoot), charge: true, verbSwitch: true, aiSwitch: true);
        Harness.NewWeaponStation(building);
        Exception? buildingException = Harness.Catch(() => Harness.Invoke(building.Charge!, "Notify_AISwitchSecondVerb"));
        Check("AI switch skipped for a non-Pawn caster", buildingException == null && !Switched(building), Describe(buildingException));

        Harness.Mount factionless = Harness.CreateMount("QA_FactionlessPawn", typeof(Verb_Shoot), charge: true, verbSwitch: true, aiSwitch: true);
        Pawn factionlessPawn = Harness.NewPawn(null);
        Harness.MountOn(factionless, factionlessPawn);
        Exception? factionlessException = Harness.Catch(() => Harness.Invoke(factionless.Charge!, "Notify_AISwitchSecondVerb"));
        Check("AI switch skipped for a Pawn without a faction", factionlessException == null && !Switched(factionless), Describe(factionlessException));

        Harness.Mount hostile = Harness.CreateMount("QA_HostilePawn", typeof(Verb_Shoot), charge: true, verbSwitch: true, aiSwitch: true);
        Harness.MountOn(hostile, Harness.NewPawn(enemy));
        Exception? hostileException = Harness.Catch(() => Harness.Invoke(hostile.Charge!, "Notify_AISwitchSecondVerb"));
        Check("AI switch still runs for a hostile faction Pawn", hostileException == null && Switched(hostile), Describe(hostileException));

        Harness.Mount colonist = Harness.CreateMount("QA_PlayerPawn", typeof(Verb_Shoot), charge: true, verbSwitch: true, aiSwitch: true);
        Harness.MountOn(colonist, Harness.NewPawn(player));
        Exception? colonistException = Harness.Catch(() => Harness.Invoke(colonist.Charge!, "Notify_AISwitchSecondVerb"));
        Check("AI switch skipped for a player faction Pawn", colonistException == null && !Switched(colonist), Describe(colonistException));

        Harness.Mount equipped = Harness.CreateMount("QA_EquippedPawn", typeof(Verb_Shoot), charge: true, verbSwitch: true);
        Pawn holder = Harness.NewPawn(enemy);
        Harness.MountOn(equipped, holder);
        Harness.SetPawnEquipmentHolder(equipped, holder);
        bool runUpstream = VerbSwitchPatch.Prefix((ThingComp)equipped.Switch!, true);
        Check("Notify_VerbSwitch keeps the upstream path for Pawn_EquipmentTracker holders", runUpstream);
    }

    private static void GreenCallbackPreservation()
    {
        Harness.Mount burst = Harness.CreateMount("QA_KeepBurst", typeof(Verb_Shoot), charge: true);
        Harness.NewWeaponStation(burst);
        Harness.Invoke(burst.Charge!, "ForceStopBurst");
        Check("ForceStopBurst keeps castCompleteCallback", ReferenceEquals(burst.Verb.castCompleteCallback, burst.Callback));

        Harness.Mount empty = Harness.CreateMount("QA_KeepEmpty", typeof(Verb_Shoot), charge: true, resetVerbOnEmpty: true);
        Harness.NewWeaponStation(empty);
        Harness.Invoke(empty.Charge!, "Empty");
        Check("Empty(resetVerbOnEmpty) keeps castCompleteCallback", ReferenceEquals(empty.Verb.castCompleteCallback, empty.Callback));
        Check("Empty still starts the reset countdown", (int)Harness.GetField(empty.Charge!, "ticksToReset")! == 120);

        Harness.Mount refresh = Harness.CreateMount("QA_KeepRefresh", typeof(Verb_Shoot), charge: true);
        Harness.NewWeaponStation(refresh);
        Harness.InvokeStatic(Harness.EquipmentUtilityType, "VerbRefresh", refresh.Equippable);
        Check("EquipmentUtility.VerbRefresh keeps castCompleteCallback", ReferenceEquals(refresh.Verb.castCompleteCallback, refresh.Callback));

        Harness.Mount verbSwitch = Harness.CreateMount("QA_KeepVerbSwitch", typeof(Verb_Shoot), charge: true, verbSwitch: true);
        Harness.NewWeaponStation(verbSwitch);
        object props = Harness.GetField(verbSwitch.Switch!, "props")!;
        object? secondProps = Harness.GetField(props, "verbProps");
        Harness.Invoke(verbSwitch.Switch!, "Notify_VerbSwitch", true);
        Check("Notify_VerbSwitch keeps castCompleteCallback", ReferenceEquals(verbSwitch.Verb.castCompleteCallback, verbSwitch.Callback));
        Check("Notify_VerbSwitch applies the second verbProps", ReferenceEquals(verbSwitch.Verb.verbProps, secondProps));

        Harness.Mount sustained = Harness.CreateMount(
            "QA_KeepSustained", Harness.SustainedShootVerbType, charge: true, sustained: true);
        Harness.NewWeaponStation(sustained);
        Harness.SetField(sustained.Sustained!, "isActive", true);
        Harness.SetField(sustained.Sustained!, "cachedBurstShotsLeft", 4);
        Harness.SetField(sustained.Sustained!, "idelTicks", 9);
        Harness.Invoke(sustained.Sustained!, "VerbReset");
        Check("CompSustainedShoot.VerbReset keeps castCompleteCallback", ReferenceEquals(sustained.Verb.castCompleteCallback, sustained.Callback));
        Check("CompSustainedShoot.VerbReset mirrors the cached field reset",
            !(bool)Harness.GetField(sustained.Sustained!, "isActive")! &&
            (int)Harness.GetField(sustained.Sustained!, "cachedBurstShotsLeft")! == 0 &&
            (int)Harness.GetField(sustained.Sustained!, "idelTicks")! == 0);

        Harness.Mount pawnRefresh = Harness.CreateMount("QA_PawnRefresh", typeof(Verb_Shoot), charge: true);
        Harness.MountOn(pawnRefresh, Harness.NewPawn(null));
        Harness.InvokeStatic(Harness.EquipmentUtilityType, "VerbRefresh", pawnRefresh.Equippable);
        Check("Pawn-cast VerbRefresh still clears castCompleteCallback (upstream unchanged)",
            pawnRefresh.Verb.castCompleteCallback == null);

        Harness.Mount pawnSustained = Harness.CreateMount(
            "QA_PawnSustained", Harness.SustainedShootVerbType, charge: true, sustained: true);
        Harness.MountOn(pawnSustained, Harness.NewPawn(null));
        Harness.Invoke(pawnSustained.Sustained!, "VerbReset");
        Check("Pawn-cast CompSustainedShoot.VerbReset still clears castCompleteCallback (upstream unchanged)",
            pawnSustained.Verb.castCompleteCallback == null);

        Harness.Mount pawnBurst = Harness.CreateMount("QA_PawnBurstGuard", typeof(Verb_Shoot), charge: true);
        Harness.MountOn(pawnBurst, Harness.NewPawn(null));
        Check("Pawn-cast ForceStopBurst guard captures no callback (upstream reset preserved)",
            WeaponChargeVerbResetGuard.Capture(pawnBurst.Verb) == null);
    }

    private static void GreenTurretTick()
    {
        Harness.Mount charge = Harness.CreateMount("QA_TurretCharge", typeof(Verb_Shoot), charge: true);
        Building_TurretGun turret = Harness.NewTurret(charge);
        Harness.MarkSpawned(turret);
        Harness.SetField(charge.Charge!, "ticksToReset", 3);
        TurretWeaponChargeTickPatch.Postfix(turret);
        Check("Turret postfix advances the reset countdown of the mounted charge comp",
            (int)Harness.GetField(charge.Charge!, "ticksToReset")! == 2);

        Harness.Mount chain = Harness.CreateMount(
            "QA_TurretChain", Harness.SustainedShootVerbType, charge: true, energyPassive: true, sustained: true);
        Building_TurretGun chainTurret = Harness.NewTurret(chain);
        Harness.MarkSpawned(chainTurret);
        Harness.SetField(chain.Charge!, "ticksToReset", 1);
        Exception? chainException = Harness.Catch(() => TurretWeaponChargeTickPatch.Postfix(chainTurret));
        Check("Reset -> Notify_SwitchPassive -> VerbRefresh -> VerbReset chain has no exception", chainException == null, Describe(chainException));
        Check("Chain leaves the turret castCompleteCallback intact", ReferenceEquals(chain.Verb.castCompleteCallback, chain.Callback));
        Check("Chain finishes the reset (countdown cleared, charge restored)",
            (int)Harness.GetField(chain.Charge!, "ticksToReset")! == -1 && (int)Harness.GetProperty(chain.Charge!, "Charge")! == 12);
        Check("Chain flips the energy passive to its charged verbProps", (bool)Harness.GetField(chain.Passive!, "switched")!);
        Check("Chain mirrors the sustained-shoot field reset",
            (int)Harness.GetField(chain.Sustained!, "cachedBurstShotsLeft")! == 0 &&
            !(bool)Harness.GetField(chain.Sustained!, "isActive")!);

        Harness.Mount spawnedGun = Harness.CreateMount("QA_SpawnedGun", typeof(Verb_Shoot), charge: true);
        Building_TurretGun spawnedGunTurret = Harness.NewTurret(spawnedGun);
        Harness.MarkSpawned(spawnedGunTurret);
        Harness.MarkSpawned(spawnedGun.Weapon);
        Harness.SetField(spawnedGun.Charge!, "ticksToReset", 5);
        TurretWeaponChargeTickPatch.Postfix(spawnedGunTurret);
        Check("A still-spawned gun is not ticked a second time",
            (int)Harness.GetField(spawnedGun.Charge!, "ticksToReset")! == 5);

        Harness.Mount plain = Harness.CreateMount("QA_PlainWeapon", typeof(Verb_Shoot));
        Building_TurretGun plainTurret = Harness.NewTurret(plain);
        Harness.MarkSpawned(plainTurret);
        Exception? plainException = Harness.Catch(() =>
        {
            TurretWeaponChargeTickPatch.Postfix(plainTurret);
            TurretWeaponChargeTickPatch.Postfix(plainTurret);
        });
        Check("A gun without CompWeaponCharge is cached and untouched", plainException == null, Describe(plainException));

        Harness.Mount idle = Harness.CreateMount("QA_IdleTurret", typeof(Verb_Shoot), charge: true);
        Building_TurretGun idleTurret = Harness.NewTurret(idle);
        Harness.SetField(idle.Charge!, "ticksToReset", 7);
        TurretWeaponChargeTickPatch.Postfix(idleTurret);
        Check("A non-spawned turret does not tick its gun",
            (int)Harness.GetField(idle.Charge!, "ticksToReset")! == 7);

        Harness.Mount recharge = Harness.CreateMount("QA_Recharge", typeof(Verb_Shoot), charge: true, autoRecharge: true);
        Building_TurretGun rechargeTurret = Harness.NewTurret(recharge);
        Harness.MarkSpawned(rechargeTurret);
        Harness.SetField(recharge.Charge!, "charge", 4);
        TurretWeaponChargeTickPatch.Postfix(rechargeTurret);
        Check("Turret postfix advances the charge of the mounted charge comp",
            (int)Harness.GetProperty(recharge.Charge!, "Charge")! == 5);
    }

    // ------------------------------------------------------------------ GREEN fail-closed

    private static void RunContractChecks()
    {
        MethodInfo require = typeof(AncotWeaponTurretFix).GetMethod("RequireMethod", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(typeof(AncotWeaponTurretFix).FullName, "RequireMethod");

        Exception? driftException = Harness.Catch(() =>
        {
            object? missing = require.Invoke(null, new object?[] { typeof(string), "NoSuchUpstreamMethod", Type.EmptyTypes, false, "drift probe" });
            Check("Contract resolver returns null for a missing method", missing == null);
        });
        Check("Contract resolver never throws on drift", driftException == null, Describe(driftException));

        Exception? missingTypeException = Harness.Catch(() =>
        {
            object? missing = require.Invoke(null, new object?[]
            {
                AccessTools.TypeByName("AncotLibrary.DoesNotExist"), "Whatever", Type.EmptyTypes, false, "missing type probe",
            });
            Check("Contract resolver returns null for a missing declaring type", missing == null);
        });
        Check("Contract resolver survives a missing declaring type", missingTypeException == null, Describe(missingTypeException));

        Exception? unapply = Harness.Catch(AncotWeaponTurretFix.Unapply);
        Check("Unapply() completes without throwing", unapply == null, Describe(unapply));
        Check("Unapply() removed the sidecar patches",
            Harmony.GetPatchInfo(AccessTools.Method(Harness.WeaponChargeType, "Empty", Type.EmptyTypes))?.Owners.Contains(AncotWeaponTurretFix.HarmonyId) != true);
        Check("Re-Apply() succeeds after Unapply()", TryApply());
        Check("Re-Apply() restored the patches",
            Harmony.GetPatchInfo(AccessTools.Method(Harness.WeaponChargeType, "Empty", Type.EmptyTypes))?.Owners.Contains(AncotWeaponTurretFix.HarmonyId) == true);
    }

    private static bool Switched(Harness.Mount mount) => (bool)Harness.GetField(mount.Switch!, "switched")!;
}
