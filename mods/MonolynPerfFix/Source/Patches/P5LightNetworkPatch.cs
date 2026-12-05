using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace WhiteGiver.Monolyn.PerfFix;

/// <summary>
/// P5: light-network rebuilds and overlays.
///  - Reconnect/ChangeBuilding registered many receivers and rebuilt the whole network after every
///    single one; a re-entrant batch defers that to one rebuild at the outermost scope exit.
///  - UpdateConnections always ran Distributors.Count+3 rounds; the relation is a deterministic
///    fixed-point iteration, so the loop now stops as soon as a full round changes nothing
///    (the same fixed point with fewer rounds).
///  - loopDetecter recursed without a visited set (exponential on dense graphs) and cleared the
///    set it was iterating; the replacement is an iterative DFS with a visited set that reports
///    at most one message per call.
///  - PostDrawExtraSelectionOverlays redrew every DistributorCell for every selected distributor;
///    only the first selected distributor draws now.
/// </summary>
internal static class P5LightNetworkPatch
{
    internal const string Label = "P5 light network";

    private static MethodInfo? updateConnections;
    private static MethodInfo? updateDistributorCells;
    private static MethodInfo? distUpdateConnection;
    private static MethodInfo? distReconnect;
    private static MethodInfo? distLoopDetecter;
    private static MethodInfo? distDrawOverlays;
    private static MethodInfo? distUnregisterAll;
    private static MethodInfo? builderChangeBuilding;
    private static FieldInfo? distributorsField;
    private static FieldInfo? registeredReceiversField;
    private static FieldInfo? connectedWithTowerField;

    private static Action? updateCells;
    private static Action<object>? updateConnection;
    private static Action<object>? unregisterAll;
    private static Func<object, bool>? getConnected;
    private static Func<object, IEnumerable>? getReceivers;
    private static Func<object, int>? getDistributorCount;
    private static Func<IEnumerable>? getDistributors;
    private static Func<Thing, ThingComp?>? getDistributorComp;

    private static int drawnFrame = -1;

    internal static int RebuildCount { get; private set; }

    internal static void ResetRebuildCount()
    {
        RebuildCount = 0;
    }

    internal static bool ContractOk()
    {
        updateConnections = MonolynReflection.Method(
            MonolynReflection.ComponentType,
            "UpdateConnections",
            Type.EmptyTypes,
            true,
            typeof(void),
            "P5 ASELComponent.UpdateConnections");
        updateDistributorCells = MonolynReflection.Method(
            MonolynReflection.ComponentType,
            "UpdateDistributorCells",
            Type.EmptyTypes,
            true,
            typeof(void),
            "P5 ASELComponent.UpdateDistributorCells");
        distUpdateConnection = MonolynReflection.Method(
            MonolynReflection.DistributorType,
            "UpdateConnection",
            Type.EmptyTypes,
            false,
            typeof(void),
            "P5 CompLightDistributor.UpdateConnection");
        distReconnect = MonolynReflection.Method(
            MonolynReflection.DistributorType,
            "Reconnect",
            Type.EmptyTypes,
            false,
            typeof(void),
            "P5 CompLightDistributor.Reconnect");
        distLoopDetecter = MonolynReflection.Method(
            MonolynReflection.DistributorType,
            "loopDetecter",
            new[] { MonolynReflection.DistributorType ?? typeof(object) },
            false,
            typeof(void),
            "P5 CompLightDistributor.loopDetecter");
        distDrawOverlays = MonolynReflection.Method(
            MonolynReflection.DistributorType,
            "PostDrawExtraSelectionOverlays",
            Type.EmptyTypes,
            false,
            typeof(void),
            "P5 CompLightDistributor.PostDrawExtraSelectionOverlays");
        distUnregisterAll = MonolynReflection.Method(
            MonolynReflection.DistributorType,
            "UnregisterAllReceivers",
            Type.EmptyTypes,
            false,
            typeof(void),
            "P5 CompLightDistributor.UnregisterAllReceivers");
        builderChangeBuilding = MonolynReflection.Method(
            MonolynReflection.LightBuilderType,
            "ChangeBuilding",
            Type.EmptyTypes,
            false,
            typeof(void),
            "P5 CompLightBuilder.ChangeBuilding");

        distributorsField = MonolynReflection.Field(
            MonolynReflection.ComponentType,
            "Distributors",
            null,
            true,
            "P5 ASELComponent.Distributors");
        registeredReceiversField = MonolynReflection.Field(
            MonolynReflection.DistributorType,
            "registeredReceivers",
            null,
            false,
            "P5 CompLightDistributor.registeredReceivers");
        connectedWithTowerField = MonolynReflection.Field(
            MonolynReflection.DistributorType,
            "ConnectedWithTower",
            typeof(bool),
            false,
            "P5 CompLightDistributor.ConnectedWithTower");

        if (distributorsField != null && !typeof(IEnumerable).IsAssignableFrom(distributorsField.FieldType))
        {
            MonolynPerfFix.Warn("P5 Distributors is no longer enumerable; module skipped.");
            distributorsField = null;
        }

        if (registeredReceiversField != null && !typeof(IEnumerable).IsAssignableFrom(registeredReceiversField.FieldType))
        {
            MonolynPerfFix.Warn("P5 registeredReceivers is no longer enumerable; module skipped.");
            registeredReceiversField = null;
        }

        if (!BuildDelegates())
        {
            return false;
        }

        return updateConnections != null
            && updateDistributorCells != null
            && distUpdateConnection != null
            && distReconnect != null
            && distLoopDetecter != null
            && distDrawOverlays != null
            && distUnregisterAll != null
            && builderChangeBuilding != null
            && distributorsField != null
            && registeredReceiversField != null
            && connectedWithTowerField != null
            && updateCells != null
            && updateConnection != null
            && unregisterAll != null
            && getConnected != null
            && getReceivers != null
            && getDistributorCount != null
            && getDistributors != null
            && getDistributorComp != null;
    }

