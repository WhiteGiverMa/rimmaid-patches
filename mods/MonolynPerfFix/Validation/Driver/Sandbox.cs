using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

/// <summary>
/// Driver-side instrumentation and graphics/raycast stubs. These patches exist only in the offline
/// validation binary; they count the exact upstream work the sidecar is meant to remove, and keep
/// Unity-only tails (motes, meshes, procedural damage) out of the console run.
/// </summary>
internal static class Sandbox
{
    internal static readonly Harmony Harmony = new("whitegiver.monolyn.perffix.driver");

    internal static int StatComputations;
    internal static int ThingsMatchingCalls;
    internal static int UpdateConnectionsCalls;
    internal static int UpdateKinCalls;
    internal static int UpdateConnectionCalls;
    internal static int LoopDetecterCalls;
    internal static int CellRadiusCalls;
    internal static int DrawFieldEdgesCalls;
    internal static int TakeDamageCalls;
    internal static int LineOfSightCalls;
    internal static int MessageCalls;
    internal static int AllMapsFreeColonistsCalls;
    internal static Thing? LastDamagedThing;

    internal static bool LineOfSightResult = true;

    internal static void Install()
    {
        Patch(AccessTools.Method(typeof(StatWorker), "GetValueUnfinalized", new[] { typeof(StatRequest), typeof(bool) }),
            prefix: Prefix(nameof(CountStat)));

        Patch(AccessTools.Method(typeof(MapPawns), "AssertMainThread", Type.EmptyTypes),
            prefix: Prefix(nameof(SuppressAssertMainThread)));

        Patch(AccessTools.Method(typeof(Pawn_RelationsTracker), "GainedOrLostDirectRelation", Type.EmptyTypes),
            prefix: Prefix(nameof(SuppressRelationDirty)));

        Patch(AccessTools.Method(typeof(ListerThings), "ThingsMatching", new[] { typeof(ThingRequest) }),
            prefix: Prefix(nameof(CountThingsMatching)));

        Patch(AselMethod("ASEL.ASELComponent", "UpdateConnections"),
            prefix: PriorityPrefix(nameof(CountUpdateConnections)));

        Patch(AselMethod("ASEL.ASELComponent", "UpdateKin"),
            prefix: Prefix(nameof(CountUpdateKin)));

        Patch(AselMethod("ASEL.CompLightDistributor", "UpdateConnection"),
            prefix: Prefix(nameof(CountUpdateConnection)));

        Patch(AselMethod("ASEL.CompLightDistributor", "loopDetecter"),
            prefix: PriorityPrefix(nameof(CountLoopDetecter)));

        Patch(AselMethod("ASEL.CompLightDistributor", "ReConnectReceiver"),
            prefix: Prefix(nameof(SuppressReconnectReceiver)));

        Patch(AccessTools.Method(typeof(GenRadial), "NumCellsInRadius", new[] { typeof(float) }),
            prefix: Prefix(nameof(SuppressCellRadius)));

        Patch(AccessTools.Method(typeof(GenDraw), "DrawFieldEdges",
                new[] { typeof(List<IntVec3>), typeof(Color), typeof(float?), typeof(HashSet<IntVec3>), typeof(int) }),
            prefix: Prefix(nameof(SuppressFieldEdges)));

        Patch(AccessTools.Method(typeof(Thing), "TakeDamage", new[] { typeof(DamageInfo) }),
            prefix: Prefix(nameof(SuppressTakeDamage)));

        Patch(AccessTools.Method(typeof(GenSight), "LineOfSight",
                new[] { typeof(IntVec3), typeof(IntVec3), typeof(Map) }),
            prefix: Prefix(nameof(SuppressLineOfSight)));

        Patch(AccessTools.Method(typeof(GenSight), "LineOfSight",
                new[] { typeof(IntVec3), typeof(IntVec3), typeof(Map), typeof(bool), typeof(Func<IntVec3, bool>), typeof(int), typeof(int) }),
            prefix: Prefix(nameof(SuppressLineOfSight)));

        Patch(AccessTools.Method(typeof(GenSpawn), "Spawn",
                new[] { typeof(Thing), typeof(IntVec3), typeof(Map), typeof(WipeMode) }),
            prefix: Prefix(nameof(SuppressSpawn)));

        Patch(AccessTools.Method(typeof(StunHandler), "StunFor",
                new[] { typeof(int), typeof(Thing), typeof(bool), typeof(bool), typeof(bool) }),
            prefix: Prefix(nameof(SuppressStun)));

        Patch(AccessTools.Method(typeof(Messages), "Message",
                new[] { typeof(string), typeof(MessageTypeDef), typeof(bool) }),
            prefix: Prefix(nameof(SuppressMessage)));

        Patch(AccessTools.Method(typeof(Messages), "Message",
                new[] { typeof(Message), typeof(bool) }),
            prefix: Prefix(nameof(SuppressMessage)));

        Patch(AccessTools.Method(typeof(Translator), "Translate", new[] { typeof(string) }),
            prefix: Prefix(nameof(TranslateString)));

        Patch(AccessTools.Method(typeof(GenHostility), "HostileTo", new[] { typeof(Thing), typeof(Faction) }),
            prefix: Prefix(nameof(ControlledHostility)));

        Patch(AccessTools.PropertyGetter(typeof(PawnsFinder), "AllMaps_FreeColonists"),
            prefix: Prefix(nameof(CountAllMapsFreeColonists)));

        Patch(AccessTools.PropertyGetter(typeof(Find), "Selector"),
            prefix: Prefix(nameof(SelectorOverride)));

        Patch(AccessTools.PropertyGetter(typeof(Time), "frameCount"),
            prefix: Prefix(nameof(FrameOverride)));
    }

