using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using WhiteGiver.Monolyn.PerfFix;

internal static class Tests
{
    private static readonly List<string> Failures = new();
    private static readonly Dictionary<string, float> RedValues = new();
    private static readonly Dictionary<string, int> RedCounts = new();
    private static readonly List<string> Metrics = new();
    private static int passed;

    private static StatDef Heat => MiscStat("ForgeHeatCapacity");
    private static StatDef CoolingRateStat => MiscStat("ForgeCoolingRate");
    private static StatDef CoolingEfficiencyStat => MiscStat("ForgeCoolingEfficiency");
    private static StatDef LightCapacityStat => MiscStat("MNLightCapacity");
    private static StatDef LightDecayStat => MiscStat("LightDecayAmount");
    private static StatDef LightCollectionStat => MiscStat("LightCollectionAmount");

    internal static int Run(Assembly asel)
    {
        Harness.Bind(asel);
        Sandbox.Install();

        P1(red: true);
        P2(red: true);
        P3(red: true);
        P4(red: true);
        P5(red: true);
        P6(red: true);

        Console.WriteLine();
        int modules = MonolynPerfFix.Apply();
        Check("all six modules install", modules == 6, "installed=" + modules + " (" + string.Join(", ", MonolynPerfFix.InstalledModules) + ")");

        P1(red: false);
        P2(red: false);
        P3(red: false);
        P4(red: false);
        P5(red: false);
        P6(red: false);
        P5Regression();
        CrossGameRegression();
        P4SpawnRegression();
        P6TailRegression();
        Drift();

        Console.WriteLine();
        if (Failures.Count == 0)
        {
            Console.WriteLine("PASS: " + passed + " checks, 0 failures.");
            Console.WriteLine();
            Console.WriteLine("Key metrics:");
            foreach (string metric in Metrics)
            {
                Console.WriteLine("  " + metric);
            }

            return 0;
        }

        Console.WriteLine("FAIL: " + Failures.Count + " failure(s):");
        foreach (string failure in Failures)
        {
            Console.WriteLine("  - " + failure);
        }

        return 1;
    }

    // ================================================================= P1

