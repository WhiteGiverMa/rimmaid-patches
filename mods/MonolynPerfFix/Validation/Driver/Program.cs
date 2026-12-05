using System;
using System.IO;
using System.Reflection;

internal static class Program
{
    private const string GameRoot = @"A:\SteamLibrary\steamapps\common\RimWorld";
    private const string WorkshopRoot = @"A:\SteamLibrary\steamapps\workshop\content\294100";
    private const string HarmonyFolder = @"2009463077\1.7\Assemblies";
    private const string AselPath = @"3742031864\1.7\Assemblies\ASEL.dll";

    private static int Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;

        string aselFile = Path.Combine(WorkshopRoot, AselPath);
        Assembly asel = Assembly.LoadFrom(aselFile);

        Console.WriteLine("Assembly-CSharp  " + Sha256(Path.Combine(GameRoot, "Assembly-CSharp.dll")));
        Console.WriteLine("ASEL             " + Sha256(aselFile));
        Console.WriteLine("0Harmony         " + Sha256(Path.Combine(WorkshopRoot, HarmonyFolder, "0Harmony.dll")));
        Console.WriteLine("Fix              " + Sha256(typeof(WhiteGiver.Monolyn.PerfFix.MonolynPerfFix).Assembly.Location));
        Console.WriteLine();

        return Tests.Run(asel);
    }

    private static Assembly? Resolve(object? sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name!;
        if (name == "ASEL")
        {
            return Assembly.LoadFrom(Path.Combine(WorkshopRoot, AselPath));
        }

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

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }
}
