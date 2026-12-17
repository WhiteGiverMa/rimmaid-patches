using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using WhiteGiver.UFLI.MasterworkLetterToggle;

/// <summary>
/// Fail-closed drift harness. Each scenario runs in its own process so Harmony state is clean.
/// This type deliberately names no UFRecipes type: <c>missing-ufli</c> must prove the sidecar
/// installs nothing when the upstream assembly is truly absent.
/// </summary>
public static class Drift
{
    private const BindingFlags StaticAny = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags InstanceAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const string Owner = MasterworkLetterToggle.HarmonyId;
    private const string QaHarmonyId = "validation.ufli.masterworklettertoggle.drift";

    private static readonly List<string> Messages = new();
    private static readonly List<string> Letters = new();
    private static Faction? playerFaction;
    private static Pawn worker = null!;
    private static int checks;

    public static void Run(string scenario)
    {
        HookLog();
        SetupFakeRimWorldPaths();
        SetupPrefs();
        NewWorld();
        Harmony qa = new(QaHarmonyId + "." + scenario);
        PatchSeams(qa);

        switch (scenario)
        {
            case "missing-ufli":
                MissingUfli();
                break;
            case "bad-produce":
                BadProduce();
                break;
            case "missing-gizmos":
                MissingGizmos();
                break;
            default:
                throw new ArgumentException($"Unknown drift scenario '{scenario}'.");
        }

        Finish(scenario);
    }

    private static void MissingUfli()
    {
        Check(AppDomain.CurrentDomain.GetAssemblies().All(assembly =>
                assembly.GetName().Name != "UFRecipes"),
            "missing-ufli must not load UFRecipes.");
        Check(LoadedModManager.RunningModsListForReading.Count == 0,
            "missing-ufli must run with an empty mod list.");

        MasterworkLetterToggle.Apply();

        Check(OwnedHooks() == 0, $"missing-ufli installed {OwnedHooks()} hook(s); expected 0.");
        Check(Messages.Any(message => message.StartsWith("WARNING: [UFLI Masterwork Letter Toggle]",
                StringComparison.Ordinal)),
            "missing-ufli must log a clear warning.");
        Console.WriteLine("PASS: drift missing-ufli, 0 hooks, warning logged.");
    }

    private static void BadProduce()
    {
        Assembly synthetic = BuildSynthetic(validProduce: false);
        AddMod("kindseal.ufli", synthetic);
        Check(LoadedModManager.RunningModsListForReading.Count == 1, "bad-produce must register one synthetic UFLI mod.");

        MasterworkLetterToggle.Apply();

        Check(OwnedHooks() == 0, $"bad-produce installed {OwnedHooks()} hook(s); expected fail-closed with 0.");
        MethodInfo notification = typeof(QualityUtility).GetMethod(
            "SendCraftNotification", new[] { typeof(Thing), typeof(Pawn) })!;
        Patches? notificationPatches = Harmony.GetPatchInfo(notification);
        Check(notificationPatches == null
              || notificationPatches.Owners.All(owner => owner != Owner),
            "bad-produce must not half-patch SendCraftNotification.");
        Check(Messages.Any(message => message.StartsWith("ERROR: [UFLI Masterwork Letter Toggle]",
                StringComparison.Ordinal)),
            "bad-produce must log a clear error.");
        Console.WriteLine("PASS: drift bad-produce, 0 hooks, fail-closed error logged.");
    }

