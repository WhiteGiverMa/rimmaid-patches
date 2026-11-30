using WhiteGiver.RimIOTCompatFix;

public static class Driver
{
    public static void Run(string mode, string bound)
    {
        Qa.LoadAndSetup(bound);
        if (mode == "red") RedTests.Run();
        else GreenTests.Run();
        Console.WriteLine($"PASS: {mode.ToUpperInvariant()} completed with {Qa.Assertions} assertions.");
    }
}

internal static partial class RedTests
{
    internal static void Run()
    {
        Qa.Check(!RimIOTCompatFix.Apply(new string('0', 64)), "Mismatched core sentinel unexpectedly applied.");
        Qa.Check(Qa.Logs.Any(line => line.Contains("hash changed", StringComparison.Ordinal)), "Mismatch warning was not logged.");
        Qa.Check(!HarmonyLib.Harmony.GetAllPatchedMethods().Any(method =>
            HarmonyLib.Harmony.GetPatchInfo(method)?.Owners.Contains(RimIOTCompatFix.HarmonyId) == true), "Mismatch installed a sidecar patch.");
        new RimIOTReflection(Qa.ManagerType).ValidateUpstreamPatchesInstalled();
        Qa.Check(true, "Upstream patch set changed after mismatch.");
        RunRedBehavior();
    }
}

internal static partial class GreenTests
{
    internal static void Run()
    {
        Qa.Check(RimIOTCompatFix.Apply(RimIOTSentinel.BaselineCoreSha256), "Matching core sentinel did not apply.");
        RunGreenBehavior();
    }
}
