using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using UFRecipes;
using Verse;
using WhiteGiver.UFLI.DropProductAtFeet;

/// <summary>
/// Offline RED/GREEN harness. The real bound Assembly-CSharp/UFRecipes bodies run; only
/// platform seams (map registration, faction/home-area, gizmo panel, translation, Scribe
/// paths) are stubbed so the chain is executable without a game window.
/// </summary>
internal static class Driver
{
    private const BindingFlags StaticAny = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags InstanceAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const string ValidationHarmonyId = "validation.ufli.dropproductatfeet";

    private sealed record Placement(Thing Product, IntVec3 Center, ThingPlaceMode Mode);

    private static readonly List<string> Messages = new();
    private static readonly List<Placement> Placements = new();
    private static Faction? playerFaction;
    private static Game game = null!;
    private static Map map = null!;
    private static Pawn worker = null!;
    private static Thing? nextRecipeProduct;
    private static BillRepeatModeDef? repeatCountMode;
    private static int pauseCalls;
    private static int placementAttempts;
    private static int autoOutputCalls;
    private static bool failPlacements;
    private static int checks;

    public static void Run(string mode)
    {
        Assembly gameAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(
            Path.Combine(Bootstrap.Bound, "Assembly-CSharp.dll"));
        Assembly ufli = AssemblyLoadContext.Default.LoadFromAssemblyPath(
            Path.Combine(Bootstrap.Bound, "UFRecipes.dll"));
        Check(gameAssembly.GetType("UFRecipes.Building_SuperWorkbench") == null,
            "UFLI types unexpectedly came from Assembly-CSharp.");
        Check(ufli.GetType("UFRecipes.Building_SuperWorkbench") != null,
            "Real UFRecipes.Building_SuperWorkbench was not loaded.");
        Check(ReferenceEquals(typeof(Building_SuperWorkbench).Assembly, ufli),
            "Use one real UFRecipes assembly in the default load context.");

        HookLog();
        SetupFakeRimWorldPaths();
        SetupPrefs();
        NewWorld();
        Harmony qa = new(ValidationHarmonyId + "." + mode);
        PatchValidationSeams(qa, ufli);
        AddMod("kindseal.ufli", ufli);
        AddMod("whitegiver.ufli.dropproductatfeet", typeof(DropProductAtFeet).Assembly);

        if (mode == "red") Red(ufli);
        else Green(ufli);

        Finish(mode);
    }

    private static void Red(Assembly ufli)
    {
        MethodInfo deliver = DeliverMethod(ufli);
        Check(Harmony.GetPatchInfo(deliver)?.Owners.Contains(DropProductAtFeet.HarmonyId) != true,
            "RED must run the original, unpatched DeliverProduct.");

        Building_SuperWorkbench bench = NewBench(map);
        RemoteCrate crate = NewRemoteCrate(map);
        ThingDef productDef = NewProductDef("UFLIDPAF_RedProduct");
        SeedRemoteStock(crate, NewProduct(productDef));
        Thing storable = NewProduct(productDef);
        BufferPending(bench, storable);

        DeliverProduct(bench, storable);

        Check(PendingCount(bench) == 0, "RED: original DeliverProduct left storable product in PendingProducts.");
        Check(storable.Destroyed, "RED: original remote stack merge should consume the source product.");
        Check(crate.AcceptCalls == 1, $"RED: remote IHaulDestination.Accepts calls={crate.AcceptCalls}, expected 1.");
        Check(crate.Contents.Count == 1 && crate.Contents[0].stackCount == 2,
            "RED: product was not merged into the remote crate's real ThingOwner.");
        Check(Placements.Count == 0, "RED: original remote delivery unexpectedly fell back to GenPlace near the bench.");

        // UFLI 2026-12-13: an unstorable product is routed directly into PlaceProductNear.
        ThingDef unstorableDef = NewProductDef("UFLIDPAF_RedUnstorable", storable: false);
        Thing unstorable = NewProduct(unstorableDef);
        Check(!unstorable.def.EverStorable(false), "RED: fixture product must be EverStorable(false).");
        BufferPending(bench, unstorable);
        int attemptsBefore = placementAttempts;

        DeliverProduct(bench, unstorable);

        Check(PendingCount(bench) == 0,
            "RED: 2026-12-13 DeliverProduct must drain an unstorable product via PlaceProductNear.");
        Check(unstorable.Spawned && ReferenceEquals(unstorable.Map, map),
            "RED: unstorable product was not placed by PlaceProductNear.");
        Check(crate.AcceptCalls == 1 && crate.Contents[0].stackCount == 2,
            "RED: unstorable product incorrectly touched remote storage.");
        Check(placementAttempts == attemptsBefore + 1 && Placements.Count == 1,
            "RED: unstorable product must take exactly one PlaceProductNear attempt.");
        Check(Placements[0].Mode == ThingPlaceMode.Near && Placements[0].Center == bench.InteractionCell,
            "RED: unstorable product must be placed Near the printer InteractionCell.");

        Console.WriteLine("RED: original DeliverProduct used AllHaulDestinationsListInPriorityOrder for storable " +
                          $"products (remoteAccepts={crate.AcceptCalls}, remoteStack={crate.Contents[0].stackCount}), " +
                          "and PlaceProductNear for unstorable products.");
    }