    private static void MissingGizmos()
    {
        Assembly synthetic = BuildSynthetic(validProduce: true);
        AddMod("kindseal.ufli", synthetic);
        Type benchType = synthetic.GetType("UFRecipes.Building_SuperWorkbench", true)!;
        MethodInfo produce = benchType.GetMethod("Produce", InstanceAny, null, new[] { typeof(Pawn) }, null)!;
        MethodInfo notification = typeof(QualityUtility).GetMethod(
            "SendCraftNotification", new[] { typeof(Thing), typeof(Pawn) })!;

        UFLIMasterworkLetterToggleMod.Settings = new MasterworkLetterToggleSettings();
        MasterworkLetterToggle.Apply();

        Patches? producePatches = Harmony.GetPatchInfo(produce);
        Check(producePatches != null
              && producePatches.Prefixes.Count(patch => patch.owner == Owner) == 1
              && producePatches.Finalizers.Count(patch => patch.owner == Owner) == 1,
            "missing-gizmos must still install exactly one Produce prefix and finalizer.");
        Patches? notificationPatches = Harmony.GetPatchInfo(notification);
        Check(notificationPatches != null
              && notificationPatches.Prefixes.Count(patch => patch.owner == Owner) == 1,
            "missing-gizmos must still install the SendCraftNotification prefix.");
        Check(OwnedHooks() == 3, $"missing-gizmos expected 3 hooks, got {OwnedHooks()}.");
        Check(Messages.Any(message => message.StartsWith("WARNING: [UFLI Masterwork Letter Toggle]",
                StringComparison.Ordinal) && message.Contains("GetGizmos", StringComparison.Ordinal)),
            "missing-gizmos must warn about the absent GetGizmos.");
        Check(Messages.All(message => !message.StartsWith("ERROR: [UFLI Masterwork Letter Toggle]",
                StringComparison.Ordinal)),
            "missing-gizmos must not log an error.");

        // Functional proof: the synthetic Produce calls the real SendCraftNotification,
        // exactly like UFLI's Produce -> GenRecipe.PostProcessProduct chain does.
        ThingDef productDef = new()
        {
            defName = "UFLIMLT_DriftProduct",
            label = "drift product",
            thingClass = typeof(ThingWithComps),
            category = ThingCategory.Item,
            stackLimit = 75,
            useHitPoints = false,
            comps = new List<CompProperties> { new() { compClass = typeof(CompQuality) } },
        };
        Thing product = ThingMaker.MakeThing(productDef);
        product.TryGetComp<CompQuality>()!.SetQuality(QualityCategory.Masterwork, ArtGenerationContext.Colony);
        benchType.GetField("Product", StaticAny)!.SetValue(null, product);
        object bench = Activator.CreateInstance(benchType)!;
        MethodInfo produceInvoker = produce;

        UFLIMasterworkLetterToggleMod.Settings!.showMasterworkLetters = false;
        produceInvoker.Invoke(bench, new object?[] { worker });
        Check(!MasterworkLetterToggle.InPrinterProduction, "missing-gizmos must close the printer scope.");
        Check(Letters.Count == 0, $"missing-gizmos default must silence the letter, got {Letters.Count}.");

        UFLIMasterworkLetterToggleMod.Settings.showMasterworkLetters = true;
        produceInvoker.Invoke(bench, new object?[] { worker });
        Check(Letters.Count == 1, "missing-gizmos must restore the letter when the toggle is on.");
        Console.WriteLine("PASS: drift missing-gizmos, 3 core hooks, gizmo warning, toggle verified.");
    }

    /// <summary>
    /// QA-only dynamic UFRecipes replacement: type <c>UFRecipes.Building_SuperWorkbench</c>
    /// with either a drifted Produce(int) or a valid Produce(Pawn) and no GetGizmos.
    /// </summary>
    private static Assembly BuildSynthetic(bool validProduce)
    {
        var assemblyName = new AssemblyName("UFRecipes");
        AssemblyBuilder assembly = AssemblyBuilder.DefineDynamicAssembly(assemblyName, AssemblyBuilderAccess.Run);
        ModuleBuilder module = assembly.DefineDynamicModule("UFRecipes");
        TypeBuilder type = module.DefineType("UFRecipes.Building_SuperWorkbench",
            TypeAttributes.Public | TypeAttributes.Class);

        if (validProduce)
        {
            FieldBuilder productField = type.DefineField("Product", typeof(Thing),
                FieldAttributes.Public | FieldAttributes.Static);
            MethodBuilder produce = type.DefineMethod("Produce",
                MethodAttributes.Public | MethodAttributes.HideBySig, typeof(void), new[] { typeof(Pawn) });
            ILGenerator il = produce.GetILGenerator();
            il.Emit(OpCodes.Ldsfld, productField);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, typeof(QualityUtility).GetMethod(
                "SendCraftNotification", new[] { typeof(Thing), typeof(Pawn) })!);
            il.Emit(OpCodes.Ret);
        }
        else
        {
            MethodBuilder produce = type.DefineMethod("Produce",
                MethodAttributes.Public | MethodAttributes.HideBySig, typeof(void), new[] { typeof(int) });
            produce.GetILGenerator().Emit(OpCodes.Ret);
        }

