using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class Program
{
    internal static readonly string GameRoot = Environment.GetEnvironmentVariable("RIMWORLD_ROOT")
        ?? @"A:\SteamLibrary\steamapps\common\RimWorld";
    internal static readonly string WorkshopRoot = Environment.GetEnvironmentVariable("RIMWORLD_WORKSHOP")
        ?? @"A:\SteamLibrary\steamapps\workshop\content\294100";
    internal static readonly string HarmonyDirectory = Environment.GetEnvironmentVariable("RIMWORLD_HARMONY")
        ?? Path.Combine(WorkshopRoot, "2009463077", "1.7", "Assemblies");
    internal static readonly string MapPreviewComponentsDir = Path.Combine(WorkshopRoot, "2800857642", "1.7", "Lunar", "Components");

    private static int Main(string[] args)
    {
        if (args is ["--help"])
        {
            Console.WriteLine("Usage: Validation [MOD_DIRECTORY] [--without-mappreview]");
            Console.WriteLine("Drives the released mod DLL with an isolated in-memory copy of Assembly-CSharp (and optional MapPreview DLLs).");
            return 0;
        }

        bool withMapPreview = !args.Contains("--without-mappreview", StringComparer.OrdinalIgnoreCase);
        string? modArg = args.FirstOrDefault(a => !a.StartsWith('-'));
        string mod = Path.GetFullPath(modArg ?? Path.Combine(AppContext.BaseDirectory, "../../../.."));

        AssemblyLoadContext.Default.Resolving += (context, name) => Resolve(context, name, withMapPreview);

        string original = Path.Combine(GameRoot, "Assembly-CSharp.dll");
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(GameRoot);
        resolver.AddSearchDirectory(HarmonyDirectory);
        if (withMapPreview && Directory.Exists(MapPreviewComponentsDir))
        {
            resolver.AddSearchDirectory(MapPreviewComponentsDir);
        }

        using AssemblyDefinition game = AssemblyDefinition.ReadAssembly(original, new ReaderParameters { AssemblyResolver = resolver });

        foreach (string type in new[] { "Verse.ModsConfig", "Verse.ModLister", "Verse.BaseContent", "Verse.Widgets", "RimWorld.CompPilotConsole", "Verse.WorldComponent_GravshipController", "RimWorld.Planet.WorldCameraManager", "UnityEngine.Event" })
        {
            TypeDefinition? td = game.MainModule.GetType(type);
            MethodDefinition? cctor = td?.Methods.FirstOrDefault(m => m.Name == ".cctor");
            if (cctor != null)
            {
                cctor.Body.Instructions.Clear();
                cctor.Body.ExceptionHandlers.Clear();
                cctor.Body.Variables.Clear();
                cctor.Body.GetILProcessor().Emit(OpCodes.Ret);
            }
        }

        using var isolated = new MemoryStream();
        game.Write(isolated);
        isolated.Position = 0;
        AssemblyLoadContext.Default.LoadFromStream(isolated);

        if (withMapPreview && Directory.Exists(MapPreviewComponentsDir))
        {
            foreach (string mpDll in new[] { "LunarFramework.dll", "MapPreview.dll", "MapPreviewMod.dll" })
            {
                string full = Path.Combine(MapPreviewComponentsDir, mpDll);
                if (File.Exists(full))
                {
                    using AssemblyDefinition mpDef = AssemblyDefinition.ReadAssembly(full, new ReaderParameters { AssemblyResolver = resolver });
                    foreach (TypeDefinition td in mpDef.MainModule.Types)
                    {
                        if (td.FullName is "MapPreview.WorldInterfaceManager" or "MapPreview.MapPreviewToolbar" or "MapPreview.MapPreviewWidgetWithPreloader")
                        {
                            MethodDefinition? cctor = td.Methods.FirstOrDefault(m => m.Name == ".cctor");
                            if (cctor != null)
                            {
                                cctor.Body.Instructions.Clear();
                                cctor.Body.ExceptionHandlers.Clear();
                                cctor.Body.Variables.Clear();
                                cctor.Body.GetILProcessor().Emit(OpCodes.Ret);
                            }
                        }
                    }

                    using var mpStream = new MemoryStream();
                    mpDef.Write(mpStream);
                    mpStream.Position = 0;
                    AssemblyLoadContext.Default.LoadFromStream(mpStream);
                }
            }
        }

        string dll = Path.Combine(mod, "1.7", "Assemblies", "GravshipLandingMapSize.dll");
        AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
        Console.WriteLine($"Assembly-CSharp SHA256: {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original)))}");
        Console.WriteLine($"Mod SHA256: {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dll)))}");
        PackageChecks.Run(mod);
        Drive(mod, withMapPreview);
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Drive(string mod, bool withMapPreview) => Driver.Run(mod, withMapPreview);

    private static Assembly? Resolve(AssemblyLoadContext context, AssemblyName name, bool withMapPreview)
    {
        Assembly? already = context.Assemblies.FirstOrDefault(a => string.Equals(a.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase));
        if (already != null)
        {
            return already;
        }

        List<string> dirs = new() { GameRoot, HarmonyDirectory };
        if (withMapPreview && Directory.Exists(MapPreviewComponentsDir))
        {
            dirs.Add(MapPreviewComponentsDir);
        }

        foreach (string directory in dirs)
        {
            string path = Path.Combine(directory, name.Name + ".dll");
            if (File.Exists(path))
            {
                return context.LoadFromAssemblyPath(path);
            }
        }

        return null;
    }
}