    private static void Green(Assembly ufli)
    {
        Type benchType = typeof(Building_SuperWorkbench);
        MethodInfo deliver = DeliverMethod(ufli);
        MethodInfo near = benchType.GetMethod("PlaceProductNear", InstanceAny, null, new[] { typeof(Thing) }, null)!;
        MethodInfo gizmos = benchType.GetMethod("GetGizmos", InstanceAny, null, Type.EmptyTypes, null)!;

        Check(typeof(DropProductAtFeet).Assembly.GetReferencedAssemblies()
                .All(reference => reference.Name != "UFRecipes"),
            "GREEN: sidecar must not hard-reference UFRecipes.");
        Check(typeof(Building).IsAssignableFrom(benchType),
            "GREEN: real Building_SuperWorkbench must derive from Verse.Building for __instance binding.");

        var settings = new DropProductAtFeetSettings();
        Check(settings.dropAtFeet, "GREEN: dropAtFeet default must be true.");
        SetModSettings(settings);
        AttachFakeMod(settings);

        DropProductAtFeet.Apply();
        DropProductAtFeet.Apply();

        Patches? deliverPatches = Harmony.GetPatchInfo(deliver);
        Check(deliverPatches != null && deliverPatches.Owners.Contains(DropProductAtFeet.HarmonyId),
            "GREEN: DeliverProduct was not patched by " + DropProductAtFeet.HarmonyId + ".");
        Check(deliverPatches!.Prefixes.Count(patch => patch.owner == DropProductAtFeet.HarmonyId) == 1,
            "GREEN: repeated Apply must register exactly one DeliverProduct prefix.");
        Patches? gizmoPatches = Harmony.GetPatchInfo(gizmos);
        Check(gizmoPatches != null
              && gizmoPatches.Postfixes.Count(patch => patch.owner == DropProductAtFeet.HarmonyId) == 1,
            "GREEN: repeated Apply must register exactly one GetGizmos postfix.");
        Check(Harmony.GetPatchInfo(near)?.Owners.Contains(DropProductAtFeet.HarmonyId) != true,
            "GREEN: PlaceProductNear must not be patched.");
        Check(Messages.Any(message => message.Contains("Patched UFRecipes.Building_SuperWorkbench.DeliverProduct",
                StringComparison.Ordinal)),
            "GREEN: expected a successful patch log message.");

        Building_SuperWorkbench bench = NewBench(map);
        AttachAutoOutput(bench);
        RemoteCrate crate = NewRemoteCrate(map);
        ThingDef productDef = NewProductDef("UFLIDPAF_GreenProduct");
        SeedRemoteStock(crate, NewProduct(productDef));

        // 1. Default ON: storable product drops near InteractionCell and never touches storage.
        Thing nearProduct = NewProduct(productDef);
        BufferPending(bench, nearProduct);
        int attemptsBefore = placementAttempts;
        DeliverProduct(bench, nearProduct);
        Check(PendingCount(bench) == 0, "GREEN: drop-at-feet DeliverProduct left product in PendingProducts.");
        Check(nearProduct.Spawned && !nearProduct.Destroyed && ReferenceEquals(nearProduct.Map, map),
            "GREEN: near product is not spawned on the bench map.");
        Check(crate.AcceptCalls == 0 && crate.Contents[0].stackCount == 1,
            "GREEN: drop-at-feet still touched the remote crate.");
        Check(autoOutputCalls == 0,
            "GREEN: drop-at-feet still called Comp_UFAutoOutput.TryAccept.");
        Check(placementAttempts == attemptsBefore + 1 && Placements.Count == 1,
            $"GREEN: expected one near placement, got {Placements.Count}.");
        Check(Placements[0].Mode == ThingPlaceMode.Near,
            $"GREEN: placement mode was {Placements[0].Mode}, expected Near.");
        Check(Placements[0].Center == bench.InteractionCell,
            $"GREEN: placement center {Placements[0].Center} != InteractionCell {bench.InteractionCell}.");

        // 2. Unstorable products follow the same feet path as upstream.
        ThingDef unstorableDef = NewProductDef("UFLIDPAF_GreenUnstorable", storable: false);
        Thing unstorable = NewProduct(unstorableDef);
        Check(!unstorable.def.EverStorable(false), "GREEN: fixture product must be EverStorable(false).");
        BufferPending(bench, unstorable);
        attemptsBefore = placementAttempts;
        DeliverProduct(bench, unstorable);
        Check(PendingCount(bench) == 0,
            "GREEN: unstorable product must drain through PlaceProductNear.");
        Check(unstorable.Spawned && crate.AcceptCalls == 0,
            "GREEN: unstorable product must spawn near the bench without touching storage.");
        Check(placementAttempts == attemptsBefore + 1 && Placements.Count == 2,
            "GREEN: unstorable product must produce exactly one near placement.");

        // 3. Identity guards remain effective and never touch storage or GenPlace.
        DeliverProduct(bench, null!);
        Thing destroyed = NewProduct(productDef);
        typeof(Thing).GetField("mapIndexOrState", InstanceAny)!.SetValue(destroyed, (sbyte)-2);
        DeliverProduct(bench, destroyed);
        Building_SuperWorkbench unmappedBench = NewBench(null);
        DeliverProduct(unmappedBench, NewProduct(productDef));
        Check(Placements.Count == 2 && crate.AcceptCalls == 0 && placementAttempts == attemptsBefore + 1,
            "GREEN: a guarded delivery unexpectedly touched storage or GenPlace.");

        // 4. The setting is read for every delivery, not cached at patch time.
        settings.dropAtFeet = false;
        Thing originalProduct = NewProduct(productDef);
        BufferPending(bench, originalProduct);
        DeliverProduct(bench, originalProduct);
        Check(PendingCount(bench) == 0 && originalProduct.Destroyed,
            "GREEN: disabling the toggle did not restore original remote-container delivery.");
        Check(crate.AcceptCalls == 1 && crate.Contents[0].stackCount == 2 && Placements.Count == 2,
            "GREEN: disabled mode did not use the original remote path exactly once.");
        Check(autoOutputCalls == 1,
            "GREEN: disabled mode must consult Comp_UFAutoOutput exactly once before remote storage.");

        settings.dropAtFeet = true;
        Thing nearAgain = NewProduct(productDef);
        BufferPending(bench, nearAgain);
        DeliverProduct(bench, nearAgain);
        Check(PendingCount(bench) == 0 && nearAgain.Spawned,
            "GREEN: re-enabling the toggle did not immediately restore near delivery.");
        Check(crate.AcceptCalls == 1 && Placements.Count == 3 && autoOutputCalls == 1,
            "GREEN: re-enabled mode unexpectedly touched remote storage, Comp_UFAutoOutput or missed GenPlace.");

        // 5. A failed placement leaves the product owned by PendingProducts and unspawned.
        failPlacements = true;
        Thing unplaceable = NewProduct(productDef);
        BufferPending(bench, unplaceable);
        attemptsBefore = placementAttempts;
        DeliverProduct(bench, unplaceable);
        failPlacements = false;
        Check(PendingCount(bench) == 1 && ReferenceEquals(unplaceable.holdingOwner, PendingProducts(bench)),
            "GREEN: failed PlaceProductNear must leave the product retained in PendingProducts.");
        Check(!unplaceable.Spawned && !unplaceable.Destroyed,
            "GREEN: failed placement must leave the product unspawned and intact.");
        Check(placementAttempts == attemptsBefore + 1,
            "GREEN: failed placement must still attempt exactly one GenPlace call.");
        PendingProducts(bench).Remove(unplaceable);

        // 6. Real Produce buffers products, then DrainPendingProducts places them at the feet.
        VerifyNormalProduce(bench, productDef);
        VerifyFreeCraftProduce(ufli, bench, productDef);

        // 7. Failed drain retains the product, and a later successful drain loses nothing.
        VerifyFailedDrainRetention(bench, productDef);

        // 8. Real GetGizmos through the Harmony postfix, plus direct postfix edges.
        settings.dropAtFeet = false;
        List<Gizmo> live = GetLiveGizmos();
        Command_Toggle toggle = live.OfType<Command_Toggle>().Single(gizmo =>
            gizmo.defaultLabel == "UFLIDropAtFeet.GizmoLabel");
        Check(!toggle.isActive(), "GREEN: gizmo must start inactive while the setting is off.");
        toggle.toggleAction();
        Check(settings.dropAtFeet && toggle.isActive(),
            "GREEN: clicking the gizmo must immediately enable feet delivery.");
        toggle.toggleAction();
        Check(!settings.dropAtFeet && !toggle.isActive(),
            "GREEN: clicking the gizmo again must immediately disable feet delivery.");

        UFLIDropProductAtFeetMod.Settings = null;
        Command_Toggle detached = DropProductAtFeet.GetGizmosPostfix(Array.Empty<Gizmo>())
            .OfType<Command_Toggle>().Single();
        Check(detached.isActive(), "GREEN: Settings==null must fall back to the enabled default.");
        detached.toggleAction();
        Check(UFLIDropProductAtFeetMod.Settings == null, "GREEN: Settings==null toggle must not throw.");
        UFLIDropProductAtFeetMod.Settings = settings;
        settings.dropAtFeet = true;

        // 9. Scribe persistence round-trip, including the missing-key default.
        VerifySettingsRoundTrip();

        Check(pauseCalls == 0, $"GREEN: EnterPause was called {pauseCalls} time(s).");
        Check(!Messages.Any(message => message.StartsWith("ERROR: [UFRecipes]", StringComparison.Ordinal) ||
                                       message.StartsWith("ERROR: [UFLI Drop Product At Feet]", StringComparison.Ordinal)),
            "GREEN: unexpected UFLI/patch error: " + string.Join("\n", Messages));

        Console.WriteLine("GREEN: drop-at-feet used real PlaceProductNear -> GenPlace(Near, InteractionCell), " +
                          "skipped remote storage; off/on switching restored each mode immediately; " +
                          "storable and unstorable products both followed the 2026-12-13 upstream path.");
        Console.WriteLine($"GREEN: Produce + DrainPendingProducts and FreeCraft + DrainPendingProducts succeeded; " +
                          $"EnterPause={pauseCalls}, totalNearPlacements={Placements.Count}, checks={checks}.");
    }

