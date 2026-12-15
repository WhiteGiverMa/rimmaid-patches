using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Mono.Cecil;

internal static class Bootstrap
{
    internal const string DefaultGameRoot = @"A:\SteamLibrary\steamapps\common\RimWorld";
    internal const string DefaultHarmonyDirectory = @"A:\SteamLibrary\steamapps\workshop\content\294100\2009463077\1.7\Assemblies";
    internal const string DefaultUfliDll = @"A:\SteamLibrary\steamapps\workshop\content\294100\3651799915\1.7\Assemblies\UFRecipes.dll";
    internal const string DefaultQa = @"C:\Users\A1337\AppData\Local\Temp\opencode\ufli-dropproduct-20261216";

    internal const string ExpectedGameSha256 = "2c7329071431f108378cc1d2c2b0d2a3dcebd5d3053d7bd4f60684fd00966919";
    internal const string ExpectedUfliSha256 = "cc1eea4248366ce6f0a227d6b59f94239221c3ff8b2f75aaa5f932de67f2a363";

    internal static readonly string GameRoot =
        Environment.GetEnvironmentVariable("RIMWORLD_ROOT") ?? DefaultGameRoot;
    internal static readonly string HarmonyDirectory =
        Environment.GetEnvironmentVariable("HARMONY_DIRECTORY") ?? DefaultHarmonyDirectory;
    internal static readonly string UfliDll =
        Environment.GetEnvironmentVariable("UFLI_DLL") ?? DefaultUfliDll;
    internal static readonly string SidecarDll =
        Environment.GetEnvironmentVariable("SIDECAR_DLL") ??
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "1.7", "Assemblies", "UFLIDropProductAtFeet.dll"));
    internal static string QaRoot =
        Environment.GetEnvironmentVariable("UFLI_QA_DIR") ?? DefaultQa;
    internal static string Bound = Path.Combine(QaRoot, "bound");

    [ModuleInitializer]
    internal static void Init()
    {
        AssemblyLoadContext.Default.Resolving += Resolve;
    }

    private static Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
    {
        foreach (Assembly loaded in context.Assemblies)
        {
            if (string.Equals(loaded.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase))
                return loaded;
        }

        foreach (string directory in new[] { Bound, GameRoot, HarmonyDirectory, Path.GetDirectoryName(UfliDll)! })
        {
            string candidate = Path.Combine(directory, name.Name + ".dll");
            if (File.Exists(candidate)) return context.LoadFromAssemblyPath(candidate);
        }
        return null;
    }

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

internal static class Entry
{
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--help")
        {
            Console.WriteLine("Usage: Validation bind|red|green [QA_DIRECTORY]");
            Console.WriteLine("       Validation drift <missing-ufli|bad-deliver|bad-near|missing-gizmos> [QA_DIRECTORY]");
            Console.WriteLine("Only bind writes QA copies; no game process, save, Workshop file or installed assembly is changed.");
            return 0;
        }

        string command;
        string? scenario = null;
        string qa = Bootstrap.DefaultQa;

        if (args.Length is >= 1 and <= 2 && args[0] is "bind" or "red" or "green")
        {
            command = args[0];
            if (args.Length == 2) qa = args[1];
        }
        else if (args.Length is 2 or 3 && args[0] == "drift")
        {
            command = "drift";
            scenario = args[1];
            if (args.Length == 3) qa = args[2];
        }
        else
        {
            Console.Error.WriteLine("Invalid arguments; use --help.");
            return 1;
        }

        Bootstrap.QaRoot = Path.GetFullPath(qa);
        Bootstrap.Bound = Path.Combine(Bootstrap.QaRoot, "bound");

