using System;
using System.IO;
using System.Reflection;

internal static class Program
{
    private const string GameRoot = @"A:\SteamLibrary\steamapps\common\RimWorld";
    private const string WorkshopRoot = @"A:\SteamLibrary\steamapps\workshop\content\294100";
    private const string HarmonyFolder = @"2009463077\1.7\Assemblies";
    private const string AncotPath = @"2988801276\1.7\Assemblies\AncotLibrary.dll";
    private const string WeaponStationPath = @"3807251471\Assemblies\WeaponStation.dll";

    private static int Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;

        Assembly ancot = Assembly.LoadFrom(Path.Combine(WorkshopRoot, AncotPath));
        Assembly weaponStation = Assembly.LoadFrom(Path.Combine(WorkshopRoot, WeaponStationPath));

        Console.WriteLine("Assembly-CSharp  " + Sha256(Path.Combine(GameRoot, "Assembly-CSharp.dll")));
        Console.WriteLine("AncotLibrary     " + Sha256(Path.Combine(WorkshopRoot, AncotPath)));
        Console.WriteLine("WeaponStation    " + Sha256(Path.Combine(WorkshopRoot, WeaponStationPath)));
        Console.WriteLine("Fix              " + Sha256(typeof(WhiteGiver.AncotWeaponTurretFix.AncotWeaponTurretFix).Assembly.Location));
        Console.WriteLine();

        return Tests.Run(ancot, weaponStation);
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

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }
}