    private static void VerifyNormalProduce(Building_SuperWorkbench bench, ThingDef productDef)
    {
        RecipeDef recipe = NewRecipe(productDef);
        AssignActiveBill(bench, NewBill(recipe));
        nextRecipeProduct = NewProduct(productDef);
        int placementsBefore = Placements.Count;

        bench.Produce(worker);

        Check(PendingCount(bench) == 1,
            "GREEN: Produce must buffer exactly one product before delivery. " +
            $"fault={ProductionFault(bench)}, paused={bench.paused}, billNull={bench.activeBill == null}, " +
            $"messages={string.Join(" | ", Messages)}");
        Check(Placements.Count == placementsBefore, "GREEN: Produce must not deliver before DrainPendingProducts.");
        Check(bench.activeBill == null && !bench.paused,
            "GREEN: Produce paused or failed to finish after a successful buffer.");

        DrainPendingProducts(bench);

        Check(PendingCount(bench) == 0, "GREEN: DrainPendingProducts left buffered products after success.");
        Check(nextRecipeProduct.Spawned && ReferenceEquals(nextRecipeProduct.Map, map),
            "GREEN: drained product was not spawned on the bench map.");
        Check(Placements.Count == placementsBefore + 1,
            "GREEN: DrainPendingProducts did not execute exactly one near delivery.");
        Check(Placements[^1].Mode == ThingPlaceMode.Near &&
              Placements[^1].Center == bench.InteractionCell,
            "GREEN: drained product was not placed Near the printer InteractionCell.");
        Check(!ProductionFault(bench), "GREEN: Produce set productionFault on a successful normal run: " +
                                       string.Join(" | ", Messages));
    }