    private static bool BuildDelegates()
    {
        try
        {
            updateCells = updateDistributorCells == null ? null : Reflect.CallStaticVoid(updateDistributorCells);
            updateConnection = distUpdateConnection == null ? null : Reflect.CallVoid(distUpdateConnection);
            unregisterAll = distUnregisterAll == null ? null : Reflect.CallVoid(distUnregisterAll);

            if (connectedWithTowerField != null)
            {
                getConnected = Reflect.FieldGetter<bool>(connectedWithTowerField);
            }

            if (registeredReceiversField != null)
            {
                getReceivers = Reflect.FieldAsEnumerableGetter(registeredReceiversField);
            }

            if (distributorsField != null)
            {
                getDistributors = Reflect.StaticAsEnumerableGetter(distributorsField);
                getDistributorCount = Reflect.CountGetter(distributorsField.FieldType);
            }

            if (MonolynReflection.DistributorType != null)
            {
                getDistributorComp = Reflect.TryGetCompAccessor(MonolynReflection.DistributorType);
            }

            return getDistributors != null
                && getDistributorCount != null
                && getReceivers != null
                && getDistributorComp != null
                && getConnected != null
                && updateCells != null
                && updateConnection != null
                && unregisterAll != null;
        }
        catch (Exception exception)
        {
            MonolynPerfFix.Warn("P5 delegate build failed: " + exception.Message);
            return false;
        }
    }

    internal static bool Install(Harmony harmony)
    {
        int installed = 0;
        installed += TryPatch(harmony, updateConnections, "P5 UpdateConnections", new HarmonyMethod(typeof(P5LightNetworkPatch), nameof(UpdateConnectionsPrefix)));
        installed += TryPatch(harmony, updateDistributorCells, "P5 UpdateDistributorCells", new HarmonyMethod(typeof(P5LightNetworkPatch), nameof(UpdateDistributorCellsPrefix)));
        installed += TryPatch(harmony, distReconnect, "P5 Reconnect batch", new HarmonyMethod(typeof(P5LightNetworkPatch), nameof(BatchPrefix)), new HarmonyMethod(typeof(P5LightNetworkPatch), nameof(BatchFinalizer)));
        installed += TryPatch(harmony, builderChangeBuilding, "P5 ChangeBuilding batch", new HarmonyMethod(typeof(P5LightNetworkPatch), nameof(BatchPrefix)), new HarmonyMethod(typeof(P5LightNetworkPatch), nameof(BatchFinalizer)));
        installed += TryPatch(harmony, distLoopDetecter, "P5 loopDetecter", new HarmonyMethod(typeof(P5LightNetworkPatch), nameof(LoopDetecterPrefix)));
        installed += TryPatch(harmony, distDrawOverlays, "P5 selection overlay dedupe", new HarmonyMethod(typeof(P5LightNetworkPatch), nameof(DrawOverlaysPrefix)));
        return installed > 0;
    }