        return type.CreateTypeInfo()!.Assembly;
    }

    private static int OwnedHooks()
    {
        int count = 0;
        foreach (MethodBase method in Harmony.GetAllPatchedMethods())
        {
            Patches? patches = Harmony.GetPatchInfo(method);
            if (patches == null) continue;
            count += patches.Prefixes.Count(patch => patch.owner == Owner);
            count += patches.Postfixes.Count(patch => patch.owner == Owner);
            count += patches.Finalizers.Count(patch => patch.owner == Owner);
            count += patches.Transpilers.Count(patch => patch.owner == Owner);
        }

        return count;
    }

    private static void PatchSeams(Harmony harmony)
    {
        harmony.Patch(AccessTools.PropertyGetter(typeof(Faction), nameof(Faction.OfPlayer)),
            prefix: new HarmonyMethod(typeof(Drift), nameof(PlayerFactionPrefix)));
        harmony.Patch(AccessTools.Method(typeof(Translator), "Translate", new[] { typeof(string) }),
            prefix: new HarmonyMethod(typeof(Drift), nameof(TranslatePrefix)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.LabelShort)),
            prefix: new HarmonyMethod(typeof(Drift), nameof(WorkerLabelPrefix)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.NameFullColored)),
            prefix: new HarmonyMethod(typeof(Drift), nameof(WorkerNamePrefix)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.LabelShort)),
            prefix: new HarmonyMethod(typeof(Drift), nameof(ProductLabelPrefix)));
        harmony.Patch(AccessTools.Method(typeof(Verse.Sound.SoundStarter),
                nameof(Verse.Sound.SoundStarter.PlayOneShotOnCamera)),
            prefix: new HarmonyMethod(typeof(Drift), nameof(IgnorePrefix)));
        harmony.Patch(AccessTools.Method(typeof(DefOfHelper), nameof(DefOfHelper.EnsureInitializedInCtor)),
            prefix: new HarmonyMethod(typeof(Drift), nameof(IgnorePrefix)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Find), nameof(Find.ActiveLanguageWorker)),
            prefix: new HarmonyMethod(typeof(Drift), nameof(ActiveLanguagePrefix)));

        MethodInfo receiveLetter = typeof(LetterStack).GetMethods(InstanceAny)
            .Single(method => method.Name == "ReceiveLetter" && method.GetParameters().Length == 10);
        harmony.Patch(receiveLetter, prefix: new HarmonyMethod(typeof(Drift), nameof(ReceiveLetterPrefix)));
    }

    private static bool PlayerFactionPrefix(ref Faction __result)
    {
        __result = playerFaction!;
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

    private static bool IgnorePrefix() => false;

    private static bool ActiveLanguagePrefix(ref LanguageWorker __result)
    {
        __result = new LanguageWorker_English();
        return false;
    }

    private static bool ReceiveLetterPrefix(TaggedString label, TaggedString text, LetterDef textLetterDef)
    {
        Letters.Add(label.RawText);
        return false;
    }

    private static void HookLog()
    {
        Hook("Message", nameof(LogMessage));
        Hook("Warning", nameof(LogWarning));
        Hook("Error", nameof(LogError));
        MethodInfo errorOnce = typeof(Log).GetMethod("ErrorOnce", new[] { typeof(string), typeof(int) })!;
        new Harmony(QaHarmonyId + ".log").Patch(errorOnce,
            prefix: new HarmonyMethod(typeof(Drift), nameof(LogErrorOnce)));
    }

    private static void Hook(string name, string prefixName)
    {
        MethodInfo target = typeof(Log).GetMethod(name, new[] { typeof(string) })!;
        MethodInfo prefix = typeof(Drift).GetMethod(prefixName, StaticAny)!;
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
        var game = (Game)RuntimeHelpers.GetUninitializedObject(typeof(Game));
        Set(typeof(Game), "maps", game, new List<Map>());
        game.components = new List<GameComponent>();
        game.uniqueIDsManager = new UniqueIDsManager();
        game.letterStack = new LetterStack();
        Current.Game = game;

        var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
        map.info = new MapInfo { Size = new IntVec3(50, 1, 50) };
        map.haulDestinationManager = new HaulDestinationManager(map);
        game.Maps.Add(map);

        playerFaction = (Faction)RuntimeHelpers.GetUninitializedObject(typeof(Faction));
        Set(typeof(LetterDefOf), "PositiveEvent", null, new LetterDef { defName = "ValidationPositiveEvent" });

        worker = (Pawn)RuntimeHelpers.GetUninitializedObject(typeof(Pawn));
        worker.health = (Pawn_HealthTracker)RuntimeHelpers.GetUninitializedObject(typeof(Pawn_HealthTracker));
        Set(typeof(Pawn_HealthTracker), "healthState", worker.health, PawnHealthState.Mobile);
    }

    private static void Set(Type type, string field, object? instance, object? value) =>
        AccessTools.Field(type, field).SetValue(instance, value);

    private static void SetupFakeRimWorldPaths()
    {
        string save = Path.Combine(Bootstrap.QaRoot, "fake-save");
        string mods = Path.Combine(Bootstrap.QaRoot, "fake-mods");
        string official = Path.Combine(Bootstrap.GameRoot, "Data");
        Directory.CreateDirectory(Path.Combine(save, "Config"));
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(official);

        Set(typeof(GenFilePaths), "saveDataPath", null, save);
        Set(typeof(GenFilePaths), "modsFolderPath", null, mods);
        Set(typeof(GenFilePaths), "officialModsFolderPath", null, official);
    }

    private static void SetupPrefs()
    {
        Type prefs = typeof(Prefs);
        Type prefsData = typeof(PrefsData);
        Set(prefs, "data", null, Activator.CreateInstance(prefsData));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
    }

    private static void Finish(string scenario)
    {
        Console.WriteLine($"PASS: drift {scenario}, {checks} checks. User configuration, saves and installed assemblies untouched.");
        Console.WriteLine("NOT TESTED: native game UI, mouse interactions, full mod startup, in-game save/load.");
    }
}
