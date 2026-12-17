using System;
using System.IO;
using System.Reflection;
using Fix = WhiteGiver.EmbergardenTentacleProjectileFix.EmbergardenTentacleProjectileFix;

internal static class Program
{
    private const string GameRoot = @"A:\SteamLibrary\steamapps\common\RimWorld";
    private const string WorkshopRoot = @"A:\SteamLibrary\steamapps\workshop\content\294100";
    private const string HarmonyFolder = @"2009463077\1.7\Assemblies";
    private const string EmbergardenRelativePath = @"3421959154\1.7\Assemblies\Embergarden.dll";

    private static int Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;

        string embergardenPath = Path.Combine(WorkshopRoot, EmbergardenRelativePath);
        Assembly embergarden = Assembly.LoadFrom(embergardenPath);

        Console.WriteLine("Game             " + Sha256(Path.Combine(GameRoot, "Assembly-CSharp.dll")));
        Console.WriteLine("Embergarden      " + Sha256(embergardenPath));
        Console.WriteLine("Fix              " + Sha256(typeof(Fix).Assembly.Location));
        Console.WriteLine();

        Harness.Bind(embergarden);
        return Tests.Run();
    }

    private static Assembly? Resolve(object? sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name!;
        string gamePath = name.StartsWith("UnityEngine", StringComparison.Ordinal)
            ? Path.Combine(GameRoot, "UnityStubs.dll")
            : Path.Combine(GameRoot, name + ".dll");

        if (File.Exists(gamePath))
        {
            return Assembly.LoadFrom(gamePath);
        }

        string harmonyPath = Path.Combine(WorkshopRoot, HarmonyFolder, name + ".dll");
        return File.Exists(harmonyPath) ? Assembly.LoadFrom(harmonyPath) : null;
    }

    private static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }
}