    private static void VerifyFreeCraftProduce(Assembly ufli, Building_SuperWorkbench bench, ThingDef productDef)
    {
        Type spiritKind = ufli.GetType("UFRecipes.UFMechineSpiritKind", true)!;
        typeof(Building_SuperWorkbench).GetField("mechineSpiritKind", InstanceAny)!
            .SetValue(bench, Enum.Parse(spiritKind, "FreeCraft"));
        typeof(Building_SuperWorkbench).GetField("freeCraftCharges", InstanceAny)!.SetValue(bench, 2);

        AssignActiveBill(bench, NewBill(NewRecipe(productDef)));
        int placementsBefore = Placements.Count;

        bench.Produce(worker);

        Check(PendingCount(bench) == 1, "GREEN: FreeCraft Produce must buffer exactly one product.");
        Check(Placements.Count == placementsBefore, "GREEN: FreeCraft Produce must not deliver immediately.");
        Check((int)typeof(Building_SuperWorkbench).GetField("freeCraftCharges", InstanceAny)!.GetValue(bench)! == 1,
            "GREEN: successful FreeCraft did not consume exactly one charge.");
        Check(bench.activeBill == null && !bench.paused,
            "GREEN: FreeCraft Produce paused or failed to finish after a successful buffer.");
        Thing product = PendingProducts(bench)[0];
        Check(product.def == productDef, "GREEN: FreeCraft buffered the wrong product def.");

        DrainPendingProducts(bench);

        Check(PendingCount(bench) == 0, "GREEN: FreeCraft DrainPendingProducts left buffered products.");
        Check(product.Spawned, "GREEN: FreeCraft product was not spawned after drain.");
        Check(Placements.Count == placementsBefore + 1 &&
              Placements[^1].Mode == ThingPlaceMode.Near &&
              Placements[^1].Center == bench.InteractionCell,
            "GREEN: FreeCraft product was not placed Near the printer InteractionCell.");
        Check(!ProductionFault(bench), "GREEN: FreeCraft Produce set productionFault.");

        // Leave the bench in a non-FreeCraft state for the following scenarios.
        typeof(Building_SuperWorkbench).GetField("mechineSpiritKind", InstanceAny)!
            .SetValue(bench, Enum.Parse(spiritKind, "None"));
        typeof(Building_SuperWorkbench).GetField("freeCraftCharges", InstanceAny)!.SetValue(bench, 0);
    }

    private static void VerifyFailedDrainRetention(Building_SuperWorkbench bench, ThingDef productDef)
    {
        AssignActiveBill(bench, NewBill(NewRecipe(productDef)));
        nextRecipeProduct = NewProduct(productDef);
        bench.Produce(worker);
        Check(PendingCount(bench) == 1, "GREEN: retention fixture did not buffer a product.");

        failPlacements = true;
        int placementsBefore = Placements.Count;
        DrainPendingProducts(bench);
        failPlacements = false;

        Check(PendingCount(bench) == 1, "GREEN: failed delivery must retain the product in PendingProducts.");
        Check(ReferenceEquals(PendingProducts(bench)[0], nextRecipeProduct),
            "GREEN: retained product identity changed. " +
            $"pending={Describe(PendingProducts(bench)[0])}, expected={Describe(nextRecipeProduct)}");
        Check(!nextRecipeProduct.Spawned && !nextRecipeProduct.Destroyed,
            "GREEN: failed delivery must not spawn or destroy the product.");
        Check(Placements.Count == placementsBefore,
            "GREEN: failed delivery must not register a successful placement.");

        ResetNextDeliveryTick(bench);
        DrainPendingProducts(bench);

        Check(PendingCount(bench) == 0, "GREEN: retry drain left the product buffered.");
        Check(nextRecipeProduct.Spawned, "GREEN: retry drain did not place the retained product.");
        Check(Placements.Count == placementsBefore + 1,
            "GREEN: retry drain must execute exactly one successful near placement.");
    }

