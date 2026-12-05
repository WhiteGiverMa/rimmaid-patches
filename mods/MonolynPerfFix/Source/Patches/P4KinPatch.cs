using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WhiteGiver.Monolyn.PerfFix;

/// <summary>
/// P4: Every Pawn.SetFaction (raid spawns, mech spawns, animals, prisoners) makes ASEL rescan all
/// free colonists and rebuild their Consanguinity relations. UpdateKin can only create relations
/// involving a pawn that is now in the player faction and carries the UnitaryCohesion gene, so
/// everything else exits before the scan. The relation rebuild itself is replaced by an
/// allocation-free loop with the Consanguinity def cached.
/// </summary>
internal static class P4KinPatch
{
    internal const string Label = "P4 SetFaction kinship";

    private static MethodInfo? setFactionPostfix;
    private static MethodInfo? setRelationships;
    private static MethodInfo? pawnSpawnSetup;
    private static FieldInfo? geneDefField;
    private static PawnRelationDef? consanguinity;
    private static bool consanguinityResolved;
    private static bool consanguinityWarned;

    internal static bool ContractOk()
    {
        setFactionPostfix = MonolynReflection.Method(
            MonolynReflection.HarmonyPatchesType,
            "SetFaction_Postfix",
            new[] { typeof(Pawn) },
            true,
            typeof(void),
            "P4 HarmonyPatches.SetFaction_Postfix");
        setRelationships = MonolynReflection.Method(
            MonolynReflection.KinGeneType,
            "SetRelationships",
            Type.EmptyTypes,
            false,
            typeof(void),
            "P4 Gene_UnitaryCohesion.SetRelationships");
        pawnSpawnSetup = MonolynReflection.Method(
            typeof(Pawn),
            "SpawnSetup",
            new[] { typeof(Map), typeof(bool) },
            false,
            typeof(void),
            "P4 Pawn.SpawnSetup");
        geneDefField = MonolynReflection.Field(
            MonolynReflection.GeneDefOfType,
            "UnitaryCohesion",
            typeof(GeneDef),
            true,
            "P4 MNGeneDefOf.UnitaryCohesion");

        consanguinity = null;
        consanguinityResolved = false;

        return MonolynReflection.HarmonyPatchesType != null
            && MonolynReflection.KinGeneType != null
            && setFactionPostfix != null
            && setRelationships != null
            && pawnSpawnSetup != null
            && geneDefField != null;
    }

    private static void ResolveConsanguinity()
    {
        if (consanguinityResolved && consanguinity != null)
        {
            return;
        }

        try
        {
            consanguinity = DefDatabase<PawnRelationDef>.GetNamedSilentFail("Consanguinity");
            consanguinityResolved = consanguinity != null;
            if (!consanguinityResolved && !consanguinityWarned)
            {
                consanguinityWarned = true;
                MonolynPerfFix.Warn("P4 Consanguinity relation def not found yet; falling back to upstream.");
            }
        }
        catch (Exception exception)
        {
            consanguinity = null;
            consanguinityResolved = false;
            if (!consanguinityWarned)
            {
                consanguinityWarned = true;
                MonolynPerfFix.Warn("P4 Consanguinity relation def not found yet: " + exception.Message);
            }
        }
    }

