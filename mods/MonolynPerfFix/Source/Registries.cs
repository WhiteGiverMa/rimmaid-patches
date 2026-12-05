using System;
using System.Collections.Generic;
using Verse;

namespace WhiteGiver.Monolyn.PerfFix;

/// <summary>
/// Exact index of live Building_ConstructFormators. Kept in sync from upstream's own
/// Building_MonolynProducer.SpawnSetup/Destroy overrides; entries are validated again on every
/// query so a despawned (minified) or destroyed building can never contribute stale results.
/// The index is bound to the current Game: switching saves clears it before any read, so old
/// objects can never be mistaken for spawned things in the new save.
/// </summary>
internal static class FormatorRegistry
{
    private static readonly List<Thing> Items = new();
    private static Game? boundGame;
    private static int pruneCounter;

    internal static IReadOnlyList<Thing> Entries
    {
        get
        {
            EnsureGame();
            return Items;
        }
    }

    internal static void Register(Thing thing)
    {
        EnsureGame();
        if (!Items.Contains(thing))
        {
            Items.Add(thing);
        }
    }

    internal static void Unregister(Thing thing)
    {
        EnsureGame();
        Items.Remove(thing);
    }

    internal static void PruneIfNeeded()
    {
        EnsureGame();
        if (++pruneCounter < 512)
        {
            return;
        }

        pruneCounter = 0;
        PruneNow();
    }

    internal static void PruneNow()
    {
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            Thing thing = Items[i];
            if (thing == null || thing.Destroyed || !thing.Spawned)
            {
                Items.RemoveAt(i);
            }
        }
    }

    internal static void Clear()
    {
        Items.Clear();
        boundGame = null;
    }

    private static void EnsureGame()
    {
        Game? current = Current.Game;
        if (!ReferenceEquals(current, boundGame))
        {
            Items.Clear();
            boundGame = current;
        }
    }
}

/// <summary>
/// Exact index of live Building_BaptismalFonts, maintained from SpawnSetup/DeSpawn. Reads are
/// bound to the current Game and prune destroyed/despawned entries, so an abandoned map that
/// never fires DeSpawn cannot pin the old building graph forever.
/// </summary>
internal static class BaptismalFontRegistry
{
    private static readonly List<Thing> Items = new();
    private static Game? boundGame;

    internal static IReadOnlyList<Thing> Entries
    {
        get
        {
            EnsureGame();
            PruneNow();
            return Items;
        }
    }

    internal static void Register(Thing thing)
    {
        EnsureGame();
        if (!Items.Contains(thing))
        {
            Items.Add(thing);
        }
    }

    internal static void Unregister(Thing thing)
    {
        EnsureGame();
        Items.Remove(thing);
    }

    internal static void PruneNow()
    {
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            Thing thing = Items[i];
            if (thing == null || thing.Destroyed || !thing.Spawned)
            {
                Items.RemoveAt(i);
            }
        }
    }

    internal static void Clear()
    {
        Items.Clear();
        boundGame = null;
    }

    private static void EnsureGame()
    {
        Game? current = Current.Game;
        if (!ReferenceEquals(current, boundGame))
        {
            Items.Clear();
            boundGame = current;
        }
    }
}

/// <summary>
/// Re-entrant batching scope for light-network rebuilds. Inside a scope, UpdateConnections and
/// UpdateDistributorCells only mark work dirty; the outermost scope exit runs a single
/// UpdateConnections (which itself refreshes DistributorCells).
/// </summary>
internal static class LightBatch
{
    [ThreadStatic]
    private static int depth;

    [ThreadStatic]
    private static bool dirty;

    internal static bool Active => depth > 0;

    internal static void Begin()
    {
        depth++;
    }

    /// <summary>Marks the current scope dirty when batching; false when not batching.</summary>
    internal static bool Defer()
    {
        if (depth == 0)
        {
            return false;
        }

        dirty = true;
        return true;
    }

    internal static void End()
    {
        if (depth == 0)
        {
            return;
        }

        depth--;
        if (depth != 0 || !dirty)
        {
            return;
        }

        dirty = false;
        try
        {
            P5LightNetworkPatch.RunUpdateConnections();
        }
        catch (Exception exception)
        {
            MonolynPerfFix.Warn("deferred light network refresh failed: " + exception);
        }
    }

    internal static void Reset()
    {
        depth = 0;
        dirty = false;
    }
}