    // ---------------------------------------------------------------- counters

    internal static void CountStat() => StatComputations++;
    internal static void CountThingsMatching() => ThingsMatchingCalls++;
    internal static void CountUpdateConnections() => UpdateConnectionsCalls++;
    internal static void CountUpdateKin() => UpdateKinCalls++;
    internal static void CountUpdateConnection() => UpdateConnectionCalls++;
    internal static void CountLoopDetecter() => LoopDetecterCalls++;
    internal static void CountCellRadius() => CellRadiusCalls++;
    internal static void CountFieldEdges() => DrawFieldEdgesCalls++;
    internal static void CountTakeDamage() => TakeDamageCalls++;
    internal static void CountLineOfSight() => LineOfSightCalls++;
    internal static void CountMessage() => MessageCalls++;

    // ---------------------------------------------------------------- stubs

    internal static bool SuppressReconnectReceiver() => false;

    internal static bool SuppressAssertMainThread() => false;

    internal static bool SuppressRelationDirty() => false;

    internal static bool SuppressCellRadius(ref int __result)
    {
        CellRadiusCalls++;
        __result = 0;
        return false;
    }

    internal static bool SuppressFieldEdges()
    {
        DrawFieldEdgesCalls++;
        return false;
    }

    internal static bool SuppressTakeDamage(Thing __instance, DamageInfo dinfo)
    {
        TakeDamageCalls++;
        LastDamagedThing = __instance;
        return false;
    }

    internal static bool SuppressLineOfSight(ref bool __result)
    {
        LineOfSightCalls++;
        __result = LineOfSightResult;
        return false;
    }

    internal static bool SuppressSpawn() => false;

    internal static bool SuppressStun() => false;

    internal static bool SuppressMessage()
    {
        MessageCalls++;
        return false;
    }

    internal static bool TranslateString(string key, ref TaggedString __result)
    {
        __result = key;
        return false;
    }

    internal static bool ControlledHostility(Thing t, Faction fac, ref bool __result)
    {
        __result = t.Faction == Harness.Hostile && fac == Harness.Player;
        return false;
    }

    internal static void CountAllMapsFreeColonists() => AllMapsFreeColonistsCalls++;

    internal static bool SelectorOverride(ref Selector __result)
    {
        __result = Harness.Selector;
        return false;
    }

    internal static bool FrameOverride(ref int __result)
    {
        __result = Harness.FrameCount;
        return false;
    }

    // ---------------------------------------------------------------- helpers

    private static void Patch(MethodInfo? target, HarmonyMethod? prefix = null)
    {
        if (target == null)
        {
            throw new InvalidOperationException("sandbox target not found");
        }

        Harmony.Patch(target, prefix: prefix);
    }

    private static MethodInfo AselMethod(string typeName, string method)
    {
        Type type = Harness.AselType(typeName);
        return AccessTools.Method(type, method) ?? throw new MissingMethodException(typeName, method);
    }

    private static HarmonyMethod Prefix(string name) =>
        new(AccessTools.Method(typeof(Sandbox), name) ?? throw new MissingMethodException(typeof(Sandbox).FullName, name));

    private static HarmonyMethod PriorityPrefix(string name)
    {
        HarmonyMethod method = Prefix(name);
        method.priority = (int)Priority.First;
        return method;
    }

    internal static void ResetCounters()
    {
        StatComputations = 0;
        ThingsMatchingCalls = 0;
        UpdateConnectionsCalls = 0;
        UpdateKinCalls = 0;
        UpdateConnectionCalls = 0;
        LoopDetecterCalls = 0;
        CellRadiusCalls = 0;
        DrawFieldEdgesCalls = 0;
        TakeDamageCalls = 0;
        LineOfSightCalls = 0;
        MessageCalls = 0;
        AllMapsFreeColonistsCalls = 0;
        LastDamagedThing = null;
    }
}
