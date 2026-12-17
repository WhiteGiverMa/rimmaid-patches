using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using UFRecipes;
using UnityEngine;
using Verse;
using WhiteGiver.UFLI.MasterworkLetterToggle;

/// <summary>
/// Offline RED/GREEN harness. The real bound Assembly-CSharp/UFRecipes bodies run; only
/// platform seams (translation, letter-stack delivery, art title generation, quality RNG,
/// tale recording, Unity main-thread textures) are stubbed so the chain is executable
/// without a game window.
/// </summary>
public static class Driver
{
    private const BindingFlags StaticAny = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags InstanceAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const string QaHarmonyId = "validation.ufli.masterworklettertoggle";

    private sealed record LetterRecord(string Label, LetterDef Def);

    private static readonly List<string> Messages = new();
    private static readonly List<LetterRecord> Letters = new();
    private static Faction? playerFaction;
    private static Game game = null!;
    private static Map map = null!;
    private static Pawn worker = null!;
    private static SkillDef skill = null!;
    private static QualityCategory forcedQuality = QualityCategory.Normal;
    private static int taleCalls;
    private static int checks;
    private static bool nestedDone;
    private static bool nestedDepthAfterInner;
    private static Building_SuperWorkbench? nestedTarget;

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
        SetupPrefs(gameAssembly);
        NewWorld();
        Harmony qa = new(QaHarmonyId + "." + mode);
        PatchSeams(qa);
        AddMod("kindseal.ufli", ufli);
        AddMod("whitegiver.ufli.masterworklettertoggle", typeof(MasterworkLetterToggle).Assembly);

        if (mode == "red") Red(ufli);
        else Green(ufli);