    private static int TryPatch(Harmony harmony, MethodInfo? target, string label, HarmonyMethod? prefix = null, HarmonyMethod? finalizer = null)
    {
        if (target == null)
        {
            MonolynPerfFix.Warn(label + " patch skipped: target missing.");
            return 0;
        }

        try
        {
            harmony.Patch(target, prefix: prefix, finalizer: finalizer);
            return 1;
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " could not patch " + label + ": " + exception);
            return 0;
        }
    }

    // ---------------------------------------------------------------- UpdateConnections

    internal static bool UpdateConnectionsPrefix()
    {
        if (LightBatch.Defer())
        {
            return false;
        }

        RunUpdateConnections();
        return false;
    }

    /// <summary>Early-exit equivalent of ASELComponent.UpdateConnections.</summary>
    internal static void RunUpdateConnections()
    {
        if (getDistributors == null || getDistributorCount == null || updateConnection == null
            || getConnected == null || updateCells == null)
        {
            return;
        }

        try
        {
            IEnumerable? distributors = getDistributors();
            if (distributors == null)
            {
                return;
            }

            RebuildCount++;

            int count = getDistributorCount(distributors);
            if (count <= 0)
            {
                return;
            }

            int rounds = count + 3;
            for (int round = 0; round < rounds; round++)
            {
                bool changed = false;
                foreach (object distributor in distributors)
                {
                    bool before = getConnected(distributor);
                    updateConnection(distributor);
                    if (getConnected(distributor) != before)
                    {
                        changed = true;
                    }
                }

                if (!changed)
                {
                    break;
                }
            }

            updateCells();
        }
        catch (Exception exception)
        {
            // Fail closed: a broken light network must not crash the ticker.
            Log.Error(MonolynPerfFix.LogPrefix + " P5 UpdateConnections failed: " + exception);
        }
    }

    internal static bool UpdateDistributorCellsPrefix()
    {
        return !LightBatch.Defer();
    }

    // ---------------------------------------------------------------- batching

    internal static void BatchPrefix()
    {
        LightBatch.Begin();
    }

    internal static void BatchFinalizer()
    {
        LightBatch.End();
    }

    // ---------------------------------------------------------------- loop detection

    internal static bool LoopDetecterPrefix(ThingComp __instance, ThingComp dis)
    {
        if (__instance == null || dis == null || getReceivers == null || getDistributorComp == null || unregisterAll == null)
        {
            return true;
        }

        try
        {
            LightBatch.Begin();
            try
            {
                Traverse(__instance, dis);
            }
            finally
            {
                LightBatch.End();
            }
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " P5 loopDetecter replacement failed: " + exception);
        }

        return false;
    }

    private static void Traverse(ThingComp start, ThingComp target)
    {
        HashSet<object> visited = new(ReferenceEqualityComparer.Instance);
        Stack<object> stack = new();
        stack.Push(start);

        while (stack.Count > 0)
        {
            object node = stack.Pop();
            if (!visited.Add(node))
            {
                continue;
            }

            if (ReferenceEquals(node, target))
            {
                Messages.Message(MonolynPerfFix.Translate("LoopDetected"), MessageTypeDefOf.NegativeEvent, true);
                unregisterAll!(node);
                return;
            }

            IEnumerable receivers = getReceivers!(node);
            foreach (object? receiver in receivers)
            {
                if (receiver is not Thing thing)
                {
                    break;
                }

                ThingComp? next = getDistributorComp!(thing);
                if (next == null)
                {
                    // Upstream stops scanning this node at the first receiver without a distributor.
                    break;
                }

                stack.Push(next);
            }
        }
    }

    // ---------------------------------------------------------------- selection overlay

    internal static bool DrawOverlaysPrefix(ThingComp __instance)
    {
        try
        {
            ThingWithComps? parent = __instance?.parent;
            if (parent == null)
            {
                return true;
            }

            int frame = Time.frameCount;
            if (TryFindFirstSelectedDistributor(out ThingWithComps? first))
            {
                if (ReferenceEquals(first, parent))
                {
                    drawnFrame = frame;
                    return true;
                }

                // Another distributor is the designated drawer for this frame. Skipping even when
                // the engine calls overlays out of selection order prevents a second edge draw.
                return false;
            }

            // Selection list missing/unrecognized: keep the frame guard as a fallback.
            if (drawnFrame == frame)
            {
                return false;
            }

            drawnFrame = frame;
            return true;
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " P5 overlay guard failed: " + exception);
            return true;
        }
    }

    private static bool TryFindFirstSelectedDistributor(out ThingWithComps? first)
    {
        first = null;
        List<object>? selected;
        try
        {
            selected = Find.Selector?.SelectedObjects;
        }
        catch (Exception)
        {
            return false;
        }

        if (selected == null)
        {
            return false;
        }

        for (int i = 0; i < selected.Count; i++)
        {
            if (selected[i] is ThingWithComps thing && HasDistributor(thing))
            {
                first = thing;
                return true;
            }
        }

        return false;
    }

    private static bool HasDistributor(ThingWithComps thing)
    {
        List<ThingComp>? comps = thing.AllComps;
        if (comps == null || MonolynReflection.DistributorType == null)
        {
            return false;
        }

        for (int i = 0; i < comps.Count; i++)
        {
            ThingComp? comp = comps[i];
            if (comp != null && MonolynReflection.DistributorType.IsInstanceOfType(comp))
            {
                return true;
            }
        }

        return false;
    }

    internal static void ResetDrawFrame()
    {
        drawnFrame = -1;
    }
}