    private static void P1(bool red)
    {
        Section("P1 stat cache " + (red ? "RED" : "GREEN"));

        Type crucibleType = Harness.AselType("ASEL.Building_Crucible");
        object crucible = NewThingLike("ASEL.Building_Crucible", Harness.NewThingDef("QA_Crucible", crucibleType));
        ThingDef def = (ThingDef)Harness.GetField(crucible, "def")!;
        def.statBases.Add(new StatModifier { stat = Heat, value = 100f });
        def.statBases.Add(new StatModifier { stat = CoolingRateStat, value = 5f });
        def.statBases.Add(new StatModifier { stat = CoolingEfficiencyStat, value = 0.07f });

        PropertyInfo maxHeat = Harness.Property(crucibleType, "MaxHeat");
        PropertyInfo coolingRate = Harness.Property(crucibleType, "CoolingRate");

        Sandbox.ResetCounters();
        float heatValue = 0f;
        for (int i = 0; i < 50; i++)
        {
            heatValue = (float)maxHeat.GetValue(crucible)!;
        }

        if (red)
        {
            RedValues["heat"] = heatValue;
            RedCounts["heatComputations"] = Sandbox.StatComputations;
            Check("P1 RED MaxHeat value", Nearly(heatValue, 100f), heatValue.ToString(CultureInfo.InvariantCulture));
            Check("P1 RED MaxHeat recomputes per read", Sandbox.StatComputations == 50, "computations=" + Sandbox.StatComputations);

            // Verify the design premise: vanilla cacheStaleAfterTicks=60 only caches cacheable stats.
            StatDef cacheable = Harness.NewStat("QA_CacheableStat", 10f, cacheable: true);
            object cacheThing = NewThingLike("ASEL.Building_Crucible", Harness.NewThingDef("QA_CacheThing", crucibleType));
            ((ThingDef)Harness.GetField(cacheThing, "def")!).statBases.Add(new StatModifier { stat = cacheable, value = 10f });

            Sandbox.ResetCounters();
            for (int i = 0; i < 50; i++)
            {
                StatExtension.GetStatValue((Thing)cacheThing, cacheable, true, 60);
            }

            int cachedWalks = Sandbox.StatComputations;
            Sandbox.ResetCounters();
            for (int i = 0; i < 50; i++)
            {
                StatExtension.GetStatValue((Thing)cacheThing, Heat, true, 60);
            }

            int aselWalks = Sandbox.StatComputations;
            Check("P1 vanilla 60t cache only helps cacheable stats", cachedWalks == 1 && aselWalks == 50,
                "cacheable=" + cachedWalks + " asel=" + aselWalks);
            Metric("P1 vanilla cacheStaleAfterTicks=60 walks (cacheable / ASEL)", cachedWalks + " / " + aselWalks);
        }
        else
        {
            Check("P1 GREEN MaxHeat value identical", Nearly(heatValue, RedValues["heat"]), heatValue.ToString(CultureInfo.InvariantCulture));
            Check("P1 GREEN MaxHeat cached", Sandbox.StatComputations == 1, "computations=" + Sandbox.StatComputations);
            Check("P1 GREEN MaxHeat avoided 49 stat walks", RedCounts["heatComputations"] - Sandbox.StatComputations == 49,
                "red=" + RedCounts["heatComputations"] + " green=" + Sandbox.StatComputations);
            Metric("P1 50x MaxHeat stat walks", RedCounts["heatComputations"] + " -> " + Sandbox.StatComputations);
        }

        Sandbox.ResetCounters();
        float clamped = 0f;
        for (int i = 0; i < 20; i++)
        {
            clamped = (float)coolingRate.GetValue(crucible)!;
        }

        if (red)
        {
            RedValues["coolingClamped"] = clamped;
            Check("P1 RED CoolingRate clamp", Nearly(clamped, 2f), clamped.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            Check("P1 GREEN CoolingRate clamp identical", Nearly(clamped, RedValues["coolingClamped"]), clamped.ToString(CultureInfo.InvariantCulture));
            Check("P1 GREEN CoolingRate cached", Sandbox.StatComputations == 2, "computations=" + Sandbox.StatComputations);
        }

        object hot = NewThingLike("ASEL.Building_Crucible", Harness.NewThingDef("QA_CrucibleHot", crucibleType));
        ThingDef hotDef = (ThingDef)Harness.GetField(hot, "def")!;
        hotDef.statBases.Add(new StatModifier { stat = Heat, value = 200f });
        hotDef.statBases.Add(new StatModifier { stat = CoolingRateStat, value = 50f });
        hotDef.statBases.Add(new StatModifier { stat = CoolingEfficiencyStat, value = 0.5f });
        float hotValue = (float)coolingRate.GetValue(hot)!;
        if (red)
        {
            RedValues["coolingFactor"] = hotValue;
            Check("P1 RED CoolingRate formula", Nearly(hotValue, 25f), hotValue.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            Check("P1 GREEN CoolingRate formula identical", Nearly(hotValue, RedValues["coolingFactor"]), hotValue.ToString(CultureInfo.InvariantCulture));
        }

        if (!red)
        {
            // Staleness bound: a changed stat base is still cached for < 60 ticks, then refreshes.
            Sandbox.ResetCounters();
            float before = (float)maxHeat.GetValue(crucible)!;
            def.statBases[0].value = 150f;
            float stale = (float)maxHeat.GetValue(crucible)!;
            Harness.AdvanceTicks(60);
            float refreshed = (float)maxHeat.GetValue(crucible)!;
            Check("P1 GREEN value before change", Nearly(before, 100f), before.ToString(CultureInfo.InvariantCulture));
            Check("P1 GREEN <=60t staleness", Nearly(stale, 100f), stale.ToString(CultureInfo.InvariantCulture));
            Check("P1 GREEN refresh after 60t", Nearly(refreshed, 150f), refreshed.ToString(CultureInfo.InvariantCulture));
            Check("P1 GREEN exactly one recompute for change", Sandbox.StatComputations <= 2, "computations=" + Sandbox.StatComputations);
        }

        // Lantern light stat + both charge getters.
        Type lanternType = Harness.AselType("ASEL.CompLightStorageLantern");
        Type chargeType = Harness.AselType("ASEL.CompLightCharge");

        ThingWithComps lanternParent = Harness.NewCompsThing(Harness.NewThingDef("QA_Lantern", typeof(Apparel)));
        lanternParent.def.statBases.Add(new StatModifier { stat = LightCapacityStat, value = 500f });
        lanternParent.def.statBases.Add(new StatModifier { stat = LightDecayStat, value = 8f });
        lanternParent.def.statBases.Add(new StatModifier { stat = LightCollectionStat, value = 3f });
        ThingComp lantern = Harness.NewComp("ASEL.CompLightStorageLantern", lanternParent);
        ((List<ThingComp>)Harness.GetField(lanternParent, "comps")!).Add(lantern);
        ThingComp chargeComp = Harness.NewComp("ASEL.CompLightCharge", lanternParent);
        ((List<ThingComp>)Harness.GetField(lanternParent, "comps")!).Add(chargeComp);

        Sandbox.ResetCounters();
        float maxLight = 0f;
        for (int i = 0; i < 30; i++)
        {
            maxLight = (float)Harness.Property(lanternType, "MaxLight").GetValue(lantern)!;
        }

        float decay = (float)Harness.Property(chargeType, "decay").GetValue(chargeComp)!;
        float collect = (float)Harness.Property(chargeType, "charge").GetValue(chargeComp)!;

        if (red)
        {
            RedValues["maxLight"] = maxLight;
            RedValues["decay"] = decay;
            RedValues["collect"] = collect;
            Check("P1 RED MaxLight", Nearly(maxLight, 500f), maxLight.ToString(CultureInfo.InvariantCulture));
            Check("P1 RED decay/charge", Nearly(decay, 8f) && Nearly(collect, 3f), decay + "/" + collect);
            Check("P1 RED MaxLight recomputes", Sandbox.StatComputations >= 30, "computations=" + Sandbox.StatComputations);
        }
        else
        {
            Check("P1 GREEN MaxLight identical", Nearly(maxLight, RedValues["maxLight"]), maxLight.ToString(CultureInfo.InvariantCulture));
            Check("P1 GREEN decay/charge identical", Nearly(decay, RedValues["decay"]) && Nearly(collect, RedValues["collect"]), decay + "/" + collect);
            Check("P1 GREEN MaxLight cached", Sandbox.StatComputations <= 3, "computations=" + Sandbox.StatComputations);
        }
    }

    // ================================================================= P2

    private static void P2(bool red)
    {
        Section("P2 mech production index " + (red ? "RED" : "GREEN"));

        Type formatorType = Harness.AselType("ASEL.Building_ConstructFormator");
        Type producerType = Harness.AselType("ASEL.Building_MonolynProducer");
        FieldInfo recipeField = AccessTools.Field(producerType, "recipe")!;
        FieldInfo tunedToField = AccessTools.Field(Harness.AselType("ASEL.CompFormatorOverseer"), "tunedTo")!;
        FieldInfo thingField = AccessTools.Field(Harness.AselType("ASEL.MonolynRecipeDef"), "thing")!;

        Pawn mechA = Harness.NewPawn(Harness.Player);
        Pawn mechB = Harness.NewPawn(Harness.Player);

        ThingDef product1 = Harness.NewThingDef("QA_Product1", typeof(ThingWithComps));
        ThingDef product2 = Harness.NewThingDef("QA_Product2", typeof(ThingWithComps));
        object recipe1 = Harness.NewAsel("ASEL.MonolynRecipeDef");
        object recipe2 = Harness.NewAsel("ASEL.MonolynRecipeDef");
        thingField.SetValue(recipe1, product1);
        thingField.SetValue(recipe2, product2);

        Map map = Harness.MapA;
        map.listerBuildings.allBuildingsColonist.Clear();
        for (int i = 0; i < 2000; i++)
        {
            Building filler = new()
            {
                def = Harness.NewThingDef("QA_Filler" + i, typeof(Building)),
                thingIDNumber = Harness.NextId++,
            };
            Harness.AddFaction(filler, Harness.Player);
            map.listerBuildings.allBuildingsColonist.Add(filler);
        }

        List<ThingWithComps> formators = new();
        for (int i = 0; i < 2; i++)
        {
            formators.Add(NewFormator(formatorType, recipeField, tunedToField, map, mechA, i == 0 ? recipe1 : recipe2, i));
        }

        formators.Add(NewFormator(formatorType, recipeField, tunedToField, map, mechB, recipe1, 5));
        foreach (ThingWithComps formator in formators)
        {
            map.listerBuildings.allBuildingsColonist.Add((Building)formator);
        }

        Type utilityType = Harness.AselType("ASEL.MonolynUtility");
        Func<Pawn, float> countFn = (Func<Pawn, float>)Delegate.CreateDelegate(
            typeof(Func<Pawn, float>),
            Harness.StaticMethod(utilityType, "ActiveMechProductionCount", typeof(Pawn)));
        Func<Pawn, List<ThingDef>> productionFn = (Func<Pawn, List<ThingDef>>)Delegate.CreateDelegate(
            typeof(Func<Pawn, List<ThingDef>>),
            Harness.StaticMethod(utilityType, "ActiveMechProduction", typeof(Pawn)));

        if (!red)
        {
            FormatorRegistry.Clear();
            foreach (ThingWithComps formator in formators)
            {
                P2MechProductionPatch.SpawnSetupPostfix(formator);
            }
        }

        Sandbox.ResetCounters();
        float greenCount = 0f;
        for (int i = 0; i < 200; i++)
        {
            greenCount = countFn(mechA);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int iterations = 200;
        System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            greenCount = countFn(mechA);
        }

        stopwatch.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        long elapsed = stopwatch.ElapsedTicks;
        List<ThingDef> production = productionFn(mechA);
        string productionNames = Names(production);
        string expected = Names(new[] { product1, product2 });

        if (red)
        {
            RedValues["count"] = greenCount;
            RedValues["allocated"] = allocated;
            RedValues["elapsed"] = elapsed;
            RedCounts["productionCount"] = production.Count;
            Check("P2 RED count value", Nearly(greenCount, 6f), greenCount.ToString(CultureInfo.InvariantCulture));
            Check("P2 RED production list", productionNames == expected, productionNames + " vs " + expected);
            Check("P2 RED allocates", allocated > 0, "bytes=" + allocated);
            Metric("P2 200x count: bytes", allocated);
            Metric("P2 200x count: ticks", elapsed);
        }
        else
        {
            Check("P2 GREEN count identical", Nearly(greenCount, RedValues["count"]), greenCount.ToString(CultureInfo.InvariantCulture));
            Check("P2 GREEN production identical", productionNames == expected, productionNames + " vs " + expected);
            Check("P2 GREEN zero allocations", allocated < iterations, "bytes=" + allocated + " / " + iterations + " calls");
            Check("P2 GREEN fewer bytes", allocated < (long)RedValues["allocated"], "red=" + (long)RedValues["allocated"] + " green=" + allocated);
            Check("P2 GREEN 200 calls remain exact", Nearly(greenCount, 6f), greenCount.ToString(CultureInfo.InvariantCulture));
            Metric("P2 200x count: bytes", (long)RedValues["allocated"] + " -> " + allocated);
            Metric("P2 200x count: ticks", (long)RedValues["elapsed"] + " -> " + elapsed);
        }

        if (!red)
        {
            // Live fields: recipe swap, tuning swap, add and remove are visible immediately.
            ThingWithComps first = formators[0];
            recipeField.SetValue(first, recipe2);
            float afterSwap = countFn(mechA);
            Check("P2 GREEN recipe swap immediate", Nearly(afterSwap, 6f), afterSwap.ToString(CultureInfo.InvariantCulture));
            recipeField.SetValue(first, recipe1);

            tunedToField.SetValue(Harness.GetComp(first, Harness.AselType("ASEL.CompFormatorOverseer"))!, mechB);
            float afterTune = countFn(mechA);
            Check("P2 GREEN tuning change immediate", Nearly(afterTune, 3f), afterTune.ToString(CultureInfo.InvariantCulture));
            tunedToField.SetValue(Harness.GetComp(first, Harness.AselType("ASEL.CompFormatorOverseer"))!, mechA);

            FormatorRegistry.Unregister(formators[1]);
            float afterRemove = countFn(mechA);
            Check("P2 GREEN removal immediate", Nearly(afterRemove, 3f), afterRemove.ToString(CultureInfo.InvariantCulture));
            FormatorRegistry.Register(formators[1]);
        }
    }

    private static ThingWithComps NewFormator(Type formatorType, FieldInfo recipeField, FieldInfo tunedToField, Map map, Pawn tunedTo, object recipe, int offset)
    {
        ThingDef def = Harness.NewThingDef("QA_Formator" + offset, formatorType);
        ThingWithComps formator = Harness.NewCompsThing(formatorType, def);
        Harness.AddFaction(formator, Harness.Player);

        ThingComp overseer = Harness.NewComp("ASEL.CompFormatorOverseer", formator);
        tunedToField.SetValue(overseer, tunedTo);
        ((List<ThingComp>)Harness.GetField(formator, "comps")!).Add(overseer);
        recipeField.SetValue(formator, recipe);

        Harness.Place(formator, map, new IntVec3(offset, 0, 0));
        return formator;
    }

    // ================================================================= P3

    private static void P3(bool red)
    {
        Section("P3 baptismal font alert " + (red ? "RED" : "GREEN"));

        Type fontType = Harness.AselType("ASEL.Building_BaptismalFont");
        Type alertType = Harness.AselType("ASEL.Alert_insufficientLight");

        Map map = Harness.MapA;
        List<Thing> group = new();
        for (int i = 0; i < 2000; i++)
        {
            Building fake = new()
            {
                def = Harness.NewThingDef("QA_Wall" + i, typeof(Building)),
                thingIDNumber = Harness.NextId++,
            };
            group.Add(fake);
        }

        object fontOn = NewFont(fontType, map, insufficientLight: true, offset: 1);
        object fontOff = NewFont(fontType, map, insufficientLight: false, offset: 2);
        group.Add((Thing)fontOn);
        group.Add((Thing)fontOff);
        Harness.SetThingsInGroup(map, (ThingRequestGroup)10, group);

        Alert alert = (Alert)Harness.NewAsel("ASEL.Alert_insufficientLight");
        List<Thing> result = new();
        Harness.SetField(alert, "insufficientLightResult", result);

        if (!red)
        {
            BaptismalFontRegistry.Clear();
            P3BaptismalAlertPatch.SpawnSetupPostfix((Thing)fontOn);
            P3BaptismalAlertPatch.SpawnSetupPostfix((Thing)fontOff);
        }

        Sandbox.ResetCounters();
        PropertyInfo getter = Harness.Property(alertType, "InsufficientFont");
        List<Thing> fonts = (List<Thing>)getter.GetValue(alert)!;
        AlertReport report = alert.GetReport();

        Check("P3 " + (red ? "RED" : "GREEN") + " single font", fonts.Count == 1 && ReferenceEquals(fonts[0], fontOn), "count=" + fonts.Count);
        Check("P3 " + (red ? "RED" : "GREEN") + " result list identity", ReferenceEquals(fonts, result), "list should be the alert field instance");
        Check("P3 " + (red ? "RED" : "GREEN") + " GetReport culprits", report.culpritsThings != null && report.culpritsThings.Count == 1, "culprits=" + (report.culpritsThings?.Count ?? -1));

        if (red)
        {
            RedCounts["thingsMatching"] = Sandbox.ThingsMatchingCalls;
            Check("P3 RED scans BuildingArtificial", Sandbox.ThingsMatchingCalls >= 1, "calls=" + Sandbox.ThingsMatchingCalls);
        }
        else
        {
            Check("P3 GREEN avoids BuildingArtificial scan", Sandbox.ThingsMatchingCalls == 0, "calls=" + Sandbox.ThingsMatchingCalls);
            Check("P3 GREEN scan reduction", RedCounts["thingsMatching"] > Sandbox.ThingsMatchingCalls,
                "red=" + RedCounts["thingsMatching"] + " green=" + Sandbox.ThingsMatchingCalls);
            Metric("P3 alert ThingsMatching calls", RedCounts["thingsMatching"] + " -> " + Sandbox.ThingsMatchingCalls);

            Harness.SetField(fontOn, "insufficientLight", false);
            Harness.SetField(fontOff, "insufficientLight", true);
            fonts = (List<Thing>)getter.GetValue(alert)!;
            Check("P3 GREEN live flag update", fonts.Count == 1 && ReferenceEquals(fonts[0], fontOff), "count=" + fonts.Count);

            Harness.Despawn((Thing)fontOff);
            fonts = (List<Thing>)getter.GetValue(alert)!;
            Check("P3 GREEN despawn filtered", fonts.Count == 0, "count=" + fonts.Count);

            // Prune-on-read drops the despawned entry; re-entering the map must re-register.
            Harness.Place((Thing)fontOff, map, new IntVec3(2, 0, 0));
            P3BaptismalAlertPatch.SpawnSetupPostfix((Thing)fontOff);
            fonts = (List<Thing>)getter.GetValue(alert)!;
            Check("P3 GREEN respawn re-registers", fonts.Count == 1, "count=" + fonts.Count);
            P3BaptismalAlertPatch.DeSpawnPostfix((Thing)fontOff);
            fonts = (List<Thing>)getter.GetValue(alert)!;
            Check("P3 GREEN unregister filtered", fonts.Count == 0, "count=" + fonts.Count);
        }
    }

    private static object NewFont(Type fontType, Map map, bool insufficientLight, int offset)
    {
        object font = Harness.NewAsel("ASEL.Building_BaptismalFont");
        ThingDef def = Harness.NewThingDef("QA_Font" + offset, fontType);
        Harness.SetField(typeof(Thing), "def", font, def);
        Harness.SetField(typeof(Thing), "thingIDNumber", font, Harness.NextId++);
        Harness.SetField(typeof(ThingWithComps), "comps", font, new List<ThingComp>());
        Harness.AddFaction((Thing)font, Harness.Player);
        Harness.SetField(font, "insufficientLight", insufficientLight);
        Harness.Place((Thing)font, map, new IntVec3(offset, 0, 0));
        return font;
    }

    // ================================================================= P4

    private static void P4(bool red)
    {
        Section("P4 SetFaction kinship " + (red ? "RED" : "GREEN"));

        Type harmonyPatches = Harness.AselType("ASEL.HarmonyPatches");
        Type kinGeneType = Harness.AselType("ASEL.Gene_UnitaryCohesion");
        MethodInfo setFactionPostfix = Harness.StaticMethod(harmonyPatches, "SetFaction_Postfix", typeof(Pawn));
        MethodInfo setRelationships = Harness.InstanceMethod(kinGeneType, "SetRelationships");
        GeneDef gene = (GeneDef)Harness.GetStatic(Harness.AselType("ASEL.MNGeneDefOf"), "UnitaryCohesion")!;

        Pawn hostile = Harness.NewPawn(Harness.Hostile);
        Pawn playerNoGene = Harness.NewPawn(Harness.Player);
        Pawn playerWithGene = Harness.NewPawn(Harness.Player);
        Harness.AddGene(playerWithGene, gene, active: true);

        Sandbox.ResetCounters();
        Exception? hostileError = Catch(() => setFactionPostfix.Invoke(null, new object?[] { hostile }));
        int redHostile = Sandbox.UpdateKinCalls;

        Sandbox.ResetCounters();
        Exception? noGeneError = Catch(() => setFactionPostfix.Invoke(null, new object?[] { playerNoGene }));
        int redNoGene = Sandbox.UpdateKinCalls;

        if (red)
        {
            RedCounts["hostileKin"] = redHostile;
            RedCounts["noGeneKin"] = redNoGene;
            Check("P4 RED hostile faction runs UpdateKin", redHostile == 1, "calls=" + redHostile + " err=" + hostileError?.GetType().Name);
            Check("P4 RED gene-less colonist runs UpdateKin", redNoGene == 1, "calls=" + redNoGene + " err=" + noGeneError?.GetType().Name);
            Check("P4 RED player+gene gate passes", P4KinPatch.SetFactionPostfixPrefix(playerWithGene), "gate should return true");
        }
        else
        {
            Check("P4 GREEN hostile faction skips UpdateKin", redHostile == 0, "calls=" + redHostile);
            Check("P4 GREEN gene-less colonist skips UpdateKin", redNoGene == 0, "calls=" + redNoGene);
            Check("P4 GREEN player+gene gate passes", P4KinPatch.SetFactionPostfixPrefix(playerWithGene), "gate should return true");
            Metric("P4 hostile SetFaction -> UpdateKin", RedCounts["hostileKin"] + " -> " + redHostile);

            Pawn inactiveGene = Harness.NewPawn(Harness.Player);
            Harness.AddGene(inactiveGene, gene, active: false);
            Check("P4 GREEN inactive gene still gated in", P4KinPatch.SetFactionPostfixPrefix(inactiveGene), "inactive gene must still update");
        }

        // Relation rebuild: same content as upstream, no LINQ.
        Pawn a = Harness.NewPawn(Harness.Player, spawn: true, Harness.MapA, new IntVec3(20, 0, 20));
        Pawn b = Harness.NewPawn(Harness.Player, spawn: true, Harness.MapA, new IntVec3(21, 0, 20));
        Pawn hostileOnMap = Harness.NewPawn(Harness.Hostile, spawn: true, Harness.MapA, new IntVec3(22, 0, 20));
        Harness.AddGene(a, gene, active: true);
        Harness.AddGene(b, gene, active: true);
        Harness.AddGene(hostileOnMap, gene, active: true);

        List<Pawn> spawned = (List<Pawn>)Harness.GetField(Harness.MapA.mapPawns, "pawnsSpawned")!;
        spawned.Clear();
        spawned.Add(a);
        spawned.Add(b);
        spawned.Add(hostileOnMap);

        object geneA = ((IEnumerable)Harness.GetField(a.genes, "endogenes")!).Cast<object>().First();
        setRelationships.Invoke(geneA, null);

        PawnRelationDef relation = Harness.Consanguinity;
        bool ab = a.relations.DirectRelationExists(relation, b);
        bool ba = b.relations.DirectRelationExists(relation, a);
        bool ah = a.relations.DirectRelationExists(relation, hostileOnMap);
        Check("P4 " + (red ? "RED" : "GREEN") + " Consanguinity A->B", ab, "missing");
        Check("P4 " + (red ? "RED" : "GREEN") + " Consanguinity B->A", ba, "missing");
        Check("P4 " + (red ? "RED" : "GREEN") + " no relation to hostile", !ah, "unexpected relation");

        int relations = a.relations.DirectRelations.Count;
        if (red)
        {
            RedCounts["relations"] = relations;
        }
        else
        {
            Check("P4 GREEN relation count identical", relations == RedCounts["relations"], "red=" + RedCounts["relations"] + " green=" + relations);

            setRelationships.Invoke(geneA, null);
            Check("P4 GREEN idempotent", a.relations.DirectRelations.Count == relations, "count=" + a.relations.DirectRelations.Count);
        }
    }

    // ================================================================= P5

    private static void P5(bool red)
    {
        Section("P5 light network " + (red ? "RED" : "GREEN"));
        Harness.Game.currentMapIndex = 0;
        Type distributorType = Harness.AselType("ASEL.CompLightDistributor");
        Type componentType = Harness.AselType("ASEL.ASELComponent");
        MethodInfo updateConnections = Harness.StaticMethod(componentType, "UpdateConnections");
        MethodInfo reconnect = Harness.InstanceMethod(distributorType, "Reconnect");
        MethodInfo loopDetecter = Harness.InstanceMethod(distributorType, "loopDetecter", distributorType);
        MethodInfo drawOverlays = Harness.InstanceMethod(distributorType, "PostDrawExtraSelectionOverlays");

        object distributors = Harness.GetStatic(componentType, "Distributors")!;
        ClearSet(distributors);

        // ---- early-exit convergence: conduit -> D1 -> D2 -> D3
        object[] chain = new object[4];
        for (int i = 0; i < chain.Length; i++)
        {
            chain[i] = NewDistributor(distributorType, Harness.MapA, new IntVec3(40 + i, 0, 40), hasConduit: i == 0);
        }

        for (int i = 1; i < chain.Length; i++)
        {
            AddDependency(chain[i], chain[i - 1]);
        }

        foreach (object distributor in chain)
        {
            AddToSet(distributors, distributor);
        }

        Sandbox.ResetCounters();
        updateConnections.Invoke(null, null);
        int redUpdates = Sandbox.UpdateConnectionCalls;
        bool[] redStates = ConnectedStates(chain);

        if (red)
        {
            RedCounts["convergenceUpdates"] = redUpdates;
            RedCounts["cellRebuilds"] = Sandbox.CellRadiusCalls;
            Check("P5 RED full N+3 rounds", redUpdates == 4 * 7, "calls=" + redUpdates);
            Check("P5 RED converges", redStates[0] && redStates[1] && redStates[2] && redStates[3], string.Join(",", redStates));
        }
        else
        {
            Check("P5 GREEN early exit", redUpdates < RedCounts["convergenceUpdates"], "red=" + RedCounts["convergenceUpdates"] + " green=" + redUpdates);
            Check("P5 GREEN same fixed point", redStates[0] && redStates[1] && redStates[2] && redStates[3], string.Join(",", redStates));
            Metric("P5 convergence UpdateConnection calls", RedCounts["convergenceUpdates"] + " -> " + redUpdates);
        }

        // ---- scoped batching: Reconnect with 3 receivers rebuilds the network once
        ClearSet(distributors);
        object hub = NewDistributor(distributorType, Harness.MapA, new IntVec3(60, 0, 60), hasConduit: true);
        AddToSet(distributors, hub);
        List<ThingWithComps> receivers = new();
        for (int i = 0; i < 3; i++)
        {
            ThingWithComps receiver = NewReceiverThing(Harness.MapA, new IntVec3(61 + i, 0, 60));
            receivers.Add(receiver);
            List<Thing> toConnect = (List<Thing>)Harness.GetField(hub, "toConnectReceivers")!;
            toConnect.Add(receiver);
        }

        if (!red)
        {
            P5LightNetworkPatch.ResetRebuildCount();
        }

        Sandbox.ResetCounters();
        reconnect.Invoke(hub, null);
        int hubUpdates = Sandbox.UpdateConnectionCalls;
        int cells = Sandbox.CellRadiusCalls;
        int registered = CountReceivers(hub);

        if (red)
        {
            RedCounts["reconnectUpdates"] = hubUpdates;
            RedCounts["reconnectCells"] = cells;
            Check("P5 RED reconnect rebuilds per receiver", hubUpdates >= 4 * 4, "updateConnection calls=" + hubUpdates);
            Check("P5 RED reconnects all receivers", registered == 3, "registered=" + registered);
        }
        else
        {
            Check("P5 GREEN one rebuild", P5LightNetworkPatch.RebuildCount == 1, "rebuilds=" + P5LightNetworkPatch.RebuildCount);
            Check("P5 GREEN single cell refresh", cells == 1, "cell calls=" + cells);
            Check("P5 GREEN far fewer rebuilds", cells < RedCounts["reconnectCells"], "red=" + RedCounts["reconnectCells"] + " green=" + cells);
            Check("P5 GREEN reconnects all receivers", registered == 3, "registered=" + registered);
            Metric("P5 Reconnect (3 receivers): UpdateConnection calls", RedCounts["reconnectUpdates"] + " -> " + hubUpdates);
            Metric("P5 Reconnect (3 receivers): cell refreshes", RedCounts["reconnectCells"] + " -> " + cells);
        }

        // ---- loopDetecter: dense DAG (no cycle) should not be re-visited exponentially
        ClearSet(distributors);
        int depth = 10;
        int width = 2;
        List<object> nodes = new();
        List<object> level = new();
        object root = NewDistributor(distributorType, Harness.MapA, new IntVec3(80, 0, 80), hasConduit: false);
        nodes.Add(root);
        level.Add(root);
        for (int d = 0; d < depth; d++)
        {
            List<object> next = new();
            for (int w = 0; w < width; w++)
            {
                object child = NewDistributor(distributorType, Harness.MapA, new IntVec3(81 + nodes.Count % 20, 0, 80), hasConduit: false);
                nodes.Add(child);
                next.Add(child);
            }

            foreach (object parent in level)
            {
                foreach (object child in next)
                {
                    AddReceivership(parent, child);
                }
            }

            level = next;
        }

        object unrelated = NewDistributor(distributorType, Harness.MapA, new IntVec3(99, 0, 99), hasConduit: false);
        Sandbox.ResetCounters();
        loopDetecter.Invoke(root, new[] { unrelated });
        int redVisits = Sandbox.LoopDetecterCalls;
        if (red)
        {
            RedCounts["loopVisits"] = redVisits;
            RedCounts["loopNodes"] = nodes.Count;
            Check("P5 RED exponential visits", redVisits > nodes.Count, "visits=" + redVisits + " nodes=" + nodes.Count);
        }
        else
        {
            Check("P5 GREEN single visit", redVisits == 1, "visits=" + redVisits);
            Check("P5 GREEN avoids exponential visits", redVisits < RedCounts["loopVisits"], "red=" + RedCounts["loopVisits"] + " green=" + redVisits);
            Metric("P5 loopDetecter visits (21-node DAG)", RedCounts["loopVisits"] + " -> " + redVisits);
        }

        // ---- loopDetecter: cycle is reported and cut, without mutating an iterated set
        ClearSet(distributors);
        object cycleA = NewDistributor(distributorType, Harness.MapA, new IntVec3(100, 0, 100), hasConduit: false);
        object cycleB = NewDistributor(distributorType, Harness.MapA, new IntVec3(101, 0, 100), hasConduit: false);
        AddReceivership(cycleA, cycleB);
        AddReceivership(cycleB, cycleA);
        Sandbox.ResetCounters();
        Exception? cycleError = Catch(() => loopDetecter.Invoke(cycleB, new[] { cycleA }));
        int cycleMessages = Sandbox.MessageCalls;
        int cycleAReceivers = CountReceivers(cycleA);
        bool cycleBStillLinked = ((IEnumerable)Harness.GetField(cycleB, "registeredReceivers")!).Cast<object>().Any();

        Check("P5 " + (red ? "RED" : "GREEN") + " cycle message", cycleMessages >= 1, "messages=" + cycleMessages);
        Check("P5 " + (red ? "RED" : "GREEN") + " cycle cut at target", cycleAReceivers == 0, "receivers=" + cycleAReceivers);
        Check("P5 " + (red ? "RED" : "GREEN") + " no exception", cycleError == null, cycleError?.GetType().Name ?? string.Empty);
        Check("P5 " + (red ? "RED" : "GREEN") + " other node untouched", cycleBStillLinked, "B should keep its receiver");

        // ---- selection overlay dedupe
        ClearSet(distributors);
        object[] selected = new object[3];
        for (int i = 0; i < selected.Length; i++)
        {
            selected[i] = NewDistributor(distributorType, Harness.MapA, new IntVec3(120 + i, 0, 120), hasConduit: false);
        }

        Harness.Selector.SelectedObjects.Clear();
        foreach (object thing in selected)
        {
            Harness.Selector.SelectedObjects.Add(((ThingComp)thing).parent);
        }

        Harness.FrameCount = 10;
        Sandbox.ResetCounters();
        foreach (object distributor in selected)
        {
            drawOverlays.Invoke(distributor, null);
        }

        int redDraws = Sandbox.DrawFieldEdgesCalls;
        if (red)
        {
            RedCounts["draws"] = redDraws;
            Check("P5 RED draws edges per selection", redDraws == 3, "draws=" + redDraws);
        }
        else
        {
            Check("P5 GREEN one edge draw per frame", redDraws == 1, "draws=" + redDraws);
            Harness.FrameCount = 11;
            Sandbox.ResetCounters();
            foreach (object distributor in selected)
            {
                drawOverlays.Invoke(distributor, null);
            }

            Check("P5 GREEN next frame draws again", Sandbox.DrawFieldEdgesCalls == 1, "draws=" + Sandbox.DrawFieldEdgesCalls);
            Metric("P5 DrawFieldEdges (3 selected)", RedCounts["draws"] + " -> " + redDraws);
        }

        Harness.Selector.SelectedObjects.Clear();
    }

    private static object NewDistributor(Type distributorType, Map map, IntVec3 position, bool hasConduit)
    {
        ThingWithComps parent = Harness.NewCompsThing(Harness.NewThingDef("QA_Distributor", typeof(Building)));
        ThingComp receiver = Harness.NewComp("ASEL.CompLightReceiver", parent);
        Harness.SetField(typeof(ThingComp), "props", receiver, Harness.NewAsel("ASEL.CompProperties_LightReceiver"));
        Harness.SetField(receiver, "cachedLightDistributors", NewList(Harness.AselType("ASEL.CompLightDistributor")));
        Harness.SetField(receiver, "distributorMotes", NewDictionary(Harness.AselType("ASEL.CompLightDistributor"), typeof(MoteDualAttached)));
        ((List<ThingComp>)Harness.GetField(parent, "comps")!).Add(receiver);

        if (hasConduit)
        {
            ThingComp conduit = Harness.NewComp("ASEL.CompLightConduit", parent);
            ((List<ThingComp>)Harness.GetField(parent, "comps")!).Add(conduit);
        }

        object distributor = Harness.NewAsel("ASEL.CompLightDistributor");
        Harness.SetField(typeof(ThingComp), "parent", distributor, parent);
        Harness.SetField(typeof(ThingComp), "props", distributor, NewProps("ASEL.CompProperties_LightDistributor"));
        Harness.SetField(distributor, "registeredReceivers", new HashSet<Thing>());
        Harness.SetField(distributor, "toConnectReceivers", new List<Thing>());
        Harness.SetField(distributor, "toConnectDistributors", NewList(Harness.AselType("ASEL.CompLightDistributor")));
        Harness.SetField(distributor, "ConnectedWithTower", hasConduit);
        ((List<ThingComp>)Harness.GetField(parent, "comps")!).Add((ThingComp)distributor);
        Harness.Place(parent, map, position);
        return distributor;
    }

    private static ThingWithComps NewReceiverThing(Map map, IntVec3 position)
    {
        ThingWithComps thing = Harness.NewCompsThing(Harness.NewThingDef("QA_Receiver", typeof(Building)));
        ThingComp receiver = Harness.NewComp("ASEL.CompLightReceiver", thing);
        Harness.SetField(typeof(ThingComp), "props", receiver, Harness.NewAsel("ASEL.CompProperties_LightReceiver"));
        Harness.SetField(receiver, "cachedLightDistributors", NewList(Harness.AselType("ASEL.CompLightDistributor")));
        Harness.SetField(receiver, "distributorMotes", NewDictionary(Harness.AselType("ASEL.CompLightDistributor"), typeof(MoteDualAttached)));
        ((List<ThingComp>)Harness.GetField(thing, "comps")!).Add(receiver);
        Harness.Place(thing, map, position);
        return thing;
    }

    /// <summary>Registers an upstream distributor in the downstream receiver's link list.</summary>
    private static void AddDependency(object distributor, object upstream)
    {
        ThingWithComps parent = ((ThingComp)distributor).parent;
        object receiver = Harness.GetComp(parent, Harness.AselType("ASEL.CompLightReceiver"))!;
        IList cached = (IList)Harness.GetField(receiver, "cachedLightDistributors")!;
        cached.Add(upstream);
    }

    /// <summary>Adds child.parent to parent.registeredReceivers (the loopDetecter graph).</summary>
    private static void AddReceivership(object parent, object child)
    {
        HashSet<Thing> receivers = (HashSet<Thing>)Harness.GetField(parent, "registeredReceivers")!;
        receivers.Add(((ThingComp)child).parent);
    }

    private static object NewProps(string typeName)
    {
        object props = Harness.NewAsel(typeName);
        Harness.SetField(props, "distributeRadius", 10f);
        return props;
    }

    private static object NewList(Type elementType) => Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;

    private static object NewDictionary(Type keyType, Type valueType) =>
        Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(keyType, valueType))!;

    private static bool[] ConnectedStates(object[] distributors)
    {
        bool[] states = new bool[distributors.Length];
        for (int i = 0; i < distributors.Length; i++)
        {
            states[i] = (bool)Harness.GetField(distributors[i], "ConnectedWithTower")!;
        }

        return states;
    }

    private static int CountReceivers(object distributor) =>
        ((IEnumerable)Harness.GetField(distributor, "registeredReceivers")!).Cast<object>().Count();

    private static void AddToSet(object set, object item)
    {
        MethodInfo add = set.GetType().GetMethod("Add", new[] { item.GetType() })
            ?? set.GetType().GetMethod("Add")!;
        add.Invoke(set, new[] { item });
    }

    private static void ClearSet(object set)
    {
        MethodInfo clear = set.GetType().GetMethod("Clear")!;
        clear.Invoke(set, null);
    }

    private static int CountSet(object set)
    {
        PropertyInfo count = set.GetType().GetProperty("Count")!;
        return (int)count.GetValue(set)!;
    }

    // ================================================================= P6

    private static void P6(bool red)
    {
        Section("P6 light damage " + (red ? "RED" : "GREEN"));
        Type damageType = Harness.AselType("ASEL.HediffComp_LightDamage");
        MethodInfo apply = Harness.InstanceMethod(damageType, "ApplyLightDamage");

        Map mapA = Harness.MapA;
        Pawn pawn = Harness.NewPawn(Harness.Player, spawn: true, mapA, new IntVec3(10, 0, 10));
        AttachLantern(pawn, 500f);

        List<Pawn> listA = (List<Pawn>)Harness.GetField(mapA.mapPawns, "pawnsSpawned")!;
        listA.Clear();
        listA.Add(pawn);
        List<Pawn> targetsA = new();
        for (int i = 0; i < 3; i++)
        {
            Pawn hostile = Harness.NewPawn(Harness.Hostile, spawn: true, mapA, new IntVec3(11 + i, 0, 10));
            targetsA.Add(hostile);
            listA.Add(hostile);
        }

        List<Pawn> listB = (List<Pawn>)Harness.GetField(Harness.MapB.mapPawns, "pawnsSpawned")!;
        listB.Clear();
        Pawn wrongMapTarget = Harness.NewPawn(Harness.Hostile, spawn: true, Harness.MapB, new IntVec3(11, 0, 10));
        listB.Add(wrongMapTarget);
        for (int i = 1; i < 3; i++)
        {
            listB.Add(Harness.NewPawn(Harness.Hostile, spawn: true, Harness.MapB, new IntVec3(11 + i, 0, 10)));
        }

        Harness.Game.currentMapIndex = 1;

        object comp = NewDamageComp(damageType, pawn, lightCost: 5f);
        Sandbox.ResetCounters();
        Exception? error = Catch(() => apply.Invoke(comp, null));
        int redLos = Sandbox.LineOfSightCalls;
        Thing? redTarget = Sandbox.LastDamagedThing;
        if (error != null)
        {
            Console.WriteLine("  diag RED error: " + error);
        }

        if (red)
        {
            RedCounts["los"] = redLos;
            Check("P6 RED runs without exception", error == null, error?.GetType().Name ?? string.Empty);
            Check("P6 RED scans wrong map (Any short-circuits: 1 + N)", redLos == 4, "los=" + redLos);
            Check("P6 RED hits pawn from Find.CurrentMap", listB.Contains((Pawn)redTarget!), "target=" + (redTarget as Pawn)?.Faction?.def.defName);
        }
        else
        {
            Check("P6 GREEN runs without exception", error == null, error?.GetType().Name ?? string.Empty);
            Check("P6 GREEN single LOS pass", redLos == 3, "los=" + redLos);
            Check("P6 GREEN removes the extra Any pass", redLos == RedCounts["los"] - 1, "red=" + RedCounts["los"] + " green=" + redLos);
            Check("P6 GREEN hits pawn on pawn.Map", targetsA.Contains((Pawn)redTarget!), "target not on pawn map");
            Check("P6 GREEN not the other map pawn", !listB.Contains((Pawn)redTarget!), "wrong map pawn hit");
            Metric("P6 LineOfSight calls (3 candidates)", RedCounts["los"] + " -> " + redLos);
        }

        if (!red)
        {
            // No current map: upstream would NRE, replacement still uses pawn.Map.
            Harness.Game.currentMapIndex = -1;
            object comp2 = NewDamageComp(damageType, pawn, lightCost: 5f);
            Sandbox.ResetCounters();
            Exception? error2 = Catch(() => apply.Invoke(comp2, null));
            Check("P6 GREEN no NRE without CurrentMap", error2 == null, error2?.GetType().Name ?? string.Empty);
            Check("P6 GREEN still damages on pawn.Map", targetsA.Contains((Pawn)Sandbox.LastDamagedThing!), "no target");

            Harness.Game.currentMapIndex = 0;
        }
    }

    private static void AttachLantern(Pawn pawn, float light)
    {
        Apparel apparel = new()
        {
            def = Harness.NewThingDef("QA_LanternApparel", typeof(Apparel)),
            thingIDNumber = Harness.NextId++,
        };
        ThingComp lantern = Harness.NewComp("ASEL.CompLightStorageLantern", apparel);
        Harness.SetField(lantern, "currentLight", light);
        Harness.SetField(typeof(ThingWithComps), "comps", apparel, new List<ThingComp> { lantern });

        pawn.apparel = new Pawn_ApparelTracker(pawn);
        pawn.apparel.WornApparel.Add(apparel);
    }

    private static object NewDamageComp(Type damageType, Pawn pawn, float lightCost)
    {
        object comp = Harness.NewAsel("ASEL.HediffComp_LightDamage");
        HediffWithComps parent = new() { pawn = pawn };
        Harness.SetField(typeof(HediffComp), "parent", comp, parent);
        pawn.health.hediffSet.hediffs.Add(parent);

        object props = Harness.NewAsel("ASEL.HediffCompProperties_LightDamage");
        Harness.SetField(props, "effectRadius", 20f);
        Harness.SetField(props, "damageAmount", 10f);
        Harness.SetField(props, "lightCost", lightCost);
        Harness.SetField(props, "armorPenetration", 0.5f);
        Harness.SetField(props, "sourceOffset", Vector3.zero);
        Harness.SetField(props, "BeamEffect", Harness.NewThingDef("QA_Beam", typeof(MoteDualAttached)));
        Harness.SetField(props, "impactEffecter", NewEffecterDef("QA_Impact"));
        Harness.SetField(props, "sourceEffecter", NewEffecterDef("QA_Source"));
        Harness.SetField(props, "sparkEffecter", NewEffecterDef("QA_Spark"));
        Harness.SetField(typeof(HediffComp), "props", comp, props);
        Harness.SetField(comp, "EB", new DamageDef { defName = "QA_LightBurn" });
        return comp;
    }

    private static EffecterDef NewEffecterDef(string name) => new()
    {
        defName = name,
        children = new List<SubEffecterDef>(),
    };

    // ================================================================= regressions

    /// <summary>Out-of-order overlay call and a multi-path cycle must each behave once.</summary>
    private static void P5Regression()
    {
        Section("P5 out-of-order overlays + multi-path loop");
        Type distributorType = Harness.AselType("ASEL.CompLightDistributor");
        Type componentType = Harness.AselType("ASEL.ASELComponent");
        MethodInfo drawOverlays = Harness.InstanceMethod(distributorType, "PostDrawExtraSelectionOverlays");
        MethodInfo loopDetecter = Harness.InstanceMethod(distributorType, "loopDetecter", distributorType);

        object distributors = Harness.GetStatic(componentType, "Distributors")!;
        ClearSet(distributors);

        object[] selected = new object[3];
        for (int i = 0; i < selected.Length; i++)
        {
            selected[i] = NewDistributor(distributorType, Harness.MapA, new IntVec3(140 + i, 0, 140), hasConduit: false);
        }

        Harness.Selector.SelectedObjects.Clear();
        foreach (object thing in selected)
        {
            Harness.Selector.SelectedObjects.Add(((ThingComp)thing).parent);
        }

        Harness.FrameCount = 20;
        Sandbox.ResetCounters();
        drawOverlays.Invoke(selected[1], null);
        drawOverlays.Invoke(selected[0], null);
        Check("P5 out-of-order overlay draws once", Sandbox.DrawFieldEdgesCalls == 1, "draws=" + Sandbox.DrawFieldEdgesCalls);
        Metric("P5 out-of-order overlay DrawFieldEdges", Sandbox.DrawFieldEdgesCalls);
        Harness.Selector.SelectedObjects.Clear();

        object root = NewDistributor(distributorType, Harness.MapA, new IntVec3(150, 0, 150), hasConduit: false);
        object branchA = NewDistributor(distributorType, Harness.MapA, new IntVec3(151, 0, 150), hasConduit: false);
        object branchB = NewDistributor(distributorType, Harness.MapA, new IntVec3(152, 0, 150), hasConduit: false);
        object target = NewDistributor(distributorType, Harness.MapA, new IntVec3(153, 0, 150), hasConduit: false);
        object leaf = NewDistributor(distributorType, Harness.MapA, new IntVec3(154, 0, 150), hasConduit: false);
        AddReceivership(root, branchA);
        AddReceivership(root, branchB);
        AddReceivership(branchA, target);
        AddReceivership(branchB, target);
        AddReceivership(target, leaf);

        Sandbox.ResetCounters();
        Exception? error = Catch(() => loopDetecter.Invoke(root, new[] { target }));
        Check("P5 multi-path loop one message", Sandbox.MessageCalls == 1, "messages=" + Sandbox.MessageCalls);
        Check("P5 multi-path loop cut", CountReceivers(target) == 0, "receivers=" + CountReceivers(target));
        Check("P5 multi-path loop no exception", error == null, error?.GetType().Name ?? string.Empty);
        Metric("P5 multi-path loop messages", Sandbox.MessageCalls);
    }

    /// <summary>Switching saves must drop old registries before any read; fonts prune on read.</summary>
    private static void CrossGameRegression()
    {
        Section("P2/P3 cross-game isolation + font prune");
        Game original = Harness.Game;

        FormatorRegistry.Clear();
        BaptismalFontRegistry.Clear();

        Type formatorType = Harness.AselType("ASEL.Building_ConstructFormator");
        Type producerType = Harness.AselType("ASEL.Building_MonolynProducer");
        FieldInfo recipeField = AccessTools.Field(producerType, "recipe")!;
        FieldInfo tunedToField = AccessTools.Field(Harness.AselType("ASEL.CompFormatorOverseer"), "tunedTo")!;
        FieldInfo thingField = AccessTools.Field(Harness.AselType("ASEL.MonolynRecipeDef"), "thing")!;

        Pawn mech = Harness.NewPawn(Harness.Player);
        ThingDef product = Harness.NewThingDef("QA_CrossGameProduct", typeof(ThingWithComps));
        object recipe = Harness.NewAsel("ASEL.MonolynRecipeDef");
        thingField.SetValue(recipe, product);
        ThingWithComps formator = NewFormator(formatorType, recipeField, tunedToField, Harness.MapA, mech, recipe, 40);
        Harness.MapA.listerBuildings.allBuildingsColonist.Add((Building)formator);
        P2MechProductionPatch.SpawnSetupPostfix(formator);

        object font = NewFont(Harness.AselType("ASEL.Building_BaptismalFont"), Harness.MapA, insufficientLight: true, offset: 41);
        P3BaptismalAlertPatch.SpawnSetupPostfix((Thing)font);

        Check("P2/P3 cross-game setup registered",
            FormatorRegistry.Entries.Count == 1 && BaptismalFontRegistry.Entries.Count == 1,
            "formators=" + FormatorRegistry.Entries.Count + " fonts=" + BaptismalFontRegistry.Entries.Count);

        Game gameB = Harness.NewGame(Harness.Player);
        try
        {
            Current.Game = gameB;

            Type utility = Harness.AselType("ASEL.MonolynUtility");
            float ghostCount = (float)Harness.InvokeStatic(utility, "ActiveMechProductionCount", mech)!;
            List<ThingDef> ghostList = (List<ThingDef>)Harness.InvokeStatic(utility, "ActiveMechProduction", mech)!;
            Check("P2 cross-game query empty", Nearly(ghostCount, 0f) && ghostList.Count == 0,
                "count=" + ghostCount + " list=" + ghostList.Count);
            Check("P2 cross-game registry cleared", FormatorRegistry.Entries.Count == 0,
                "entries=" + FormatorRegistry.Entries.Count);

            Alert alert = (Alert)Harness.NewAsel("ASEL.Alert_insufficientLight");
            Harness.SetField(alert, "insufficientLightResult", new List<Thing>());
            PropertyInfo fontGetter = Harness.Property(Harness.AselType("ASEL.Alert_insufficientLight"), "InsufficientFont");
            List<Thing> ghostFonts = (List<Thing>)fontGetter.GetValue(alert)!;
            AlertReport report = alert.GetReport();
            Check("P3 cross-game alert empty", ghostFonts.Count == 0 && !report.active,
                "fonts=" + ghostFonts.Count + " active=" + report.active);
            Check("P3 cross-game registry cleared", BaptismalFontRegistry.Entries.Count == 0,
                "entries=" + BaptismalFontRegistry.Entries.Count);

            object fontB = NewFont(Harness.AselType("ASEL.Building_BaptismalFont"), gameB.Maps[0], insufficientLight: true, offset: 42);
            P3BaptismalAlertPatch.SpawnSetupPostfix((Thing)fontB);
            ghostFonts = (List<Thing>)fontGetter.GetValue(alert)!;
            Check("P3 game-B font visible", ghostFonts.Count == 1, "fonts=" + ghostFonts.Count);

            Harness.Discard((Thing)fontB);
            ghostFonts = (List<Thing>)fontGetter.GetValue(alert)!;
            Check("P3 discarded font pruned", ghostFonts.Count == 0 && BaptismalFontRegistry.Entries.Count == 0,
                "fonts=" + ghostFonts.Count + " entries=" + BaptismalFontRegistry.Entries.Count);
            Metric("P3 prune-on-read discarded font entries", BaptismalFontRegistry.Entries.Count);
        }
        finally
        {
            Current.Game = original;
        }
    }

    /// <summary>Off-map SetFaction cannot build relations; Pawn.SpawnSetup must finish the job.</summary>
    private static void P4SpawnRegression()
    {
        Section("P4 off-map spawn kinship");
        Type harmonyPatches = Harness.AselType("ASEL.HarmonyPatches");
        MethodInfo setFactionPostfix = Harness.StaticMethod(harmonyPatches, "SetFaction_Postfix", typeof(Pawn));
        GeneDef gene = (GeneDef)Harness.GetStatic(Harness.AselType("ASEL.MNGeneDefOf"), "UnitaryCohesion")!;
        PawnRelationDef relation = Harness.Consanguinity;

        Pawn existing = Harness.NewPawn(Harness.Player, spawn: true, Harness.MapA, new IntVec3(30, 0, 30));
        Harness.AddGene(existing, gene, active: true);
        List<Pawn> spawned = (List<Pawn>)Harness.GetField(Harness.MapA.mapPawns, "pawnsSpawned")!;
        spawned.Clear();
        spawned.Add(existing);

        Pawn arriving = Harness.NewPawn(Harness.Player);
        Harness.AddGene(arriving, gene, active: true);

        Sandbox.ResetCounters();
        Exception? setFactionError = Catch(() => setFactionPostfix.Invoke(null, new object?[] { arriving }));
        int setFactionScans = Sandbox.AllMapsFreeColonistsCalls;
        Check("P4 off-map SetFaction gate passes", P4KinPatch.SetFactionPostfixPrefix(arriving), "gate returned false");
        Check("P4 off-map SetFaction runs UpdateKin", setFactionScans == 1,
            "scans=" + setFactionScans + " err=" + setFactionError?.GetType().Name);
        Check("P4 off-map no relation yet",
            !arriving.relations.DirectRelationExists(relation, existing) && !existing.relations.DirectRelationExists(relation, arriving),
            "relation built without a map");

        Harness.Place(arriving, Harness.MapA, new IntVec3(31, 0, 30));
        spawned.Add(arriving);
        P4KinPatch.PawnSpawnSetupPostfix(arriving, false);

        Check("P4 spawn builds arriving -> existing", arriving.relations.DirectRelationExists(relation, existing), "missing");
        Check("P4 spawn builds existing -> arriving", existing.relations.DirectRelationExists(relation, arriving), "missing");
        Check("P4 spawn relation count", arriving.relations.DirectRelations.Count == 1,
            "count=" + arriving.relations.DirectRelations.Count);

        P4KinPatch.PawnSpawnSetupPostfix(arriving, false);
        Check("P4 spawn idempotent", arriving.relations.DirectRelations.Count == 1,
            "count=" + arriving.relations.DirectRelations.Count);

        Pawn hostile = Harness.NewPawn(Harness.Hostile, spawn: true, Harness.MapA, new IntVec3(32, 0, 30));
        Harness.AddGene(hostile, gene, active: true);
        spawned.Add(hostile);
        Sandbox.ResetCounters();
        P4KinPatch.PawnSpawnSetupPostfix(hostile, false);
        Check("P4 hostile spawn does not update", Sandbox.AllMapsFreeColonistsCalls == 0 && hostile.relations.DirectRelations.Count == 0,
            "scans=" + Sandbox.AllMapsFreeColonistsCalls + " relations=" + hostile.relations.DirectRelations.Count);

        Pawn plain = Harness.NewPawn(Harness.Player, spawn: true, Harness.MapA, new IntVec3(33, 0, 30));
        spawned.Add(plain);
        Sandbox.ResetCounters();
        P4KinPatch.PawnSpawnSetupPostfix(plain, false);
        Check("P4 no-gene spawn does not update", Sandbox.UpdateKinCalls == 0 && plain.relations.DirectRelations.Count == 0,
            "calls=" + Sandbox.UpdateKinCalls + " relations=" + plain.relations.DirectRelations.Count);

        MethodInfo spawnSetup = Harness.InstanceMethod(typeof(Pawn), "SpawnSetup", typeof(Map), typeof(bool));
        Check("P4 SpawnSetup patch attached", HasPostfix(spawnSetup, typeof(P4KinPatch)), "postfix missing");
    }

    /// <summary>Empty visuals defs must not block the hediff/light tail; multi-candidate uses one RNG.</summary>
    private static void P6TailRegression()
    {
        Section("P6 empty-def tails + single RNG");
        Type damageType = Harness.AselType("ASEL.HediffComp_LightDamage");
        MethodInfo apply = Harness.InstanceMethod(damageType, "ApplyLightDamage");
        Map map = Harness.MapA;
        List<Pawn> spawned = (List<Pawn>)Harness.GetField(map.mapPawns, "pawnsSpawned")!;

        // 1) no candidate + BeamEffect null + non-player -> hediff removed, no damage.
        Pawn hostile = Harness.NewPawn(Harness.Hostile, spawn: true, map, new IntVec3(50, 0, 50));
        AttachLantern(hostile, 500f);
        spawned.Clear();
        spawned.Add(hostile);
        object comp = NewDamageComp(damageType, hostile, 5f);
        Harness.SetField(Harness.GetField(comp, "props")!, "BeamEffect", null);
        HediffWithComps parent = (HediffWithComps)Harness.GetField(comp, "parent")!;
        Sandbox.ResetCounters();
        Exception? error = Catch(() => apply.Invoke(comp, null));
        Check("P6 null-def no-candidate hostile no throw", error == null, error?.GetType().Name ?? string.Empty);
        Check("P6 null-def no-candidate hostile removes hediff", !hostile.health.hediffSet.hediffs.Contains(parent), "hediff still present");
        Check("P6 null-def no-candidate hostile no damage", Sandbox.TakeDamageCalls == 0, "damage=" + Sandbox.TakeDamageCalls);

        // 2) no candidate + BeamEffect null + player -> -5 light.
        Pawn player = Harness.NewPawn(Harness.Player, spawn: true, map, new IntVec3(51, 0, 50));
        AttachLantern(player, 500f);
        spawned.Clear();
        spawned.Add(player);
        object comp2 = NewDamageComp(damageType, player, 5f);
        Harness.SetField(Harness.GetField(comp2, "props")!, "BeamEffect", null);
        Sandbox.ResetCounters();
        Exception? error2 = Catch(() => apply.Invoke(comp2, null));
        float light2 = LanternLight(player);
        Check("P6 null-def no-candidate player no throw", error2 == null, error2?.GetType().Name ?? string.Empty);
        Check("P6 null-def no-candidate player -5 light", Nearly(light2, 495f), "light=" + light2);
        Check("P6 null-def no-candidate player no damage", Sandbox.TakeDamageCalls == 0, "damage=" + Sandbox.TakeDamageCalls);

        // 3) candidate + BeamEffect null -> skip effects/damage, still -5.
        Pawn player3 = Harness.NewPawn(Harness.Player, spawn: true, map, new IntVec3(52, 0, 50));
        AttachLantern(player3, 500f);
        Pawn target = Harness.NewPawn(Harness.Hostile, spawn: true, map, new IntVec3(53, 0, 50));
        spawned.Clear();
        spawned.Add(player3);
        spawned.Add(target);
        object comp3 = NewDamageComp(damageType, player3, 5f);
        Harness.SetField(Harness.GetField(comp3, "props")!, "BeamEffect", null);
        Sandbox.ResetCounters();
        Exception? error3 = Catch(() => apply.Invoke(comp3, null));
        float light3 = LanternLight(player3);
        Check("P6 null-def with candidate no throw", error3 == null, error3?.GetType().Name ?? string.Empty);
        Check("P6 null-def with candidate no damage", Sandbox.TakeDamageCalls == 0, "damage=" + Sandbox.TakeDamageCalls);
        Check("P6 null-def with candidate -5 light", Nearly(light3, 495f), "light=" + light3);

        // 4) multi-candidate -> exactly one LOS pass and at most one RNG draw.
        Pawn player4 = Harness.NewPawn(Harness.Player, spawn: true, map, new IntVec3(60, 0, 50));
        AttachLantern(player4, 500f);
        List<Pawn> targets = new();
        spawned.Clear();
        spawned.Add(player4);
        for (int i = 0; i < 3; i++)
        {
            Pawn target4 = Harness.NewPawn(Harness.Hostile, spawn: true, map, new IntVec3(61 + i, 0, 50));
            targets.Add(target4);
            spawned.Add(target4);
        }

        object comp4 = NewDamageComp(damageType, player4, 5f);
        P6LightDamagePatch.ResetCandidateDraws();
        Sandbox.ResetCounters();
        Exception? error4 = Catch(() => apply.Invoke(comp4, null));
        Check("P6 multi-candidate no throw", error4 == null, error4?.GetType().Name ?? string.Empty);
        Check("P6 multi-candidate single LOS pass", Sandbox.LineOfSightCalls == 3, "los=" + Sandbox.LineOfSightCalls);
        Check("P6 multi-candidate one RNG draw", P6LightDamagePatch.CandidateDraws == 1, "rng=" + P6LightDamagePatch.CandidateDraws);
        Check("P6 multi-candidate damage applied", Sandbox.TakeDamageCalls == 2, "damage=" + Sandbox.TakeDamageCalls);
        Check("P6 multi-candidate target on pawn map", targets.Contains((Pawn)Sandbox.LastDamagedThing!), "unexpected target");
        Metric("P6 multi-candidate LOS / RNG", Sandbox.LineOfSightCalls + " / " + P6LightDamagePatch.CandidateDraws);
    }

    private static float LanternLight(Pawn pawn)
    {
        ThingComp lantern = (ThingComp)Harness.GetComp(pawn.apparel!.WornApparel[0], Harness.AselType("ASEL.CompLightStorageLantern"))!;
        return (float)Harness.GetField(lantern, "currentLight")!;
    }

    private static bool HasPostfix(MethodInfo method, Type declaringType)
    {
        Patches? info = Harmony.GetPatchInfo(method);
        if (info == null)
        {
            return false;
        }

        foreach (Patch patch in info.Postfixes)
        {
            if (patch.PatchMethod.DeclaringType == declaringType)
            {
                return true;
            }
        }

        return false;
    }

    // ================================================================= drift

    private static void Drift()
    {
        Section("fail-closed contract drift");
        Harmony harmony = new("whitegiver.monolyn.perffix.driver.drift");
        int skipped = MonolynPerfFix.InstallModule(harmony, "P3 simulated drift", contractOk: false, P3BaptismalAlertPatch.Install);
        Check("drift module skipped", skipped == 0, "installed=" + skipped);

        int installed = MonolynPerfFix.InstallModule(harmony, "P1 re-install", contractOk: true, P1StatCachePatch.Install);
        Check("other modules still install after a drift skip", installed == 1, "installed=" + installed);
    }

    // ================================================================= helpers

    private static object NewThingLike(string typeName, ThingDef def)
    {
        object thing = Harness.NewAsel(typeName);
        Harness.SetField(typeof(Thing), "def", thing, def);
        Harness.SetField(typeof(Thing), "thingIDNumber", thing, Harness.NextId++);
        Harness.SetField(typeof(ThingWithComps), "comps", thing, new List<ThingComp>());
        return thing;
    }

    private static StatDef MiscStat(string name) =>
        (StatDef)Harness.GetStatic(Harness.AselType("ASEL.MNMiscDefOf"), name)!;

    private static string Names(IEnumerable<ThingDef> defs) =>
        string.Join(",", defs.Select(def => def?.defName ?? "null"));

    private static bool Nearly(float a, float b) => Math.Abs(a - b) < 0.0001f;

    private static Exception? Catch(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (TargetInvocationException exception)
        {
            return exception.InnerException ?? exception;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static void Section(string name) => Console.WriteLine("\n[" + name + "]");

    private static void Metric(string name, object value) => Metrics.Add(name + ": " + value);

    private static void Check(string name, bool condition, string detail)
    {
        if (condition)
        {
            passed++;
            Console.WriteLine("  PASS " + name);
            return;
        }

        Failures.Add(name + (string.IsNullOrEmpty(detail) ? string.Empty : " :: " + detail));
        Console.WriteLine("  FAIL " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " :: " + detail));
    }
}
