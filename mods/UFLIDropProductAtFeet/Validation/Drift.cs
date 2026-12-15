using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;
using WhiteGiver.UFLI.DropProductAtFeet;

/// <summary>
/// Fail-closed drift harness. Each scenario runs in its own process so Harmony state is clean.
/// This type deliberately names no UFRecipes type: <c>missing-ufli</c> must prove the sidecar
/// installs nothing when the upstream assembly is truly absent.
/// </summary>
internal static class Drift
{
    private const BindingFlags StaticAny = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags InstanceAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const string UpstreamTypeName = "UFRecipes.Building_SuperWorkbench";
    private const string Owner = DropProductAtFeet.HarmonyId;
    private const string QaHarmonyId = "validation.ufli.dropproductatfeet.drift";

    private static readonly List<string> Messages = new();
    private static int checks;

    public static void Run(string scenario)
    {
        HookLog();
        SetupFakeRimWorldPaths();
        SetupPrefs();
        NewWorld();

        switch (scenario)
        {
            case "missing-ufli":
                MissingUfli();
                break;
            case "bad-deliver":
                BadDeliver();
                break;
            case "bad-near":
                BadNear();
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

        UFLIDropProductAtFeetMod.Settings = new DropProductAtFeetSettings();
        DropProductAtFeet.Apply();

        Check(OwnedHooks() == 0, $"missing-ufli installed {OwnedHooks()} hook(s); expected 0.");
        Check(Messages.Any(message => message.StartsWith("WARNING: [UFLI Drop Product At Feet]",
                StringComparison.Ordinal)),
            "missing-ufli must log a clear warning.");
        Console.WriteLine("PASS: drift missing-ufli, 0 hooks, warning logged.");
    }

    private static void BadDeliver()
    {
        Assembly synthetic = BuildSynthetic(validDeliver: false, includeNear: true);
        AddMod("kindseal.ufli", synthetic);
        Check(LoadedModManager.RunningModsListForReading.Count == 1,
            "bad-deliver must register one synthetic UFLI mod.");
        Type benchType = synthetic.GetType(UpstreamTypeName, true)!;
        MethodInfo deliver = benchType.GetMethod("DeliverProduct", InstanceAny, null, new[] { typeof(Thing) }, null)!;

        UFLIDropProductAtFeetMod.Settings = new DropProductAtFeetSettings();
        DropProductAtFeet.Apply();

        Check(OwnedHooks() == 0, $"bad-deliver installed {OwnedHooks()} hook(s); expected fail-closed with 0.");
        Patches? patches = Harmony.GetPatchInfo(deliver);
        Check(patches == null || patches.Owners.All(owner => owner != Owner),
            "bad-deliver must not patch the drifted DeliverProduct.");
        Check(Messages.Any(message => message.StartsWith("ERROR: [UFLI Drop Product At Feet]",
                StringComparison.Ordinal) && message.Contains("changed shape", StringComparison.Ordinal)),
            "bad-deliver must log a clear shape error.");
        Console.WriteLine("PASS: drift bad-deliver, 0 hooks, fail-closed error logged.");
    }

    private static void BadNear()
    {
        Assembly synthetic = BuildSynthetic(validDeliver: true, includeNear: false);
        AddMod("kindseal.ufli", synthetic);
        Type benchType = synthetic.GetType(UpstreamTypeName, true)!;
        MethodInfo deliver = benchType.GetMethod("DeliverProduct", InstanceAny, null, new[] { typeof(Thing) }, null)!;

        UFLIDropProductAtFeetMod.Settings = new DropProductAtFeetSettings();
        DropProductAtFeet.Apply();

        Check(OwnedHooks() == 0, $"bad-near installed {OwnedHooks()} hook(s); expected fail-closed with 0.");
        Patches? patches = Harmony.GetPatchInfo(deliver);
        Check(patches == null || patches.Owners.All(owner => owner != Owner),
            "bad-near must not half-patch DeliverProduct.");
        Check(Messages.Any(message => message.StartsWith("ERROR: [UFLI Drop Product At Feet]",
                StringComparison.Ordinal) && message.Contains("changed shape", StringComparison.Ordinal)),
            "bad-near must log a clear shape error.");
        Console.WriteLine("PASS: drift bad-near, 0 hooks, fail-closed error logged.");
    }

    private static void MissingGizmos()
    {
        Assembly synthetic = BuildSynthetic(validDeliver: true, includeNear: true);
        AddMod("kindseal.ufli", synthetic);
        Type benchType = synthetic.GetType(UpstreamTypeName, true)!;
        MethodInfo deliver = benchType.GetMethod("DeliverProduct", InstanceAny, null, new[] { typeof(Thing) }, null)!;

        UFLIDropProductAtFeetMod.Settings = new DropProductAtFeetSettings();
        DropProductAtFeet.Apply();

        Patches? patches = Harmony.GetPatchInfo(deliver);
        Check(patches != null
              && patches.Prefixes.Count(patch => patch.owner == Owner) == 1,
            "missing-gizmos must still install exactly one DeliverProduct prefix. " +
            $"hooks={OwnedHooks()}, messages={string.Join(" | ", Messages)}");
        Check(OwnedHooks() == 1, $"missing-gizmos expected 1 hook, got {OwnedHooks()}.");
        Check(Messages.Any(message => message.StartsWith("WARNING: [UFLI Drop Product At Feet]",
                StringComparison.Ordinal) && message.Contains("GetGizmos", StringComparison.Ordinal)),
            "missing-gizmos must warn about the absent declared GetGizmos.");
        Check(Messages.All(message => !message.StartsWith("ERROR: [UFLI Drop Product At Feet]",
                StringComparison.Ordinal)),
            "missing-gizmos must not log an error.");

        // Functional proof: the prefix runs and invokes the synthetic private
        // PlaceProductNear through the DynamicMethod delegate.
        object bench = RuntimeHelpers.GetUninitializedObject(benchType);
        SetThingMap(bench, 0, new IntVec3(10, 0, 10));
        Thing product = ThingMaker.MakeThing(new ThingDef
        {
            defName = "UFLIDPAF_DriftProduct",
            label = "drift product",
            thingClass = typeof(ThingWithComps),
            category = ThingCategory.Item,
            stackLimit = 75,
            useHitPoints = false,
            comps = new List<CompProperties>(),
        });

        deliver.Invoke(bench, new object?[] { product });
        int nearCalls = (int)benchType.GetField("NearCalls", StaticAny)!.GetValue(null)!;
        Check(nearCalls == 1, $"missing-gizmos: expected one delegated PlaceProductNear call, got {nearCalls}.");
        Console.WriteLine("PASS: drift missing-gizmos, 1 core hook, gizmo warning, delegated delivery verified.");
    }

    /// <summary>
    /// QA-only dynamic UFRecipes replacement: type <c>UFRecipes.Building_SuperWorkbench</c>
    /// deriving from <see cref="Building_WorkTable"/> so the sidecar's Building __instance
    /// prefix can bind. Deliberately declares no GetGizmos override.
    /// </summary>
    private static Assembly BuildSynthetic(bool validDeliver, bool includeNear)
    {
        var assemblyName = new AssemblyName("UFRecipes");
        AssemblyBuilder assembly = AssemblyBuilder.DefineDynamicAssembly(assemblyName, AssemblyBuilderAccess.Run);
        ModuleBuilder module = assembly.DefineDynamicModule("UFRecipes");
        TypeBuilder type = module.DefineType(UpstreamTypeName,
            TypeAttributes.Public | TypeAttributes.Class, typeof(Building_WorkTable));

        MethodBuilder? near = null;
        if (includeNear)
        {
            FieldBuilder nearCalls = type.DefineField("NearCalls", typeof(int),
                FieldAttributes.Public | FieldAttributes.Static);
            near = type.DefineMethod("PlaceProductNear",
                MethodAttributes.Private | MethodAttributes.HideBySig, typeof(void), new[] { typeof(Thing) });
            near.DefineParameter(1, ParameterAttributes.None, "product");
            ILGenerator nearIl = near.GetILGenerator();
            nearIl.Emit(OpCodes.Ldsfld, nearCalls);
            nearIl.Emit(OpCodes.Ldc_I4_1);
            nearIl.Emit(OpCodes.Add);
            nearIl.Emit(OpCodes.Stsfld, nearCalls);
            nearIl.Emit(OpCodes.Ret);
        }

        MethodBuilder deliver = type.DefineMethod("DeliverProduct",
            (validDeliver ? MethodAttributes.Private : MethodAttributes.Public) | MethodAttributes.HideBySig,
            typeof(void), new[] { typeof(Thing) });
        deliver.DefineParameter(1, ParameterAttributes.None, "product");
        ILGenerator il = deliver.GetILGenerator();
        if (near != null)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, near);
        }
        il.Emit(OpCodes.Ret);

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
        Current.Game = game;

        var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
        map.info = new MapInfo { Size = new IntVec3(50, 1, 50) };
        map.haulDestinationManager = new HaulDestinationManager(map);
        game.Maps.Add(map);
    }

    private static void Set(Type type, string field, object? instance, object? value) =>
        type.GetField(field, InstanceAny | StaticAny)!.SetValue(instance, value);

    private static void SetThingMap(object thing, int mapIndex, IntVec3 position)
    {
        typeof(Thing).GetField("positionInt", InstanceAny)!.SetValue(thing, position);
        typeof(Thing).GetField("mapIndexOrState", InstanceAny)!.SetValue(thing, (sbyte)mapIndex);
    }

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
        Set(typeof(Prefs), "data", null, Activator.CreateInstance(typeof(PrefsData)));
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