        Finish(mode);
    }

    private static void Red(Assembly ufli)
    {
        Type benchType = ufli.GetType("UFRecipes.Building_SuperWorkbench", true)!;
        MethodInfo produce = benchType.GetMethod("Produce", InstanceAny, null, new[] { typeof(Pawn) }, null)!;
        Check(Harmony.GetPatchInfo(produce)?.Owners.Contains(MasterworkLetterToggle.HarmonyId) != true,
            "RED must run the original, unpatched Produce(Pawn).");

        ThingDef productDef = NewProductDef("UFLIMLT_RedProduct");
        RecipeDef recipe = NewRecipe(productDef, skill);
        Building_SuperWorkbench bench = NewBench();

        Thing masterwork = ProduceOnce(bench, recipe, QualityCategory.Masterwork);
        Check(Letters.Count == 1, $"RED: expected exactly one Masterwork letter, got {Letters.Count}.");
        Check(Letters[0].Label == "LetterCraftedMasterworkLabel",
            $"RED: unexpected Masterwork letter label '{Letters[0].Label}'.");
        Check(ReferenceEquals(Letters[0].Def, LetterDefOf.PositiveEvent),
            "RED: craft letter must use LetterDefOf.PositiveEvent.");
        // Offline, UFLI's stat DefOfs are absent: SkillLevel falls back to 10 (Good) and
        // QualityOffset falls back to 1, so ApplyFixedQuality lands on Excellent.
        Check(masterwork.TryGetQuality(out QualityCategory fixedMasterwork)
              && fixedMasterwork == QualityCategory.Excellent,
            $"RED: ApplyFixedQuality must still rewrite the product quality (got {fixedMasterwork}).");

        Building_SuperWorkbench legendaryBench = NewBench();
        Thing legendary = ProduceOnce(legendaryBench, recipe, QualityCategory.Legendary);
        Check(Letters.Count == 2, $"RED: expected a second Legendary letter, got {Letters.Count} total.");
        Check(Letters[1].Label == "LetterCraftedLegendaryLabel",
            $"RED: unexpected Legendary letter label '{Letters[1].Label}'.");
        Check(legendary.TryGetQuality(out QualityCategory fixedLegendary)
              && fixedLegendary == QualityCategory.Excellent,
            "RED: the Legendary letter is raised from the rolled quality, while ApplyFixedQuality " +
            "still overwrites the final item to Excellent (letter/final-quality mismatch reproduced).");

        Console.WriteLine($"RED: real Produce(Pawn) -> GenRecipe.MakeRecipeProducts -> PostProcessProduct -> " +
                          $"QualityUtility.SendCraftNotification raised {Letters.Count} blue letters " +
                          $"({Letters[0].Label}, {Letters[1].Label}); final qualities " +
                          $"{fixedMasterwork}/{fixedLegendary} prove the letter/quality mismatch.");
    }

    private static void Green(Assembly ufli)
    {
        Type benchType = ufli.GetType("UFRecipes.Building_SuperWorkbench", true)!;
        MethodInfo produce = benchType.GetMethod("Produce", InstanceAny, null, new[] { typeof(Pawn) }, null)!;
        MethodInfo notification = typeof(QualityUtility).GetMethod(
            "SendCraftNotification", new[] { typeof(Thing), typeof(Pawn) })!;
        MethodInfo gizmos = benchType.GetMethod("GetGizmos", InstanceAny, null, Type.EmptyTypes, null)!;

        Check(typeof(MasterworkLetterToggle).Assembly.GetReferencedAssemblies()
                .All(reference => reference.Name != "UFRecipes"),
            "Sidecar must not hard-reference UFRecipes.");

        UFLIMasterworkLetterToggleMod.Settings = new MasterworkLetterToggleSettings();
        MasterworkLetterToggle.Apply();
        MasterworkLetterToggle.Apply();

        Patches? producePatches = Harmony.GetPatchInfo(produce);
        Check(producePatches != null && producePatches.Owners.Contains(MasterworkLetterToggle.HarmonyId),
            "GREEN: real Produce(Pawn) was not patched by the sidecar.");
        Check(producePatches!.Prefixes.Count(patch => patch.owner == MasterworkLetterToggle.HarmonyId) == 1,
            "GREEN: repeated Apply must register exactly one Produce prefix.");
        Check(producePatches.Finalizers.Count(patch => patch.owner == MasterworkLetterToggle.HarmonyId) == 1,
            "GREEN: repeated Apply must register exactly one Produce finalizer.");

        Patches? notificationPatches = Harmony.GetPatchInfo(notification);
        Check(notificationPatches != null
              && notificationPatches.Prefixes.Count(patch => patch.owner == MasterworkLetterToggle.HarmonyId) == 1,
            "GREEN: repeated Apply must register exactly one SendCraftNotification prefix.");

        Patches? gizmoPatches = Harmony.GetPatchInfo(gizmos);
        Check(gizmoPatches != null
              && gizmoPatches.Postfixes.Count(patch => patch.owner == MasterworkLetterToggle.HarmonyId) == 1,
            "GREEN: repeated Apply must register exactly one GetGizmos postfix.");

        ThingDef productDef = NewProductDef("UFLIMLT_GreenProduct");
        RecipeDef recipe = NewRecipe(productDef, skill);
        MasterworkLetterToggleSettings settings = UFLIMasterworkLetterToggleMod.Settings!;
        AttachFakeMod(settings);

        Check(!settings.showMasterworkLetters, "GREEN: showMasterworkLetters must default to false.");
        Check(!MasterworkLetterToggle.ShowLetters, "GREEN: ShowLetters must default to false.");

        // 1. Default OFF: Masterwork + Legendary printer output must be silent, but the
        //    item, its fixed quality and its author must remain intact.
        Building_SuperWorkbench bench = NewBench();
        Thing masterwork = ProduceOnce(bench, recipe, QualityCategory.Masterwork);
        Check(Letters.Count == 0, $"GREEN: default setting must silence the Masterwork letter, got {Letters.Count}.");
        Check(masterwork.TryGetQuality(out QualityCategory fixedMasterwork)
              && fixedMasterwork == QualityCategory.Excellent,
            "GREEN: ApplyFixedQuality must still rewrite the final quality while the letter is silenced.");
        CompArt? art = masterwork.TryGetComp<CompArt>();
        TaggedString author = art == null
            ? default
            : (TaggedString)AccessTools.Field(typeof(CompArt), "authorNameInt")!.GetValue(art)!;
        Check(art != null && author.RawText == "ValidationWorker",
            "GREEN: CompArt must still record the bound colonist as author.");

        Thing legendary = ProduceOnce(NewBench(), recipe, QualityCategory.Legendary);
        Check(Letters.Count == 0, $"GREEN: default setting must silence the Legendary letter, got {Letters.Count}.");
        Check(legendary.TryGetQuality(out QualityCategory fixedLegendary)
              && fixedLegendary == QualityCategory.Excellent,
            "GREEN: ApplyFixedQuality must still overwrite the rolled Legendary quality.");

        // 1b. Also exercise the real FullAutoMode -> ActiveCache.pawn projection path.
        var projectionComponent = new GameComponent_UFRecipeFunction(game);
        game.components.Add(projectionComponent);
        Set(typeof(GameComponent_UFRecipeFunction), "fullAutoGlobal", projectionComponent, true);
        UFRecipesMod.Settings = new UFRecipesSettings { enableBionicProjection = true };
        Set(typeof(SkillDefOf), "Crafting", null, skill);
        projectionComponent.Cache.pawn = worker;
        projectionComponent.Cache.qualified = true;
        Building_SuperWorkbench fullAutoBench = NewBench();
        fullAutoBench.activeBill = NewBill(recipe);
        forcedQuality = QualityCategory.Masterwork;
        int talesBeforeProjection = taleCalls;
        fullAutoBench.Produce(null!);
        Check(!MasterworkLetterToggle.InPrinterProduction, "GREEN: fullAuto projection Produce must close scope.");
        Check(Letters.Count == 0, $"GREEN: fullAuto projection Masterwork must be silenced, got {Letters.Count}.");
        Check(taleCalls == talesBeforeProjection + 1, "GREEN: fullAuto projection must still reach CompArt tale branch.");
        Thing projProduct = OnlyPendingProduct(fullAutoBench);
        CompArt? projArt = projProduct.TryGetComp<CompArt>();
        TaggedString projAuthor = projArt == null
            ? default
            : (TaggedString)AccessTools.Field(typeof(CompArt), "authorNameInt")!.GetValue(projArt)!;
        Check(projArt != null && projAuthor.RawText == "ValidationWorker",
            "GREEN: fullAuto projection must still attribute CompArt author to the bound projection colonist.");
        Set(typeof(GameComponent_UFRecipeFunction), "fullAutoGlobal", projectionComponent, false);

        // 2. Normal colonist crafting outside the printer keeps vanilla letters.
        ThingDef normalDef = NewProductDef("UFLIMLT_NormalProduct");
        RecipeDef normalRecipe = NewRecipe(normalDef, skill);
        int before = Letters.Count;
        forcedQuality = QualityCategory.Masterwork;
        var normalBench = new Building_WorkTable
        {
            def = new ThingDef
            {
                defName = "UFLIMLT_ValidationWorkTable",
                label = "validation work table",
                thingClass = typeof(Building_WorkTable),
                category = ThingCategory.Building,
                useHitPoints = false,
                comps = new List<CompProperties>(),
            },
        };
        List<Thing> normalProducts = GenRecipe
            .MakeRecipeProducts(normalRecipe, worker, new List<Thing>(), null!, normalBench).ToList();
        Check(normalProducts.Count == 1, "GREEN: normal workbench recipe must still yield exactly one product.");
        Check(Letters.Count == before + 1 && Letters[^1].Label == "LetterCraftedMasterworkLabel",
            "GREEN: Masterwork from a normal workbench must still raise the vanilla letter.");

        Thing direct = ThingMaker.MakeThing(normalDef);
        direct.TryGetComp<CompQuality>()!.SetQuality(QualityCategory.Legendary, ArtGenerationContext.Colony);
        before = Letters.Count;
        QualityUtility.SendCraftNotification(direct, worker);
        Check(Letters.Count == before + 1 && Letters[^1].Label == "LetterCraftedLegendaryLabel",
            "GREEN: Legendary from a normal workbench must still raise the vanilla letter.");

        // 3. Runtime toggle ON / OFF applies to the very next printer production.
        settings.showMasterworkLetters = true;
        ProduceOnce(NewBench(), recipe, QualityCategory.Masterwork);
        Check(Letters.Count == before + 2, "GREEN: enabling the toggle must immediately restore printer letters.");
        Check(Letters[^1].Label == "LetterCraftedMasterworkLabel", "GREEN: restored letter label must stay vanilla.");

        settings.showMasterworkLetters = false;
        before = Letters.Count;
        ProduceOnce(NewBench(), recipe, QualityCategory.Legendary);
        Check(Letters.Count == before, "GREEN: disabling the toggle must immediately silence printer letters again.");

        // 4. Exception inside MakeRecipeProducts must not leak the printer scope.
        Building_SuperWorkbench faultBench = NewBench();
        faultBench.activeBill = NewBill(recipe);
        forcedQuality = QualityCategory.Masterwork;
        Harmony throwHarmony = new(QaHarmonyId + ".throw");
        try
        {
            throwHarmony.Patch(MakeRecipeProductsMoveNext(), prefix: new HarmonyMethod(typeof(Driver), nameof(ThrowPrefix)));
            bool threw = false;
            try
            {
                faultBench.Produce(worker);
            }
            catch (Exception)
            {
                threw = true;
            }

            Check(!MasterworkLetterToggle.InPrinterProduction,
                "GREEN: printer scope leaked after an exception inside MakeRecipeProducts.");
            Check(threw || Messages.Any(message =>
                    message.StartsWith("ERROR: [UFRecipes] Production locked", StringComparison.Ordinal)),
                "GREEN: injected production failure must surface or be logged by UFLI.");
        }
        finally
        {
            throwHarmony.UnpatchAll(QaHarmonyId + ".throw");
        }

        before = Letters.Count;
        Thing afterFault = ThingMaker.MakeThing(normalDef);
        afterFault.TryGetComp<CompQuality>()!.SetQuality(QualityCategory.Masterwork, ArtGenerationContext.Colony);
        QualityUtility.SendCraftNotification(afterFault, worker);
        Check(Letters.Count == before + 1,
            "GREEN: letters must still work after a failed printer production (scope not stuck).");

        // 5. Nested Produce (depth 2 -> 1 -> 0): the inner finalizer must not clear the outer scope.
        Harmony nestedHarmony = new(QaHarmonyId + ".nested");
        settings.showMasterworkLetters = false;
        Building_SuperWorkbench outer = NewBench();
        outer.activeBill = NewBill(recipe);
        nestedTarget = NewBench();
        nestedTarget.activeBill = NewBill(recipe);
        forcedQuality = QualityCategory.Masterwork;
        nestedDone = false;
        nestedDepthAfterInner = false;
        before = Letters.Count;
        try
        {
            nestedHarmony.Patch(MakeRecipeProductsMoveNext(), prefix: new HarmonyMethod(typeof(Driver), nameof(NestedPrefix)));
            outer.Produce(worker);
        }
        finally
        {
            nestedHarmony.UnpatchAll(QaHarmonyId + ".nested");
        }

        Check(nestedDone, "GREEN: nested Produce harness did not run.");
        Check(nestedDepthAfterInner,
            "GREEN: inner Produce finalizer reset the outer printer depth (expected 2 -> 1).");
        Check(!MasterworkLetterToggle.InPrinterProduction, "GREEN: depth must return to 0 after nested production.");
        Check(Letters.Count == before, "GREEN: nested printer productions must stay silenced.");

        settings.showMasterworkLetters = true;
        nestedDone = false;
        nestedDepthAfterInner = false;
        before = Letters.Count;
        Building_SuperWorkbench outerEnabled = NewBench();
        outerEnabled.activeBill = NewBill(recipe);
        nestedTarget = NewBench();
        nestedTarget.activeBill = NewBill(recipe);
        forcedQuality = QualityCategory.Masterwork;
        try
        {
            nestedHarmony.Patch(MakeRecipeProductsMoveNext(), prefix: new HarmonyMethod(typeof(Driver), nameof(NestedPrefix)));
            outerEnabled.Produce(worker);
        }
        finally
        {
            nestedHarmony.UnpatchAll(QaHarmonyId + ".nested");
        }

        Check(nestedDepthAfterInner, "GREEN: nested enabled production must keep the outer scope open.");
        Check(Letters.Count == before + 2,
            $"GREEN: nested enabled production must emit both letters, got {Letters.Count - before}.");
        settings.showMasterworkLetters = false;

        // 6. Defensive null / non-quality calls must pass through without throwing.
        before = Letters.Count;
        QualityUtility.SendCraftNotification(null!, worker);
        ThingDef noQualityDef = new()
        {
            defName = "UFLIMLT_NoQuality",
            label = "no quality",
            thingClass = typeof(ThingWithComps),
            category = ThingCategory.Item,
            stackLimit = 75,
            useHitPoints = false,
            comps = new List<CompProperties>(),
        };
        QualityUtility.SendCraftNotification(ThingMaker.MakeThing(noQualityDef), null!);
        Check(Letters.Count == before, "GREEN: null / non-quality calls must not emit letters.");

        // 7. Gizmo: real GetGizmos through the Harmony postfix, plus direct postfix edges.
        settings.showMasterworkLetters = false;
        List<Gizmo> live = GetLiveGizmos();
        Check(live.OfType<Command_Toggle>().Any(toggle =>
                toggle.defaultLabel == "UFLIMasterworkLetterToggle.GizmoLabel"),
            "GREEN: real GetGizmos must expose the appended printer toggle.");

        List<Gizmo> inner = new() { new Command_Action { defaultLabel = "inner" } };
        List<Gizmo> appended = MasterworkLetterToggle.GetGizmosPostfix(inner).ToList();
        Check(appended.Count == 2 && ReferenceEquals(appended[0], inner[0]),
            "GREEN: the postfix must preserve upstream gizmos and append exactly one.");
        Command_Toggle toggle = appended.OfType<Command_Toggle>().Single();
        Check(toggle.defaultLabel == "UFLIMasterworkLetterToggle.GizmoLabel",
            "GREEN: gizmo label must use the translation key.");
        Check(!toggle.isActive(), "GREEN: gizmo must start inactive with the default setting.");
        toggle.toggleAction();
        Check(settings.showMasterworkLetters && toggle.isActive(),
            "GREEN: clicking the gizmo must immediately enable printer letters.");
        toggle.toggleAction();
        Check(!settings.showMasterworkLetters && !toggle.isActive(),
            "GREEN: clicking the gizmo again must immediately disable printer letters.");

        UFLIMasterworkLetterToggleMod.Settings = null;
        Command_Toggle detached = MasterworkLetterToggle.GetGizmosPostfix(Array.Empty<Gizmo>())
            .OfType<Command_Toggle>().Single();
        Check(!detached.isActive(), "GREEN: Settings==null must read as off, not throw.");
        detached.toggleAction();
        Check(UFLIMasterworkLetterToggleMod.Settings == null, "GREEN: Settings==null toggle must not throw.");
        UFLIMasterworkLetterToggleMod.Settings = settings;

        // 8. Scribe persistence round-trip, including the missing-key default.
        VerifySettingsRoundTrip();

        Console.WriteLine("GREEN: default OFF silenced printer letters; normal workbench " +
                          "Masterwork/Legendary letters stayed vanilla; toggle on/off applied on the next produce; " +
                          "exception, nested depth, null safety, gizmo and Scribe round-trip passed.");
    }

    private static List<Gizmo> GetLiveGizmos()
    {
        try
        {
            return NewBench().GetGizmos().ToList();
        }
        catch (Exception exception)
        {
            Check(false, "GREEN: real Building_SuperWorkbench.GetGizmos threw in the offline harness: " + exception);            return new List<Gizmo>();
        }
    }

    private static Thing ProduceOnce(Building_SuperWorkbench bench, RecipeDef recipe, QualityCategory roll)
    {
        bench.activeBill = NewBill(recipe);
        forcedQuality = roll;
        int talesBefore = taleCalls;
        bench.Produce(worker);
        Check(!MasterworkLetterToggle.InPrinterProduction, "GREEN: printer scope must close after Produce returns.");
        Check(taleCalls == talesBefore + 1,
            "GREEN: real PostProcessProduct must reach the CompArt tale branch for Masterwork/Legendary.");
        return OnlyPendingProduct(bench);
    }

    private static Thing OnlyPendingProduct(Building_SuperWorkbench bench)
    {
        ThingOwner owner = (ThingOwner)typeof(Building_SuperWorkbench)
            .GetProperty("PendingProducts", InstanceAny)!.GetValue(bench)!;
        Check(owner.Count == 1, $"GREEN: expected exactly one buffered printer product, got {owner.Count}.");
        return owner[0];
    }

    private static void VerifySettingsRoundTrip()
    {
        var settings = new MasterworkLetterToggleSettings();
        AttachFakeMod(settings);

        settings.showMasterworkLetters = false;
        LoadedModManager.WriteModSettings("qa", "RoundTrip", settings);
        var loadedFalse = LoadedModManager.ReadModSettings<MasterworkLetterToggleSettings>("qa", "RoundTrip");
        Check(!loadedFalse.showMasterworkLetters, "GREEN: Scribe round-trip must preserve false.");

        settings.showMasterworkLetters = true;
        LoadedModManager.WriteModSettings("qa", "RoundTrip", settings);
        var loadedTrue = LoadedModManager.ReadModSettings<MasterworkLetterToggleSettings>("qa", "RoundTrip");
        Check(loadedTrue.showMasterworkLetters, "GREEN: Scribe round-trip must preserve true.");

        string file = Path.Combine(GenFilePaths.ConfigFolderPath, "Mod_qa_RoundTrip.xml");
        string xml = File.ReadAllText(file);
        string withoutKey = Regex.Replace(xml, @"\s*<showMasterworkLetters>[^<]*</showMasterworkLetters>", "");
        Check(withoutKey != xml, "GREEN: settings XML must contain the showMasterworkLetters key.");
        File.WriteAllText(file, withoutKey);
        var loadedDefault = LoadedModManager.ReadModSettings<MasterworkLetterToggleSettings>("qa", "RoundTrip");
        Check(!loadedDefault.showMasterworkLetters, "GREEN: a missing showMasterworkLetters key must default to false.");
    }

    private static void AttachFakeMod(MasterworkLetterToggleSettings settings)
    {
        var mod = (UFLIMasterworkLetterToggleMod)RuntimeHelpers.GetUninitializedObject(
            typeof(UFLIMasterworkLetterToggleMod));
        var content = (ModContentPack)RuntimeHelpers.GetUninitializedObject(typeof(ModContentPack));
        Set(typeof(ModContentPack), "rootDirInt", content, new DirectoryInfo(Bootstrap.QaRoot));
        Set(typeof(Mod), "intContent", mod, content);
        typeof(ModSettings).GetProperty("Mod")!.SetValue(settings, mod);
    }

    private static MethodInfo MakeRecipeProductsMoveNext() =>
        typeof(GenRecipe).GetNestedTypes(BindingFlags.NonPublic)
            .Single(type => type.Name.Contains("MakeRecipeProducts", StringComparison.Ordinal))
            .GetMethod("MoveNext", InstanceAny)!;

    private static bool ThrowPrefix()
    {
        throw new InvalidOperationException("QA injected production failure");
    }

    private static bool NestedPrefix()
    {
        if (nestedDone) return true;
        nestedDone = true;
        nestedTarget!.Produce(worker);
        nestedDepthAfterInner = MasterworkLetterToggle.InPrinterProduction;
        return true;
    }

    private static void PatchSeams(Harmony harmony)
    {
        harmony.Patch(AccessTools.PropertyGetter(typeof(Faction), nameof(Faction.OfPlayer)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(PlayerFactionPrefix)));
        harmony.Patch(AccessTools.Method(typeof(Thing), nameof(Thing.GetGizmos)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(EmptyGizmosPrefix)));
        harmony.Patch(AccessTools.Method(typeof(Building), nameof(Building.GetGizmos)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(EmptyGizmosPrefix)));
        harmony.Patch(AccessTools.Method(typeof(Translator), "Translate", new[] { typeof(string) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(TranslatePrefix)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.LabelShort)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(WorkerLabelPrefix)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.NameFullColored)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(WorkerNamePrefix)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.LabelShort)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(ProductLabelPrefix)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(SkillRecord), nameof(SkillRecord.TotallyDisabled)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(NeverDisabledPrefix)));
        harmony.Patch(AccessTools.Method(typeof(TaleRecorder), nameof(TaleRecorder.RecordTale)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(RecordTalePrefix)));
        harmony.Patch(AccessTools.Method(typeof(CompArt), "GenerateTitle", new[] { typeof(ArtGenerationContext) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(GenerateTitlePrefix)));
        harmony.Patch(AccessTools.Method(typeof(CompArt), "GenerateImageDescription"),
            prefix: new HarmonyMethod(typeof(Driver), nameof(GenerateDescriptionPrefix)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Find), nameof(Find.ActiveLanguageWorker)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(ActiveLanguagePrefix)));
        harmony.Patch(AccessTools.Method(typeof(Verse.Sound.SoundStarter),
                nameof(Verse.Sound.SoundStarter.PlayOneShotOnCamera)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(IgnorePrefix)));
        harmony.Patch(AccessTools.Method(typeof(DefOfHelper), nameof(DefOfHelper.EnsureInitializedInCtor)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(IgnorePrefix)));
        harmony.Patch(AccessTools.Method(typeof(ThingOwner), "NotifyAdded", new[] { typeof(Thing) }),
            prefix: new HarmonyMethod(typeof(Driver), nameof(IgnorePrefix)));

        MethodInfo receiveLetter = typeof(LetterStack).GetMethods(InstanceAny)
            .Single(method => method.Name == "ReceiveLetter" && method.GetParameters().Length == 10);
        harmony.Patch(receiveLetter, prefix: new HarmonyMethod(typeof(Driver), nameof(ReceiveLetterPrefix)));

        MethodInfo quality = typeof(QualityUtility).GetMethod("GenerateQualityCreatedByPawn", StaticAny, null,
            new[] { typeof(Pawn), typeof(SkillDef), typeof(bool) }, null)!;
        harmony.Patch(quality, prefix: new HarmonyMethod(typeof(Driver), nameof(ForcedQualityPrefix)));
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

    private static bool WorkerLabelPrefix(ref string __result)
    {
        __result = "ValidationWorker";
        return false;
    }

    private static bool WorkerNamePrefix(ref TaggedString __result)
    {
        __result = "ValidationWorker";
        return false;
    }

    private static bool ProductLabelPrefix(ref string __result)
    {
        __result = "ValidationProduct";
        return false;
    }

    private static bool NeverDisabledPrefix(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool RecordTalePrefix()
    {
        taleCalls++;
        return false;
    }

    private static bool GenerateTitlePrefix(ref string __result)
    {
        __result = "ValidationArtTitle";
        return false;
    }

    private static bool GenerateDescriptionPrefix(ref TaggedString __result)
    {
        __result = "Validation art image description";
        return false;
    }

    private static bool ActiveLanguagePrefix(ref LanguageWorker __result)
    {
        __result = new LanguageWorker_English();
        return false;
    }

    private static bool IgnorePrefix() => false;

    private static bool ReceiveLetterPrefix(TaggedString label, TaggedString text, LetterDef textLetterDef)
    {
        Letters.Add(new LetterRecord(label.RawText, textLetterDef));
        return false;
    }

    private static bool ForcedQualityPrefix(ref QualityCategory __result)
    {
        __result = forcedQuality;
        return false;
    }

    private static void HookLog()
    {
        Hook(typeof(Log), "Message", nameof(LogMessage));
        Hook(typeof(Log), "Warning", nameof(LogWarning));
        Hook(typeof(Log), "Error", nameof(LogError));
        MethodInfo errorOnce = typeof(Log).GetMethod("ErrorOnce", new[] { typeof(string), typeof(int) })!;
        new Harmony(QaHarmonyId + ".log").Patch(errorOnce,
            prefix: new HarmonyMethod(typeof(Driver), nameof(LogErrorOnce)));
    }

    private static void Hook(Type type, string name, string prefixName)
    {
        MethodInfo target = type.GetMethod(name, new[] { typeof(string) })!;
        MethodInfo prefix = typeof(Driver).GetMethod(prefixName, StaticAny)!;
        new Harmony(QaHarmonyId + ".log").Patch(target, prefix: new HarmonyMethod(prefix));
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

    private static void NewWorld()
    {
        game = (Game)RuntimeHelpers.GetUninitializedObject(typeof(Game));
        Set(typeof(Game), "maps", game, new List<Map>());
        game.components = new List<GameComponent>();
        game.uniqueIDsManager = new UniqueIDsManager();
        game.letterStack = new LetterStack();
        Current.Game = game;

        map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
        map.info = new MapInfo { Size = new IntVec3(50, 1, 50) };
        map.haulDestinationManager = new HaulDestinationManager(map);
        game.Maps.Add(map);

        playerFaction = (Faction)RuntimeHelpers.GetUninitializedObject(typeof(Faction));
        Set(typeof(BillRepeatModeDefOf), "RepeatCount", null, new BillRepeatModeDef { defName = "ValidationRepeatCount" });
        Set(typeof(LetterDefOf), "PositiveEvent", null, new LetterDef { defName = "ValidationPositiveEvent" });

        skill = new SkillDef { defName = "ValidationCrafting" };
        worker = NewWorker();
    }

    private static Pawn NewWorker()
    {
        var pawn = (Pawn)RuntimeHelpers.GetUninitializedObject(typeof(Pawn));
        pawn.health = (Pawn_HealthTracker)RuntimeHelpers.GetUninitializedObject(typeof(Pawn_HealthTracker));
        Set(typeof(Pawn_HealthTracker), "healthState", pawn.health, PawnHealthState.Mobile);
        var tracker = (Pawn_SkillTracker)RuntimeHelpers.GetUninitializedObject(typeof(Pawn_SkillTracker));
        var record = (SkillRecord)RuntimeHelpers.GetUninitializedObject(typeof(SkillRecord));
        record.def = skill;
        tracker.skills = new List<SkillRecord> { record };
        pawn.skills = tracker;
        SetThingMap(pawn, map, new IntVec3(12, 0, 10));
        return pawn;
    }

    private static Building_SuperWorkbench NewBench()
    {
        var bench = new Building_SuperWorkbench
        {
            def = new ThingDef
            {
                defName = "UFLIMLT_ValidationPrinter",
                label = "validation printer",
                thingClass = typeof(Building_SuperWorkbench),
                category = ThingCategory.Building,
                size = new IntVec2(3, 3),
                useHitPoints = false,
                hasInteractionCell = true,
                interactionCellOffset = new IntVec3(0, 0, -2),
                comps = new List<CompProperties>(),
            },
        };
        SetThingMap(bench, map, new IntVec3(10, 0, 10));
        return bench;
    }

    private static ThingDef NewProductDef(string name) => new()
    {
        defName = name,
        label = name,
        thingClass = typeof(ThingWithComps),
        category = ThingCategory.Item,
        stackLimit = 75,
        useHitPoints = false,
        destroyable = true,
        comps = new List<CompProperties>
        {
            new() { compClass = typeof(CompQuality) },
            new CompProperties_Art(),
        },
    };

    private static RecipeDef NewRecipe(ThingDef productDef, SkillDef workSkill) => new()
    {
        defName = "UFLIMLT_Recipe_" + productDef.defName,
        label = "validation recipe",
        workAmount = 60f,
        workerClass = typeof(RecipeWorker),
        defaultIngredientFilter = new ThingFilter(),
        products = new List<ThingDefCountClass> { new(productDef, 1) },
        ingredients = new List<IngredientCount>(),
        specialProducts = null,
        workSkill = workSkill,
    };

    private static Bill_Production NewBill(RecipeDef recipe) => new(recipe)
    {
        repeatMode = new BillRepeatModeDef { defName = "UFLIMLT_Forever" },
    };

    private static void SetThingMap(Thing thing, Map? target, IntVec3 position)
    {
        Set(typeof(Thing), "positionInt", thing, position);
        Set(typeof(Thing), "mapIndexOrState", thing, (sbyte)(target?.Index ?? -1));
    }

    private static void Set(Type type, string field, object? instance, object? value) =>
        AccessTools.Field(type, field).SetValue(instance, value);

    private static void SetupFakeRimWorldPaths()
    {
        Type genFilePaths = typeof(GenFilePaths);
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
            "  <version>1.7.5028 rev893</version>\n" +
            "  <activeMods><li>ludeon.rimworld</li></activeMods>\n" +
            "  <knownExpansions />\n" +
            "</ModsConfigData>\n");

        Set(typeof(GenFilePaths), "saveDataPath", null, save);
        Set(typeof(GenFilePaths), "modsFolderPath", null, mods);
        Set(typeof(GenFilePaths), "officialModsFolderPath", null, official);
    }

    private static void SetupPrefs(Assembly gameAssembly)
    {
        Type prefs = gameAssembly.GetType("Verse.Prefs", true)!;
        Type prefsData = gameAssembly.GetType("Verse.PrefsData", true)!;
        Set(prefs, "data", null, Activator.CreateInstance(prefsData));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
    }

    private static bool IsHarnessNoise(string message)
    {
        return message.Contains("off the main thread", StringComparison.Ordinal)
               || message.Contains("from a different thread", StringComparison.Ordinal)
               || message.StartsWith("ERROR: Tried to get a", StringComparison.Ordinal)
               || message.StartsWith("ERROR: Tried to create a", StringComparison.Ordinal)
               || message.StartsWith("ERROR: Attempted to load a graphic", StringComparison.Ordinal)
               || message.StartsWith("WARNING: Tried to use an uninitialized DefOf", StringComparison.Ordinal)
               || message.StartsWith("WARNING: Used UnityData before it's initialized", StringComparison.Ordinal);
    }

    private static void Finish(string mode)
    {
        Check(!Messages.Any(message =>
                message.StartsWith("ERROR: [UFLI Masterwork Letter Toggle]", StringComparison.Ordinal)),
            "Sidecar logged an error: " + string.Join("\n", Messages));
        Check(!Messages.Any(message =>
                message.StartsWith("WARNING: [UFLI Masterwork Letter Toggle]", StringComparison.Ordinal)),
            "Sidecar logged a warning in the supported configuration: " + string.Join("\n", Messages));
        Check(Messages.All(message =>
                IsHarnessNoise(message)
                || !message.StartsWith("ERROR:", StringComparison.Ordinal)
                || message.StartsWith("ERROR: [UFRecipes] Production locked", StringComparison.Ordinal)),
            "Unexpected error log: " + string.Join("\n", Messages.Where(message =>
                message.StartsWith("ERROR:", StringComparison.Ordinal) && !IsHarnessNoise(message))));

        Console.WriteLine($"PASS: {mode}, {checks} checks. User configuration, saves and installed assemblies untouched.");
        Console.WriteLine("NOT TESTED: native game UI, mouse interactions, full mod startup, in-game save/load.");
    }
}