    private static List<Gizmo> GetLiveGizmos()
    {
        try
        {
            return NewBench(map).GetGizmos().ToList();
        }
        catch (Exception exception)
        {
            Check(false, "GREEN: real Building_SuperWorkbench.GetGizmos threw in the offline harness: " + exception);
            return new List<Gizmo>();
        }
    }

    private static ThingOwner PendingProducts(Building_SuperWorkbench bench) =>
        (ThingOwner)typeof(Building_SuperWorkbench)
            .GetProperty("PendingProducts", InstanceAny)!.GetValue(bench)!;

    private static int PendingCount(Building_SuperWorkbench bench) => PendingProducts(bench).Count;

    private static void DrainPendingProducts(Building_SuperWorkbench bench) =>
        typeof(Building_SuperWorkbench).GetMethod("DrainPendingProducts", InstanceAny)!
            .Invoke(bench, null);

    private static void ResetNextDeliveryTick(Building_SuperWorkbench bench) =>
        typeof(Building_SuperWorkbench).GetField("nextDeliveryTick", InstanceAny)!
            .SetValue(bench, 0);

    private static bool ProductionFault(Building_SuperWorkbench bench) =>
        (bool)typeof(Building_SuperWorkbench).GetField("productionFault", InstanceAny)!.GetValue(bench)!;

    private static void BufferPending(Building_SuperWorkbench bench, Thing product)
    {
        Check(PendingProducts(bench).TryAdd(product, canMergeWithExistingStacks: false),
            "Validation could not buffer fixture product into PendingProducts.");
    }

    private static void AssignActiveBill(Building_SuperWorkbench bench, Bill_Production bill)
    {
        bench.BillStack.Bills.Add(bill);
        bill.billStack = bench.BillStack;
        bench.activeBill = bill;
    }

    private static void DeliverProduct(Building_SuperWorkbench bench, Thing product)
    {
        DeliverMethod(typeof(Building_SuperWorkbench).Assembly)
            .Invoke(bench, new object?[] { product });
    }

    private static MethodInfo DeliverMethod(Assembly ufli)
    {
        return ufli.GetType("UFRecipes.Building_SuperWorkbench", true)!
            .GetMethod("DeliverProduct", InstanceAny, null, new[] { typeof(Thing) }, null)
            ?? throw new MissingMethodException("UFRecipes.Building_SuperWorkbench.DeliverProduct");
    }

