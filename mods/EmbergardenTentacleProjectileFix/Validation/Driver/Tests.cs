using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using Fix = WhiteGiver.EmbergardenTentacleProjectileFix.EmbergardenTentacleProjectileFix;
using Patch = WhiteGiver.EmbergardenTentacleProjectileFix.ProjectileTentacleTickPatch;

internal static class Tests
{
    private static int passed;
    private static int failed;

    internal static int Run()
    {
        // RED: the unpatched upstream method must reproduce both audited failure shapes.
        Check("RED empty trail HitEffect throws AOORE", RedEmptyTrailHitEffect);
        Check("RED negative index Tick throws AOORE", RedNegativeIndexTick);

        ParityState baseline = CaptureBaseline();

        Fix.Apply();
        AssertTrue(Fix.IsApplied, "Fix.Apply() reports active");

        Check("GREEN empty trail HitEffect is a no-op", GreenEmptyTrailHitEffect);
        Check("GREEN negative index HitEffect clamps to 0", GreenNegativeIndexHitEffect);
        Check("GREEN negative index Tick is guarded", GreenNegativeIndexTick);
        Check("GREEN normal tick matches upstream state", () => GreenParity(baseline));

        Fix.Unapply();
        AssertTrue(!Fix.IsApplied, "Fix.Unapply() reports inactive");
        Check("RED returns after Unapply", RedNegativeIndexTick);

        Fix.Apply();
        AssertTrue(Fix.IsApplied, "Fix.Apply() can be re-installed");
        Fix.Unapply();

        Console.WriteLine();
        Console.WriteLine($"RESULT {passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    private static void RedEmptyTrailHitEffect()
    {
        Harness.ConfigureProps(hitEffecterDef: new EffecterDef());
        Projectile projectile = Harness.Create(
            tentacleCount: 0,
            index: 0,
            angle: null,
            lifetime: 0,
            ticksToImpact: 0,
            origin: Vector3.zero,
            destination: Vector3.zero);

        Exception? exception = Harness.InvokeHitEffect(projectile);
        AssertTrue(
            exception is ArgumentOutOfRangeException,
            "upstream HitEffect on an empty trail throws ArgumentOutOfRangeException (got " + Describe(exception) + ")");
    }

    private static void RedNegativeIndexTick()
    {
        Harness.ConfigureProps(tentacleFleck: new FleckDef());
        Projectile projectile = Harness.Create(
            tentacleCount: 2,
            index: 0,
            angle: 0f,
            lifetime: 23,
            ticksToImpact: 100,
            origin: Vector3.zero,
            destination: new Vector3(13f, 0f, 0f));

        Exception? exception = Harness.InvokeTick(projectile);
        AssertTrue(
            exception is ArgumentOutOfRangeException,
            "upstream Tick with flightTicks=-2 and index=-1 throws ArgumentOutOfRangeException (got " + Describe(exception) + ")");
    }

    private static ParityState CaptureBaseline()
    {
        Harness.ConfigureProps(tickPerTentacle: 1000);
        Projectile projectile = NewNormalProjectile();
        for (int i = 0; i < 5; i++)
        {
            Exception? exception = Harness.InvokeTick(projectile);
            if (exception != null)
            {
                throw new InvalidOperationException("Baseline tick failed: " + exception);
            }
        }

        return ParityState.From(projectile);
    }

    private static void GreenEmptyTrailHitEffect()
    {
        Harness.ConfigureProps(hitEffecterDef: new EffecterDef());
        Projectile projectile = Harness.Create(
            tentacleCount: 0,
            index: 0,
            angle: null,
            lifetime: 0,
            ticksToImpact: 0,
            origin: Vector3.zero,
            destination: Vector3.zero);

        Patch.HitEffectForTest(projectile);
        AssertTrue(Harness.Index(projectile) == 0, "empty trail leaves index untouched");
    }

    private static void GreenNegativeIndexHitEffect()
    {
        Harness.ConfigureProps();
        Projectile projectile = Harness.Create(
            tentacleCount: 2,
            index: -1,
            angle: 0f,
            lifetime: 0,
            ticksToImpact: 0,
            origin: Vector3.zero,
            destination: Vector3.zero);

        Patch.HitEffectForTest(projectile);
        AssertTrue(Harness.Index(projectile) == 0, "negative HitEffect index clamps to 0");
    }

    private static void GreenNegativeIndexTick()
    {
        Harness.ConfigureProps(tentacleFleck: new FleckDef());
        Projectile projectile = Harness.Create(
            tentacleCount: 2,
            index: 0,
            angle: 0f,
            lifetime: 23,
            ticksToImpact: 100,
            origin: Vector3.zero,
            destination: new Vector3(13f, 0f, 0f));

        Exception? exception = Harness.InvokeTick(projectile);
        AssertTrue(exception == null, "patched Tick does not throw (got " + Describe(exception) + ")");
        AssertTrue(Harness.Index(projectile) == 0, "patched Tick clamps negative index to 0");
        AssertTrue(Harness.TicksToImpact(projectile) == 99, "patched Tick still decrements ticksToImpact");
    }

    private static void GreenParity(ParityState baseline)
    {
        Harness.ConfigureProps(tickPerTentacle: 1000);
        Projectile projectile = NewNormalProjectile();
        for (int i = 0; i < 5; i++)
        {
            Exception? exception = Harness.InvokeTick(projectile);
            if (exception != null)
            {
                throw new InvalidOperationException("Patched tick failed: " + exception);
            }
        }

        ParityState actual = ParityState.From(projectile);
        AssertEqual(baseline.Lifetime, actual.Lifetime, "parity lifetime");
        AssertEqual(baseline.TicksToImpact, actual.TicksToImpact, "parity ticksToImpact");
        AssertEqual(baseline.Index, actual.Index, "parity index");
        AssertEqual(baseline.AngleHasValue, actual.AngleHasValue, "parity angle");
        AssertEqual(baseline.TentacleCount, actual.TentacleCount, "parity tentacle count");
    }

    private static Projectile NewNormalProjectile()
    {
        return Harness.Create(
            tentacleCount: 8,
            index: 0,
            angle: null,
            lifetime: 16,
            ticksToImpact: 100,
            origin: Vector3.zero,
            destination: new Vector3(10.4f, 0f, 0f));
    }

    private sealed record ParityState(int Lifetime, int TicksToImpact, int Index, bool AngleHasValue, int TentacleCount)
    {
        internal static ParityState From(Projectile projectile)
        {
            return new ParityState(
                Harness.Lifetime(projectile),
                Harness.TicksToImpact(projectile),
                Harness.Index(projectile),
                Harness.Angle(projectile).HasValue,
                Harness.TentacleCount(projectile));
        }
    }

    private static void Check(string name, Action action)
    {
        try
        {
            action();
            passed++;
            Console.WriteLine("PASS  " + name);
        }
        catch (Exception exception)
        {
            failed++;
            Console.WriteLine("FAIL  " + name + ": " + exception.Message);
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message}: expected {expected}, got {actual}");
        }
    }

    private static string Describe(Exception? exception)
    {
        return exception == null ? "no exception" : exception.GetType().Name + ": " + exception.Message;
    }
}
