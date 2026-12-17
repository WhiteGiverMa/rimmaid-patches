using MiliraTheOneEntwinedWithYou.Lifecycle;
using RimWorld;
using Verse;
using Verse.AI;

namespace WhiteGiver.MTOEWYStasisStorage;

/// <summary>Uses upstream's home-map search first, then supports any current map without wiping.</summary>
internal static class IdealStasisRecoveryCellFinder
{
    private const int NearCenterRadius = 48;
    private const int NearbyFireRadius = 3;
    private const int NearbyHostileRadiusSquared = 225;

    internal static bool TryFindCell(Map map, Thing thing, out IntVec3 cell)
    {
        Pawn? pawn = thing as Pawn ?? (thing as Corpse)?.InnerPawn;
        if (pawn != null && map.IsPlayerHome
            && new IdealSafeCellFinder().TryFindRecoveryCell(map, pawn, out cell)
            && IsSafeCell(cell, map, thing, fallback: false))
        {
            return true;
        }

        if (CellFinder.TryFindRandomCellNear(map.Center, map, NearCenterRadius,
                candidate => IsSafeCell(candidate, map, thing, fallback: true), out cell))
        {
            return true;
        }

        if (CellFinder.TryFindRandomCell(map,
                candidate => IsSafeCell(candidate, map, thing, fallback: true), out cell))
        {
            return true;
        }

        // A one-shot deterministic fallback avoids probabilistic failure on a nearly full map.
        foreach (IntVec3 candidate in map.AllCells)
        {
            if (IsSafeCell(candidate, map, thing, fallback: true))
            {
                cell = candidate;
                return true;
            }
        }

        cell = IntVec3.Invalid;
        return false;
    }

    private static bool IsSafeCell(IntVec3 cell, Map map, Thing thing, bool fallback)
    {
        if (!cell.InBounds(map) || !cell.Standable(map) || map.thingGrid.ThingAt<Fire>(cell) != null)
        {
            return false;
        }

        TerrainDef? terrain = cell.GetTerrain(map);
        if (terrain == null || terrain.IsWater || terrain.dangerous)
        {
            return false;
        }

        if (thing is Pawn pawn && !GenTemperature.SafeTemperatureAtCell(pawn, cell, map))
        {
            return false;
        }

        if (fallback && (cell.Fogged(map) || HasNearbyFire(cell, map) || HasNearbyHostile(cell, map)))
        {
            return false;
        }

        return GenSpawn.CanSpawnAt(thing.def, cell, map, Rot4.South, canWipeEdifices: false)
            && !GenSpawn.WouldWipeAnythingWith(cell, Rot4.South, thing.def, map, static _ => true);
    }

    private static bool HasNearbyFire(IntVec3 cell, Map map)
    {
        for (int x = -NearbyFireRadius; x <= NearbyFireRadius; x++)
        {
            for (int z = -NearbyFireRadius; z <= NearbyFireRadius; z++)
            {
                if (x * x + z * z <= NearbyFireRadius * NearbyFireRadius)
                {
                    IntVec3 nearby = new(cell.x + x, 0, cell.z + z);
                    if (nearby.InBounds(map) && map.thingGrid.ThingAt<Fire>(nearby) != null)
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    private static bool HasNearbyHostile(IntVec3 cell, Map map)
    {
        var hostiles = map.attackTargetsCache.TargetsHostileToColony;
        if (hostiles == null)
        {
            return false;
        }

        foreach (IAttackTarget hostile in hostiles)
        {
            Thing? thing = hostile?.Thing;
            if (thing != null && thing.Spawned && thing.Map == map)
            {
                int x = thing.Position.x - cell.x;
                int z = thing.Position.z - cell.z;
                if (x * x + z * z <= NearbyHostileRadiusSquared)
                {
                    return true;
                }
            }
        }
        return false;
    }
}
