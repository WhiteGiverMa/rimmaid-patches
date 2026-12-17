using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class Bootstrap
{
    internal const string DefaultGameRoot = @"A:\SteamLibrary\steamapps\common\RimWorld";
    internal const string DefaultHarmonyDirectory = @"A:\SteamLibrary\steamapps\workshop\content\294100\2009463077\1.7\Assemblies";
    internal const string DefaultUfliDll = @"A:\SteamLibrary\steamapps\workshop\content\294100\3651799915\1.7\Assemblies\UFRecipes.dll";

    internal static readonly string GameRoot =
        Environment.GetEnvironmentVariable("RIMWORLD_ROOT") ?? DefaultGameRoot;
    internal static readonly string HarmonyDirectory =
        Environment.GetEnvironmentVariable("HARMONY_DIRECTORY") ?? DefaultHarmonyDirectory;
    internal static readonly string UfliDll =
        Environment.GetEnvironmentVariable("UFLI_DLL") ?? DefaultUfliDll;
    internal static readonly string GameDll = Path.Combine(GameRoot, "Assembly-CSharp.dll");

    internal static string QaRoot = "";
    internal static string Bound = "";

    [ModuleInitializer]
    internal static void Init() => AssemblyLoadContext.Default.Resolving += Resolve;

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
            if (File.Exists(candidate)) return context.LoadFromAssemblyPath(Path.GetFullPath(candidate));
        }

        return null;
    }

    internal static string Sha256(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
}

internal static class Entry
{
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--help")
        {
            Console.WriteLine("Usage: Validation bind|red|green QA_DIRECTORY");
            Console.WriteLine("       Validation drift <missing-ufli|bad-produce|missing-gizmos> QA_DIRECTORY");
            Console.WriteLine("QA-only copies; no game process, installed DLL, user config or save is changed.");
            return 0;
        }

        try
        {
            if (args.Length == 2 && args[0] is "bind" or "red" or "green")
            {
                Bootstrap.QaRoot = Path.GetFullPath(args[1]);
                Bootstrap.Bound = Path.Combine(Bootstrap.QaRoot, "bound");
                if (args[0] == "bind")
                {
                    Bind();
                    return 0;
                }

                InvokeDriver("Driver", args[0]);
                return 0;
            }

            if (args.Length == 3 && args[0] == "drift")
            {
                Bootstrap.QaRoot = Path.GetFullPath(args[2]);
                Bootstrap.Bound = Path.Combine(Bootstrap.QaRoot, "bound");
                InvokeDriver("Drift", args[1]);
                return 0;
            }

            Console.Error.WriteLine("Invalid arguments; use --help.");
            return 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    /// <summary>
    /// Resolves the scenario type by name so a mode that must not load UFRecipes never
    /// has its JIT touch a signature that mentions those types.
    /// </summary>
    private static void InvokeDriver(string typeName, string scenario)
    {
        Type type = typeof(Entry).Assembly.GetType(typeName, throwOnError: true)!;
        type.GetMethod("Run")!.Invoke(null, new object[] { scenario });
    }

    private static void Bind()
    {
        if (Bootstrap.Bound.StartsWith(Bootstrap.GameRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("QA output must be outside the installed game.");
        if (Bootstrap.Bound.StartsWith(Path.GetDirectoryName(Bootstrap.UfliDll)! + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("QA output must be outside the Workshop mod.");

        Directory.CreateDirectory(Bootstrap.Bound);
        Console.WriteLine($"GAME {Bootstrap.GameDll} SHA256={Bootstrap.Sha256(Bootstrap.GameDll)}");
        Console.WriteLine($"UFLI {Bootstrap.UfliDll} SHA256={Bootstrap.Sha256(Bootstrap.UfliDll)}");

        Rewrite(Bootstrap.GameDll, Path.Combine(Bootstrap.Bound, "Assembly-CSharp.dll"), isolateModsConfig: true);
        Rewrite(Bootstrap.UfliDll, Path.Combine(Bootstrap.Bound, "UFRecipes.dll"), isolateModsConfig: false);
        Console.WriteLine("PASS: bind, QA-only Unity reference rebinding; real game and UFRecipes method bodies unchanged.");
    }

    private static void Rewrite(string source, string destination, bool isolateModsConfig)
    {
        using var resolver = new DefaultAssemblyLoader();
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(
            source, new ReaderParameters { AssemblyResolver = resolver.Resolver });
        foreach (AssemblyNameReference reference in assembly.MainModule.AssemblyReferences)
        {
            if (!reference.Name.StartsWith("UnityEngine", StringComparison.Ordinal)) continue;
            reference.Name = "UnityStubs";
            reference.Version = new Version(1, 0, 0, 0);
        }

        if (isolateModsConfig)
        {
            // QA-only: never let ModsConfig initialize or rewrite the player's configuration.
            MethodDefinition initializer = assembly.MainModule.GetType("Verse.ModsConfig").Methods
                .Single(method => method.Name == ".cctor");
            initializer.Body.Instructions.Clear();
            initializer.Body.ExceptionHandlers.Clear();
            initializer.Body.Variables.Clear();
            initializer.Body.GetILProcessor().Emit(OpCodes.Ret);
        }

        assembly.Write(destination);
    }

    private sealed class DefaultAssemblyLoader : IDisposable
    {
        internal DefaultAssemblyResolver Resolver { get; } = new();

        internal DefaultAssemblyLoader()
        {
            Resolver.AddSearchDirectory(Bootstrap.GameRoot);
            Resolver.AddSearchDirectory(Bootstrap.HarmonyDirectory);
            Resolver.AddSearchDirectory(Path.GetDirectoryName(Bootstrap.UfliDll)!);
        }

        public void Dispose() => Resolver.Dispose();
    }
}