    private static GeneDef? KinGene
    {
        get
        {
            try
            {
                return geneDefField?.GetValue(null) as GeneDef;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    internal static bool Install(Harmony harmony)
    {
        int installed = 0;
        installed += TryPatch(harmony, setFactionPostfix, "P4 SetFaction_Postfix", prefix: new HarmonyMethod(typeof(P4KinPatch), nameof(SetFactionPostfixPrefix)));
        installed += TryPatch(harmony, setRelationships, "P4 SetRelationships", prefix: new HarmonyMethod(typeof(P4KinPatch), nameof(SetRelationshipsPrefix)));
        installed += TryPatch(harmony, pawnSpawnSetup, "P4 Pawn.SpawnSetup kinship", postfix: new HarmonyMethod(typeof(P4KinPatch), nameof(PawnSpawnSetupPostfix)));
        return installed > 0;
    }

    private static int TryPatch(Harmony harmony, MethodInfo? target, string label, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null)
    {
        if (target == null)
        {
            MonolynPerfFix.Warn(label + " patch skipped: target missing.");
            return 0;
        }

        try
        {
            harmony.Patch(target, prefix: prefix, postfix: postfix);
            return 1;
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " could not patch " + label + ": " + exception);
            return 0;
        }
    }

    /// <summary>
    /// UpdateKin calls SetRelationships for every colonist carrying the gene, regardless of the
    /// gene's active state, so the exact gate is "player faction AND gene present". A pawn without
    /// the gene cannot gain a Consanguinity relation, and leaving a faction never removes one, so
    /// skipping those calls is mathematically equivalent.
    /// </summary>
    internal static bool SetFactionPostfixPrefix(Pawn __0)
    {
        try
        {
            if (__0 == null || Current.Game == null)
            {
                return false;
            }

            Faction? player = Faction.OfPlayerSilentFail;
            if (player == null || __0.Faction != player)
            {
                return false;
            }

            GeneDef? gene = KinGene;
            if (gene == null)
            {
                // Cannot evaluate the gene gate: preserve upstream behaviour.
                return true;
            }

            Pawn_GeneTracker? genes = __0.genes;
            if (genes == null || genes.GetGene(gene) == null)
            {
                return false;
            }

            return true;
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " P4 SetFaction gate failed, falling back to upstream: " + exception);
            return true;
        }
    }

    /// <summary>
    /// Second precise entry point: a player pawn carrying the gene enters a map after being
    /// off-map (caravan, pod, cryptosleep, quest lodger). SetFaction ran while Map was null, so
    /// relations could not be built then; rebuilding the carrier's own gene relations here is
    /// O(pawns on that map), allocation-free, and adds both directions for every same-faction
    /// active-gene pawn (the gene's own SetRelationships checks the *other* pawn's gene, exactly
    /// like upstream). Hostile/no-gene spawns exit on the cheap faction/gene gate.
    /// </summary>
    internal static void PawnSpawnSetupPostfix(Pawn __instance, bool respawningAfterLoad)
    {
        try
        {
            // Loading a save: relations are already serialized and a per-colonist rebuild here
            // would turn map load into an O(colonists x map-things) scan. Only live spawns need it.
            if (respawningAfterLoad || __instance == null || Current.Game == null)
            {
                return;
            }

            Faction? player = Faction.OfPlayerSilentFail;
            if (player == null || __instance.Faction != player)
            {
                return;
            }

            GeneDef? gene = KinGene;
            if (gene == null)
            {
                return;
            }

            Pawn_GeneTracker? genes = __instance.genes;
            Gene? carrier = genes?.GetGene(gene);
            if (carrier == null || __instance.relations == null || setRelationships == null)
            {
                return;
            }

            // Invokes the patched, zero-allocation SetRelationships on the carrier itself.
            setRelationships.Invoke(carrier, null);
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " P4 spawn kinship update failed: " + exception);
        }
    }

    /// <summary>Allocation-free equivalent of Gene_UnitaryCohesion.SetRelationships.</summary>
    internal static bool SetRelationshipsPrefix(Gene __instance)
    {
        try
        {
            if (__instance == null)
            {
                return false;
            }

            Pawn? pawn = __instance.pawn;
            Map? map = pawn?.Map;
            if (pawn == null || map == null || pawn.Faction == null || pawn.relations == null)
            {
                return false;
            }

            GeneDef? def = __instance.def;
            ResolveConsanguinity();
            PawnRelationDef? relation = consanguinity;
            if (def == null || relation == null)
            {
                return true;
            }

            System.Collections.Generic.List<Pawn> all = map.mapPawns.AllPawns;
            Faction faction = pawn.Faction;
            for (int i = 0; i < all.Count; i++)
            {
                Pawn other = all[i];
                if (other == null || other == pawn || other.Faction != faction || other.relations == null)
                {
                    continue;
                }

                Pawn_GeneTracker? otherGenes = other.genes;
                if (otherGenes == null || !otherGenes.HasActiveGene(def))
                {
                    continue;
                }

                if (!pawn.relations.DirectRelationExists(relation, other))
                {
                    pawn.relations.AddDirectRelation(relation, other);
                }

                if (!other.relations.DirectRelationExists(relation, pawn))
                {
                    other.relations.AddDirectRelation(relation, pawn);
                }
            }

            return false;
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " P4 SetRelationships replacement failed, skipping update: " + exception);
            return false;
        }
    }
}
