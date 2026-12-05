using System;
using System.Collections.Generic;
using HarmonyLib;
using Verse;

namespace WhiteGiver.Monolyn.PerfFix;

/// <summary>
/// Sidecar entry point. Every upstream target is resolved and shape-checked per module; a
/// renamed or moved member only disables its own module. Nothing here throws into mod loading.
/// </summary>
public static class MonolynPerfFix
{
    public const string HarmonyId = "whitegiver.monolyn.perffix";
    internal const string LogPrefix = "[MonolynPerfFix]";

    private static readonly object ApplyLock = new();
    private static readonly List<string> installedModules = new();
    private static bool applied;
    private static int installedCount = -1;

    public static bool IsApplied => applied;

    public static int InstalledModuleCount => installedCount;

    public static IReadOnlyList<string> InstalledModules => installedModules;

    /// <summary>Installs every module whose contract still matches the audited ASEL build.</summary>
    public static int Apply()
    {
        lock (ApplyLock)
        {
            if (installedCount >= 0)
            {
                return installedCount;
            }

            installedModules.Clear();
            int count = 0;

            try
            {
                MonolynReflection.ResolveAll();
                Harmony harmony = new(HarmonyId);

                // Re-applying (e.g. a hot-reload test) must not stack duplicate patches.
                try
                {
                    harmony.UnpatchAll(HarmonyId);
                }
                catch (Exception exception)
                {
                    Warn("could not clear previous patches: " + exception.Message);
                }

                count += InstallModule(harmony, P1StatCachePatch.Label, P1StatCachePatch.ContractOk(), P1StatCachePatch.Install);
                count += InstallModule(harmony, P2MechProductionPatch.Label, P2MechProductionPatch.ContractOk(), P2MechProductionPatch.Install);
                count += InstallModule(harmony, P3BaptismalAlertPatch.Label, P3BaptismalAlertPatch.ContractOk(), P3BaptismalAlertPatch.Install);
                count += InstallModule(harmony, P4KinPatch.Label, P4KinPatch.ContractOk(), P4KinPatch.Install);
                count += InstallModule(harmony, P5LightNetworkPatch.Label, P5LightNetworkPatch.ContractOk(), P5LightNetworkPatch.Install);
                count += InstallModule(harmony, P6LightDamagePatch.Label, P6LightDamagePatch.ContractOk(), P6LightDamagePatch.Install);
            }
            catch (Exception exception)
            {
                installedModules.Clear();
                count = 0;
                Log.Error(LogPrefix + " aborted while installing patches: " + exception);
            }

            installedCount = count;
            applied = true;

            if (count == 0)
            {
                Warn("no module could be installed; Monolyn Race may be missing or renamed. Sidecar is inactive.");
            }
            else
            {
                Log.Message(LogPrefix + " active: " + count + "/6 modules (" + string.Join(", ", installedModules) + ").");
            }

            return count;
        }
    }

    /// <summary>
    /// Installs one module. <paramref name="contractOk"/> is the result of the module's own
    /// signature validation; when false the module is skipped with a warning instead of throwing.
    /// Exposed to the offline driver so the fail-closed path can be exercised directly.
    /// </summary>
    internal static int InstallModule(Harmony harmony, string label, bool contractOk, Func<Harmony, bool> install)
    {
        if (!contractOk)
        {
            Warn("module '" + label + "' skipped: upstream contract missing or changed.");
            return 0;
        }

        try
        {
            if (install(harmony))
            {
                installedModules.Add(label);
                return 1;
            }
        }
        catch (Exception exception)
        {
            Log.Error(LogPrefix + " module '" + label + "' failed to install: " + exception);
        }

        return 0;
    }

    internal static void Warn(string message) => Log.Warning(LogPrefix + " WARN " + message);

    /// <summary>Safe replacement for "key".Translate() used on rare code paths only.</summary>
    internal static string Translate(string key)
    {
        try
        {
            return key.Translate().Resolve();
        }
        catch (Exception)
        {
            return key;
        }
    }
}

public sealed class MonolynPerfFixMod : Mod
{
    public MonolynPerfFixMod(ModContentPack content) : base(content)
    {
        MonolynPerfFix.Apply();
    }
}

[StaticConstructorOnStartup]
internal static class MonolynPerfFixBootstrap
{
    static MonolynPerfFixBootstrap()
    {
        // Mod constructors normally run first; this covers launchers that load the assembly late.
        MonolynPerfFix.Apply();
    }
}
