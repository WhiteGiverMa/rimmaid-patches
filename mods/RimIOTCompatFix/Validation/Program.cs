using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class Entry
{
    private static readonly string GameRoot = Environment.GetEnvironmentVariable("RIMWORLD_ROOT") ?? @"A:\SteamLibrary\steamapps\common\RimWorld";
    private static readonly string WorkshopRoot = Environment.GetEnvironmentVariable("RIMWORLD_WORKSHOP_ROOT") ?? @"A:\SteamLibrary\steamapps\workshop\content\294100";
    private static readonly string HarmonyDirectory = Path.Combine(WorkshopRoot, "2009463077", "1.7", "Assemblies");
    private static readonly string RimIotDirectory = Path.Combine(WorkshopRoot, "3723972815", "1.6", "Assemblies");
    private static readonly string AsfDirectory = Path.Combine(WorkshopRoot, "3033901359", "1.6", "Assemblies");

    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--help")
        {
            Console.WriteLine("Usage: Validation bind|red|green QA_DIRECTORY");
            Console.WriteLine("Only bind writes Cecil-adjusted QA copies; installed game and Workshop assemblies are never modified.");
            return 0;
        }
        if (args.Length != 2 || args[0] is not ("bind" or "red" or "green"))
        {
            Console.Error.WriteLine("Invalid arguments; use --help.");
            return 1;
        }

        string bound = Path.Combine(Path.GetFullPath(args[1]), "bound");
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            foreach (string directory in new[] { bound, GameRoot, HarmonyDirectory, RimIotDirectory, AsfDirectory })
            {
                string candidate = Path.Combine(directory, name.Name + ".dll");
                if (File.Exists(candidate)) return context.LoadFromAssemblyPath(candidate);
            }
            return null;
        };
        try
        {
            if (args[0] == "bind") Bind(bound);
            else Driver.Run(args[0], bound);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void Bind(string bound)
    {
        string fullBound = Path.GetFullPath(bound);
        foreach (string forbidden in new[] { GameRoot, WorkshopRoot })
        {
            string prefix = Path.GetFullPath(forbidden).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (fullBound.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("QA output must be outside installed game and Workshop directories.");
        }
        Directory.CreateDirectory(fullBound);
        VerifyBaselineHashes();
        using var resolver = new DefaultAssemblyResolver();
        foreach (string directory in new[] { GameRoot, HarmonyDirectory, RimIotDirectory, AsfDirectory }) resolver.AddSearchDirectory(directory);

        using (AssemblyDefinition game = AssemblyDefinition.ReadAssembly(Path.Combine(GameRoot, "Assembly-CSharp.dll"),
                   new ReaderParameters { AssemblyResolver = resolver }))
        {
            foreach (string name in new[] { "Verse.ModsConfig", "Verse.ModLister", "Verse.BaseContent" })
            {
                MethodDefinition initializer = game.MainModule.GetType(name).Methods.Single(method => method.Name == ".cctor");
                initializer.Body.Instructions.Clear();
                initializer.Body.ExceptionHandlers.Clear();
                initializer.Body.Variables.Clear();
                initializer.Body.GetILProcessor().Emit(OpCodes.Ret);
            }
            game.Write(Path.Combine(fullBound, "Assembly-CSharp.dll"));
        }

        using AssemblyDefinition unity = AssemblyDefinition.ReadAssembly(Path.Combine(GameRoot, "UnityStubs.dll"));
        BindUnityRedirect(Path.Combine(RimIotDirectory, "RimIOT.dll"), Path.Combine(fullBound, "RimIOT.dll"), resolver, unity.Name);
        string asfCompat = Path.Combine(WorkshopRoot, "3723972815", "1.6", "ASF", "Assemblies", "RimIOT.Compat.ASF.dll");
        BindUnityRedirect(asfCompat, Path.Combine(fullBound, "RimIOT.Compat.ASF.dll"), resolver, unity.Name);
        BindUnityRedirect(Path.Combine(AsfDirectory, "AdaptiveStorageFramework.dll"),
            Path.Combine(fullBound, "AdaptiveStorageFramework.dll"), resolver, unity.Name);
        Console.WriteLine("PASS: QA-only ModsConfig/art isolation and UnityEngine→UnityStubs binding for RimIOT/ASF copies; method bodies unchanged.");
    }

    private static void VerifyBaselineHashes()
    {
        string asfCompat = Path.Combine(WorkshopRoot, "3723972815", "1.6", "ASF", "Assemblies", "RimIOT.Compat.ASF.dll");
        (string Path, string Expected)[] inputs =
        {
            (Path.Combine(GameRoot, "Assembly-CSharp.dll"), "2cb3c7a43d312f988864d2e8fc17a4e998764bf5fabc67d4c30c8a894c0d9cd9"),
            (Path.Combine(GameRoot, "UnityStubs.dll"), "773e05ef86d20b1c34ab11489fd16a73cc7c188be32fe9dbb1e03cf2fcd52d3a"),
            (Path.Combine(HarmonyDirectory, "0Harmony.dll"), "7252fbe77bc96fcfb5e6aa446a4957f4547de312d889046fe3ec7d15f7f0fcf5"),
            (Path.Combine(RimIotDirectory, "RimIOT.dll"), "6194d744f0d89f08d777134160422cbf6e4332bd45361b6bcc3c6c7521d3ffe6"),
            (asfCompat, "74c052ec2823aaa517b170691610b639b0a70614907a6c7585b19490a3a498eb"),
            (Path.Combine(AsfDirectory, "AdaptiveStorageFramework.dll"), "28daa37ade4144cad2b7669edfda2201f9c0e8e99d4639853131e066026935b9"),
        };
        foreach ((string path, string expected) in inputs)
        {
            using FileStream stream = File.OpenRead(path);
            string actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Baseline hash mismatch for {path}: expected {expected}, actual {actual}.");
        }
        Console.WriteLine("PASS: all six installed source DLLs match the audited SHA-256 baselines before QA binding.");
    }

    private static void BindUnityRedirect(string source, string destination, DefaultAssemblyResolver resolver, AssemblyNameReference unity)
    {
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(source, new ReaderParameters { AssemblyResolver = resolver });
        foreach (AssemblyNameReference reference in assembly.MainModule.AssemblyReferences)
        {
            if (!reference.Name.StartsWith("UnityEngine", StringComparison.Ordinal)) continue;
            reference.Name = unity.Name;
            reference.Version = unity.Version;
            reference.PublicKeyToken = unity.PublicKeyToken;
        }
        assembly.Write(destination);
    }
}