        try
        {
            if (command == "bind") Bind(Bootstrap.QaRoot);
            else if (command == "drift") Drift.Run(scenario!);
            else Driver.Run(command);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void Bind(string qa)
    {
        string bound = Path.Combine(qa, "bound");
        Directory.CreateDirectory(bound);

        if (bound.StartsWith(Bootstrap.GameRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("QA output must be outside the installed game.");
        if (bound.StartsWith(Path.GetDirectoryName(Bootstrap.UfliDll)! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("QA output must be outside the Workshop mod.");

        string gameDll = Path.Combine(Bootstrap.GameRoot, "Assembly-CSharp.dll");
        RequireFileHash(gameDll, Bootstrap.ExpectedGameSha256, "Assembly-CSharp.dll");
        RequireFileHash(Bootstrap.UfliDll, Bootstrap.ExpectedUfliSha256, "UFRecipes.dll");
        RequireSidecarShape();
        RequireUfliContract();

        RewriteUnityReferences(gameDll, Path.Combine(bound, "Assembly-CSharp.dll"));
        RewriteUnityReferences(Bootstrap.UfliDll, Path.Combine(bound, "UFRecipes.dll"));

        string sidecarSha = Bootstrap.Sha256(Bootstrap.SidecarDll);
        string sourceDll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "Source", "bin", "Release", "net10.0", "UFLIDropProductAtFeet.dll"));
        if (File.Exists(sourceDll))
        {
            string sourceSha = Bootstrap.Sha256(sourceDll);
            if (!string.Equals(sourceSha, sidecarSha, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Shipped DLL does not match the Release build: {sidecarSha} != {sourceSha}");
            Console.WriteLine($"PASS: shipped DLL matches Source build ({sidecarSha}).");
        }

        File.WriteAllText(Path.Combine(qa, "bind.txt"),
            $"game={Bootstrap.GameRoot}\n" +
            $"ufli={Bootstrap.UfliDll}\n" +
            $"harmony={Bootstrap.HarmonyDirectory}\n" +
            $"sidecar={Bootstrap.SidecarDll}\n" +
            $"bound={bound}\n" +
            $"gameSha256={Bootstrap.Sha256(gameDll)}\n" +
            $"ufliSha256={Bootstrap.Sha256(Bootstrap.UfliDll)}\n" +
            $"sidecarSha256={sidecarSha}\n" +
            "sidecarAssemblyReferences=Assembly-CSharp,UnityStubs,0Harmony,System.*\n" +
            "ufrecipesReference=none\n");
        Console.WriteLine("PASS: QA-only Unity reference binding; real game and UFRecipes method bodies remain unchanged.");
        Console.WriteLine($"Assembly-CSharp sha256={Bootstrap.Sha256(gameDll)}");
        Console.WriteLine($"UFRecipes sha256={Bootstrap.Sha256(Bootstrap.UfliDll)}");
        Console.WriteLine($"sidecar sha256={sidecarSha} (zero UFRecipes assembly reference)");
    }

    private static void RequireFileHash(string path, string expected, string label)
    {
        string actual = Bootstrap.Sha256(path);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
            throw new InvalidOperationException($"Baseline drift: {label} sha256={actual}, expected {expected}.");
    }

    private static void RequireSidecarShape()
    {
        using AssemblyDefinition sidecar = AssemblyDefinition.ReadAssembly(Bootstrap.SidecarDll);
        foreach (AssemblyNameReference reference in sidecar.MainModule.AssemblyReferences)
        {
            if (string.Equals(reference.Name, "UFRecipes", StringComparison.Ordinal))
                throw new InvalidOperationException("Sidecar must not reference UFRecipes at compile time.");
        }

        ModuleDefinition module = sidecar.MainModule;
        TypeDefinition? settings = module.Types.FirstOrDefault(type =>
            type.FullName == "WhiteGiver.UFLI.DropProductAtFeet.DropProductAtFeetSettings");
        TypeDefinition? drop = module.Types.FirstOrDefault(type =>
            type.FullName == "WhiteGiver.UFLI.DropProductAtFeet.DropProductAtFeet");
        if (settings == null || drop == null)
            throw new InvalidOperationException("Sidecar public types changed shape.");
        if (!settings.Fields.Any(field => field.Name == "dropAtFeet" && field.FieldType.FullName == "System.Boolean"))
            throw new InvalidOperationException("Sidecar lost the dropAtFeet setting field.");
        if (!drop.Methods.Any(method => method.Name == "Apply" && method.IsPublic))
            throw new InvalidOperationException("Sidecar lost the public Apply entry point.");
    }

    private static void RequireUfliContract()
    {
        using AssemblyDefinition ufli = AssemblyDefinition.ReadAssembly(Bootstrap.UfliDll);
        TypeDefinition? bench = ufli.MainModule.Types.FirstOrDefault(type =>
            type.FullName == "UFRecipes.Building_SuperWorkbench");
        if (bench == null) throw new InvalidOperationException("UFRecipes.Building_SuperWorkbench not found.");

        foreach (string name in new[] { "DeliverProduct", "PlaceProductNear" })
        {
            MethodDefinition? method = bench.Methods.FirstOrDefault(candidate =>
                candidate.Name == name && candidate.IsPrivate && !candidate.IsStatic &&
                candidate.ReturnType.FullName == "System.Void" &&
                candidate.Parameters.Count == 1 &&
                candidate.Parameters[0].ParameterType.FullName == "Verse.Thing");
            if (method == null)
                throw new InvalidOperationException($"Baseline drift: UFRecipes.Building_SuperWorkbench.{name}(Thing) shape changed.");
        }
    }

    private static void RewriteUnityReferences(string source, string destination)
    {
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Bootstrap.GameRoot);
        resolver.AddSearchDirectory(Bootstrap.HarmonyDirectory);
        resolver.AddSearchDirectory(Path.GetDirectoryName(Bootstrap.UfliDll)!);
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(
            source, new ReaderParameters { AssemblyResolver = resolver });
        foreach (AssemblyNameReference reference in assembly.MainModule.AssemblyReferences)
        {
            if (!reference.Name.StartsWith("UnityEngine", StringComparison.Ordinal)) continue;
            reference.Name = "UnityStubs";
            reference.Version = new Version(1, 0, 0, 0);
        }
        assembly.Write(destination);
    }
}