    private static void PatchValidationSeams(Harmony harmony, Assembly ufli)
    {
        harmony.Patch(AccessTools.PropertyGetter(typeof(Faction), nameof(Faction.OfPlayer)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(PlayerFactionPrefix)));
        harmony.Patch(AccessTools.Method(typeof(Thing), nameof(Thing.GetGizmos)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(EmptyGizmosPrefix)));
        harmony.Patch(AccessTools.Method(typeof(Building), nameof(Building.GetGizmos)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(EmptyGizmosPrefix)));
        harmony.Patch(AccessTools.Method(typeof(Translator), "Translate", new[] { typeof(string) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(TranslatePrefix)));
        harmony.Patch(AccessTools.Method(typeof(TranslatorFormattedStringExtensions), "Translate",
                new[] { typeof(string), typeof(NamedArgument) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(TranslatePrefix)));
        harmony.Patch(AccessTools.Method(typeof(DefOfHelper), nameof(DefOfHelper.EnsureInitializedInCtor)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(IgnorePrefix)));
        harmony.Patch(AccessTools.Method(typeof(Verse.Sound.SoundStarter),
                nameof(Verse.Sound.SoundStarter.PlayOneShotOnCamera)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(IgnorePrefix)));
        harmony.Patch(typeof(Thing).GetMethod("RemoveAllReservationsAndDesignationsOnThis", InstanceAny)!,
            prefix: new HarmonyMethod(typeof(Driver), nameof(SkipMapCleanupPrefix)));
        harmony.Patch(AccessTools.Method(typeof(ThingOwner), "NotifyAdded", new[] { typeof(Thing) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(IgnorePrefix)));
        harmony.Patch(AccessTools.Method(typeof(Comp_UFAutoOutput), nameof(Comp_UFAutoOutput.TryAccept),
                new[] { typeof(Thing) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(AutoOutputPrefix)));

        Type benchType = ufli.GetType("UFRecipes.Building_SuperWorkbench", true)!;
        harmony.Patch(benchType.GetMethod("InHomeArea", InstanceAny)!,
            prefix: new HarmonyMethod(typeof(Driver), nameof(InHomeAreaPrefix)));
        harmony.Patch(benchType.GetMethod("EnterPause", InstanceAny)!,
            prefix: new HarmonyMethod(typeof(Driver), nameof(PausePrefix)));
        harmony.Patch(benchType.GetMethod("GetEfficiencyFactorFor", InstanceAny)!,
            prefix: new HarmonyMethod(typeof(Driver), nameof(EfficiencyPrefix)));

        Type notice = ufli.GetType("UFRecipes.UFNotice", true)!;
        MethodInfo? noticeNegative = notice.GetMethod("Negative",
            StaticAny | BindingFlags.DeclaredOnly, null,
            new[] { typeof(TaggedString), typeof(LookTargets), typeof(bool) }, null);
        if (noticeNegative != null)
        {
            harmony.Patch(noticeNegative,
                prefix: new HarmonyMethod(typeof(Driver), nameof(IgnorePrefix)));
        }

        MethodInfo place = typeof(GenPlace).GetMethod("TryPlaceThing", new[]
        {
            typeof(Thing), typeof(IntVec3), typeof(Map), typeof(ThingPlaceMode),
            typeof(Action<Thing, int>), typeof(Predicate<IntVec3>), typeof(Rot4?), typeof(int),
        }) ?? throw new MissingMethodException("GenPlace.TryPlaceThing overload used by UFLI");
        harmony.Patch(place, prefix: new HarmonyMethod(typeof(Driver), nameof(PlacePrefix)));

        MethodInfo makeProducts = typeof(GenRecipe).GetMethod("MakeRecipeProducts", StaticAny)
            ?? throw new MissingMethodException("GenRecipe.MakeRecipeProducts");
        harmony.Patch(makeProducts, prefix: new HarmonyMethod(typeof(Driver), nameof(MakeProductsPrefix)));
    }

    private static bool PlayerFactionPrefix(ref Faction __result)
    {
        __result = playerFaction!;
        return false;
    }

    private static bool EmptyGizmosPrefix(ref IEnumerable<Gizmo> __result)
    {
        __result = Array.Empty<Gizmo>();
        return false;
    }

    private static bool TranslatePrefix(string key, ref TaggedString __result)
    {
        __result = key;
        return false;
    }

    private static bool IgnorePrefix() => false;

    private static bool SkipMapCleanupPrefix() => false;

    private static bool InHomeAreaPrefix(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool PausePrefix()
    {
        pauseCalls++;
        return false;
    }

    private static bool AutoOutputPrefix(ref bool __result)
    {
        autoOutputCalls++;
        __result = false;
        return false;
    }

    private static bool EfficiencyPrefix(ref float __result)
    {
        __result = 1f;
        return false;
    }

    private static bool MakeProductsPrefix(ref IEnumerable<Thing> __result)
    {
        Check(nextRecipeProduct != null, "Validation did not provide a MakeRecipeProducts result.");
        __result = new[] { nextRecipeProduct! };
        return false;
    }

    private static bool PlacePrefix(Thing thing, IntVec3 center, Map map, ThingPlaceMode mode, ref bool __result)
    {
        placementAttempts++;
        if (failPlacements)
        {
            __result = false;
            return false;
        }

        Placements.Add(new Placement(thing, center, mode));
        thing.holdingOwner?.Remove(thing);
        SetThingMap(thing, map, center);
        __result = true;
        return false;
    }

    private static void NewWorld()
    {
        game = (Game)RuntimeHelpers.GetUninitializedObject(typeof(Game));
        Set(typeof(Game), "maps", game, new List<Map>());
        game.components = new List<GameComponent>();
        game.uniqueIDsManager = new UniqueIDsManager();
        Current.Game = game;

        map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
        map.info = new MapInfo { Size = new IntVec3(50, 1, 50) };
        map.haulDestinationManager = new HaulDestinationManager(map);
        game.Maps.Add(map);

        playerFaction = (Faction)RuntimeHelpers.GetUninitializedObject(typeof(Faction));
        repeatCountMode = new BillRepeatModeDef { defName = "UFLIDPAF_RepeatCount" };
        Set(typeof(BillRepeatModeDefOf), "RepeatCount", null, repeatCountMode);

        worker = NewWorker();
    }

    private static Pawn NewWorker()
    {
        var pawn = (Pawn)RuntimeHelpers.GetUninitializedObject(typeof(Pawn));
        pawn.health = (Pawn_HealthTracker)RuntimeHelpers.GetUninitializedObject(typeof(Pawn_HealthTracker));
        Set(typeof(Pawn_HealthTracker), "healthState", pawn.health, PawnHealthState.Mobile);
        var tracker = (Pawn_SkillTracker)RuntimeHelpers.GetUninitializedObject(typeof(Pawn_SkillTracker));
        tracker.skills = new List<SkillRecord>();
        pawn.skills = tracker;
        SetThingMap(pawn, map, new IntVec3(12, 0, 10));
        return pawn;
    }

    private static Building_SuperWorkbench NewBench(Map? map)
    {
        var bench = new Building_SuperWorkbench
        {
            def = new ThingDef
            {
                defName = "UFLIDPAF_ValidationBench",
                label = "validation bench",
                thingClass = typeof(Building_SuperWorkbench),
                category = ThingCategory.Building,
                size = new IntVec2(3, 3),
                hasInteractionCell = true,
                interactionCellOffset = new IntVec3(0, 0, -2),
                useHitPoints = false,
                comps = new List<CompProperties>(),
            },
        };
        SetThingMap(bench, map, new IntVec3(10, 0, 10));
        return bench;
    }

    private static void AttachAutoOutput(Building_SuperWorkbench bench)
    {
        var comp = (Comp_UFAutoOutput)RuntimeHelpers.GetUninitializedObject(typeof(Comp_UFAutoOutput));
        comp.parent = bench;
        typeof(ThingWithComps).GetField("comps", InstanceAny)!
            .SetValue(bench, new List<ThingComp> { comp });
    }

    private static RemoteCrate NewRemoteCrate(Map map)
    {
        var crate = new RemoteCrate
        {
            def = new ThingDef
            {
                defName = "UFLIDPAF_ValidationRemoteCrate",
                label = "validation remote crate",
                thingClass = typeof(RemoteCrate),
                category = ThingCategory.Building,
                size = IntVec2.One,
                useHitPoints = false,
                comps = new List<CompProperties>(),
            },
        };
        SetThingMap(crate, map, new IntVec3(30, 0, 30));
        crate.SetFactionDirect(playerFaction);
        map.haulDestinationManager.AllHaulDestinationsListInPriorityOrder.Add(crate);
        return crate;
    }

    private static ThingDef NewProductDef(string name, bool storable = true)
    {
        return new ThingDef
        {
            defName = name,
            label = name,
            thingClass = typeof(ThingWithComps),
            category = ThingCategory.Item,
            thingCategories = storable
                ? new List<ThingCategoryDef> { new ThingCategoryDef { defName = name + "Category", label = name } }
                : new List<ThingCategoryDef>(),
            stackLimit = 75,
            useHitPoints = false,
            destroyable = true,
            comps = new List<CompProperties>(),
        };
    }

    private static Thing NewProduct(ThingDef def)
    {
        Thing product = ThingMaker.MakeThing(def);
        product.stackCount = 1;
        return product;
    }

    private static void SeedRemoteStock(RemoteCrate crate, Thing product)
    {
        // Prepopulate an already-existing stack without firing UI/map notifications.
        // The subsequent DeliverProduct merge still uses the real ThingOwner implementation.
        typeof(Thing).GetField("holdingOwner", InstanceAny)!.SetValue(product, crate.Contents);
        crate.Contents.InnerListForReading.Add(product);
    }

    private static Bill_Production NewBill(RecipeDef recipe)
    {
        repeatCountMode ??= new BillRepeatModeDef { defName = "UFLIDPAF_RepeatCount" };
        Set(typeof(BillRepeatModeDefOf), "RepeatCount", null, repeatCountMode);
        return new Bill_Production(recipe)
        {
            repeatMode = new BillRepeatModeDef { defName = "UFLIDPAF_Forever" },
        };
    }

    private static RecipeDef NewRecipe(ThingDef productDef)
    {
        return new RecipeDef
        {
            defName = "UFLIDPAF_ValidationRecipe_" + productDef.defName,
            label = "validation recipe",
            workAmount = 60f,
            workerClass = typeof(RecipeWorker),
            defaultIngredientFilter = new ThingFilter(),
            products = new List<ThingDefCountClass> { new ThingDefCountClass(productDef, 1) },
            ingredients = new List<IngredientCount>(),
            specialProducts = null,
        };
    }

    private static void SetModSettings(DropProductAtFeetSettings settings)
    {
        PropertyInfo property = typeof(UFLIDropProductAtFeetMod).GetProperty("Settings", StaticAny)
            ?? throw new MissingMemberException("UFLIDropProductAtFeetMod.Settings");
        property.GetSetMethod(true)!.Invoke(null, new object[] { settings });
    }

    private static void AttachFakeMod(DropProductAtFeetSettings settings)
    {
        var mod = (UFLIDropProductAtFeetMod)RuntimeHelpers.GetUninitializedObject(
            typeof(UFLIDropProductAtFeetMod));
        var content = (ModContentPack)RuntimeHelpers.GetUninitializedObject(typeof(ModContentPack));
        Set(typeof(ModContentPack), "rootDirInt", content,
            new DirectoryInfo(Path.Combine(Bootstrap.QaRoot, "fake-mods", "whitegiver.ufli.dropproductatfeet")));
        Set(typeof(Mod), "intContent", mod, content);
        typeof(ModSettings).GetProperty("Mod")!.SetValue(settings, mod);
    }

    private static void VerifySettingsRoundTrip()
    {
        var settings = new DropProductAtFeetSettings();
        AttachFakeMod(settings);

        settings.dropAtFeet = false;
        LoadedModManager.WriteModSettings("qa", "RoundTrip", settings);
        var loadedFalse = LoadedModManager.ReadModSettings<DropProductAtFeetSettings>("qa", "RoundTrip");
        Check(!loadedFalse.dropAtFeet, "GREEN: Scribe round-trip must preserve false.");

        string file = Path.Combine(GenFilePaths.ConfigFolderPath, "Mod_qa_RoundTrip.xml");
        string xml = File.ReadAllText(file);
        Check(xml.Contains("<dropAtFeet>", StringComparison.Ordinal),
            "GREEN: settings XML must contain the dropAtFeet key when false.");
        string withoutKey = Regex.Replace(xml, @"\s*<dropAtFeet>[^<]*</dropAtFeet>", "");
        Check(withoutKey != xml, "GREEN: settings XML must contain the dropAtFeet key.");
        File.WriteAllText(file, withoutKey);
        var loadedDefault = LoadedModManager.ReadModSettings<DropProductAtFeetSettings>("qa", "RoundTrip");
        Check(loadedDefault.dropAtFeet, "GREEN: a missing dropAtFeet key must default to true (1.0.0 compatibility).");

        settings.dropAtFeet = true;
        LoadedModManager.WriteModSettings("qa", "RoundTrip", settings);
        var loadedTrue = LoadedModManager.ReadModSettings<DropProductAtFeetSettings>("qa", "RoundTrip");
        Check(loadedTrue.dropAtFeet, "GREEN: Scribe round-trip must preserve true.");
    }

    private static void AddMod(string packageId, Assembly assembly)
    {
        var content = (ModContentPack)RuntimeHelpers.GetUninitializedObject(typeof(ModContentPack));
        Set(typeof(ModContentPack), "packageIdInt", content, packageId);
        Set(typeof(ModContentPack), "packageIdPlayerFacingInt", content, packageId);
        Set(typeof(ModContentPack), "rootDirInt", content,
            new DirectoryInfo(Path.Combine(Bootstrap.QaRoot, "fake-mods", packageId)));
        content.assemblies = new ModAssemblyHandler(content);
        content.assetBundles = new ModAssetBundlesHandler(content);
        content.assemblies.loadedAssemblies.Add(assembly);
        LoadedModManager.RunningModsListForReading.Add(content);
    }

    private static void SetupFakeRimWorldPaths()
    {
        string save = Path.Combine(Bootstrap.QaRoot, "fake-save");
        string mods = Path.Combine(Bootstrap.QaRoot, "fake-mods");
        string official = Path.Combine(Bootstrap.GameRoot, "Data");
        string config = Path.Combine(save, "Config");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(official);

        File.WriteAllText(Path.Combine(config, "ModsConfig.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<ModsConfigData>\n" +
            "  <version>1.7.5000 rev1275</version>\n" +
            "  <activeMods><li>ludeon.rimworld</li></activeMods>\n" +
            "  <knownExpansions />\n" +
            "</ModsConfigData>\n");

        Set(typeof(GenFilePaths), "saveDataPath", null, save);
        Set(typeof(GenFilePaths), "modsFolderPath", null, mods);
        Set(typeof(GenFilePaths), "officialModsFolderPath", null, official);
    }

    private static void SetupPrefs()
    {
        Set(typeof(Prefs), "data", null, Activator.CreateInstance(typeof(PrefsData)));
    }

    private static void HookLog()
    {
        HookLog("Message", nameof(LogMessage));
        HookLog("Warning", nameof(LogWarning));
        HookLog("Error", nameof(LogError));
        MethodInfo errorOnce = typeof(Log).GetMethod("ErrorOnce", new[] { typeof(string), typeof(int) })
            ?? throw new MissingMethodException("Verse.Log.ErrorOnce(string,int)");
        new Harmony(ValidationHarmonyId + ".log").Patch(errorOnce,
            prefix: new HarmonyMethod(typeof(Driver), nameof(LogErrorOnce)));
    }

    private static void HookLog(string methodName, string prefixName)
    {
        MethodInfo target = typeof(Log).GetMethod(methodName, new[] { typeof(string) })
            ?? throw new MissingMethodException($"Verse.Log.{methodName}");
        MethodInfo prefix = typeof(Driver).GetMethod(prefixName, StaticAny)
            ?? throw new MissingMethodException($"Driver.{prefixName}");
        new Harmony(ValidationHarmonyId + ".log").Patch(target, prefix: new HarmonyMethod(prefix));
    }

    private static bool LogMessage(string text)
    {
        Messages.Add("MESSAGE: " + text);
        return false;
    }

    private static bool LogWarning(string text)
    {
        Messages.Add("WARNING: " + text);
        return false;
    }

    private static bool LogError(string text)
    {
        Messages.Add("ERROR: " + text);
        return false;
    }

    private static bool LogErrorOnce(string text)
    {
        Messages.Add("ERROR: " + text);
        return false;
    }

    private static void Set(Type type, string field, object? instance, object? value) =>
        type.GetField(field, InstanceAny | StaticAny)!.SetValue(instance, value);

    private static void SetThingMap(Thing thing, Map? map, IntVec3 position)
    {
        typeof(Thing).GetField("positionInt", InstanceAny)!.SetValue(thing, position);
        typeof(Thing).GetField("mapIndexOrState", InstanceAny)!.SetValue(thing, (sbyte)(map?.Index ?? -1));
    }

    private static string Describe(Thing? thing) => thing == null
        ? "null"
        : $"{thing.def?.defName}#{thing.thingIDNumber} stack={thing.stackCount} spawned={thing.Spawned} " +
          $"destroyed={thing.Destroyed} owner={(thing.holdingOwner == null ? "null" : "set")}";

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
    }

    private static void Finish(string mode)
    {
        Console.WriteLine($"PASS: {mode}, {checks} checks. User configuration, saves and installed assemblies untouched.");
        Console.WriteLine("NOT TESTED: native game UI, mouse interactions, full mod startup, in-game save/load.");
    }
}

internal sealed class RemoteCrate : Building, IHaulDestination, IThingHolder
{
    private readonly StorageSettings settings = new StorageSettings();

    public ThingOwner<Thing> Contents { get; } = new ThingOwner<Thing>();
    public int AcceptCalls { get; private set; }
    public bool HaulDestinationEnabled => true;
    public bool StorageTabVisible => true;

    public RemoteCrate()
    {
        Contents = new ThingOwner<Thing>(this);
    }

    public bool Accepts(Thing t)
    {
        AcceptCalls++;
        return true;
    }

    public StorageSettings GetStoreSettings() => settings;
    public StorageSettings GetParentStoreSettings() => null!;
    public void Notify_SettingsChanged() { }
    public ThingOwner GetDirectlyHeldThings() => Contents;
    public void GetChildHolders(List<IThingHolder> outChildren) { }
}
