using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace WhiteGiver.Monolyn.PerfFix;

/// <summary>
/// P6: HediffComp_LightDamage.ApplyLightDamage.
/// Upstream hardcodes Find.CurrentMap (wrong map / NRE with no current map), then enumerates the
/// whole map twice: Any() for the check and RandomElement() for the pick, each paying a full
/// LineOfSight ray per candidate. The replacement scans pawn.Map once, filters cheap-to-expensive
/// and reservoir-samples a uniform target; the damage/beam/light tail is line-for-line identical.
/// </summary>
internal static class P6LightDamagePatch
{
    internal const string Label = "P6 light damage";

    private static MethodInfo? applyLightDamage;
    private static FieldInfo? propsField;
    private static FieldInfo? damageDefField;
    private static FieldInfo? currentLightField;
    private static Type? propsType;
    private static Type? lanternType;

    private static Func<object, float>? effectRadius;
    private static Func<object, float>? damageAmount;
    private static Func<object, float>? lightCost;
    private static Func<object, float>? armorPenetration;
    private static Func<object, Vector3>? sourceOffset;
    private static Func<object, ThingDef?>? beamEffect;
    private static Func<object, EffecterDef?>? impactEffecter;
    private static Func<object, EffecterDef?>? sourceEffecter;
    private static Func<object, float>? getLight;
    private static Action<object, float>? setLight;
    private static Func<Thing, ThingComp?>? getLanternComp;

    // Main-thread tick path only; cleared in finally so it never pins pawns between calls.
    private static readonly List<Pawn> Candidates = new();

    internal static int CandidateDraws { get; private set; }

    internal static void ResetCandidateDraws()
    {
        CandidateDraws = 0;
    }

    internal static bool ContractOk()
    {
        applyLightDamage = MonolynReflection.Method(
            MonolynReflection.LightDamageType,
            "ApplyLightDamage",
            Type.EmptyTypes,
            false,
            typeof(void),
            "P6 HediffComp_LightDamage.ApplyLightDamage");

        propsField = MonolynReflection.Field(
            typeof(HediffComp),
            "props",
            null,
            false,
            "P6 HediffComp.props");
        damageDefField = MonolynReflection.Field(
            MonolynReflection.LightDamageType,
            "EB",
            typeof(DamageDef),
            false,
            "P6 HediffComp_LightDamage.EB");

        propsType = MonolynReflection.ResolveType("ASEL.HediffCompProperties_LightDamage");
        lanternType = MonolynReflection.LanternStorageType;

        effectRadius = FloatField(propsType, "effectRadius", "P6 effectRadius");
        damageAmount = FloatField(propsType, "damageAmount", "P6 damageAmount");
        lightCost = FloatField(propsType, "lightCost", "P6 lightCost");
        armorPenetration = FloatField(propsType, "armorPenetration", "P6 armorPenetration");
        sourceOffset = VectorField(propsType, "sourceOffset", "P6 sourceOffset");
        beamEffect = DefField<ThingDef>(propsType, "BeamEffect", "P6 BeamEffect");
        impactEffecter = DefField<EffecterDef>(propsType, "impactEffecter", "P6 impactEffecter");
        sourceEffecter = DefField<EffecterDef>(propsType, "sourceEffecter", "P6 sourceEffecter");

        currentLightField = MonolynReflection.Field(lanternType, "currentLight", typeof(float), false, "P6 CompLightStorageLantern.currentLight");

        if (currentLightField != null)
        {
            try
            {
                getLight = Reflect.FieldGetter<float>(currentLightField);
                setLight = Reflect.FieldSetter<float>(currentLightField);
            }
            catch (Exception exception)
            {
                MonolynPerfFix.Warn("P6 could not compile currentLight accessors: " + exception.Message);
                getLight = null;
                setLight = null;
            }
        }

        if (lanternType != null)
        {
            try
            {
                getLanternComp = Reflect.TryGetCompAccessor(lanternType);
            }
            catch (Exception exception)
            {
                MonolynPerfFix.Warn("P6 could not build lantern comp accessor: " + exception.Message);
                getLanternComp = null;
            }
        }

        return MonolynReflection.LightDamageType != null
            && applyLightDamage != null
            && propsField != null
            && damageDefField != null
            && propsType != null
            && lanternType != null
            && effectRadius != null
            && damageAmount != null
            && lightCost != null
            && armorPenetration != null
            && sourceOffset != null
            && beamEffect != null
            && impactEffecter != null
            && sourceEffecter != null
            && getLight != null
            && setLight != null
            && getLanternComp != null;
    }

    private static Func<object, float>? FloatField(Type? owner, string name, string label)
    {
        FieldInfo? field = MonolynReflection.Field(owner, name, typeof(float), false, label);
        if (field == null)
        {
            return null;
        }

        try
        {
            return Reflect.FieldGetter<float>(field);
        }
        catch (Exception exception)
        {
            MonolynPerfFix.Warn(label + " accessor failed: " + exception.Message);
            return null;
        }
    }

    private static Func<object, Vector3>? VectorField(Type? owner, string name, string label)
    {
        FieldInfo? field = MonolynReflection.Field(owner, name, typeof(Vector3), false, label);
        if (field == null)
        {
            return null;
        }

        try
        {
            return Reflect.FieldGetter<Vector3>(field);
        }
        catch (Exception exception)
        {
            MonolynPerfFix.Warn(label + " accessor failed: " + exception.Message);
            return null;
        }
    }

    private static Func<object, T?>? DefField<T>(Type? owner, string name, string label) where T : Def
    {
        FieldInfo? field = MonolynReflection.Field(owner, name, typeof(T), false, label);
        if (field == null)
        {
            return null;
        }

        try
        {
            return Reflect.FieldGetter<T?>(field);
        }
        catch (Exception exception)
        {
            MonolynPerfFix.Warn(label + " accessor failed: " + exception.Message);
            return null;
        }
    }

    internal static bool Install(Harmony harmony)
    {
        if (applyLightDamage == null)
        {
            MonolynPerfFix.Warn("P6 patch skipped: target missing.");
            return false;
        }

        try
        {
            harmony.Patch(applyLightDamage, prefix: new HarmonyMethod(typeof(P6LightDamagePatch), nameof(ApplyLightDamagePrefix)));
            return true;
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " could not patch P6 ApplyLightDamage: " + exception);
            return false;
        }
    }

    internal static bool ApplyLightDamagePrefix(HediffComp __instance)
    {
        try
        {
            Apply(__instance);
        }
        catch (Exception exception)
        {
            // Never fall back to upstream here: a partially applied tail must not be applied twice.
            Log.Error(MonolynPerfFix.LogPrefix + " P6 ApplyLightDamage replacement failed: " + exception);
        }

        return false;
    }

    private static void Apply(HediffComp comp)
    {
        if (comp == null || effectRadius == null || damageAmount == null || lightCost == null
            || armorPenetration == null || sourceOffset == null || beamEffect == null
            || impactEffecter == null || sourceEffecter == null || getLight == null || setLight == null
            || getLanternComp == null || damageDefField == null)
        {
            return;
        }

        HediffWithComps? parent = comp.parent;
        Pawn? pawn = parent?.pawn;
        if (pawn == null)
        {
            return;
        }

        ThingComp? lantern = FindLightComp(pawn);
        object props = comp.props;
        if (props == null || !propsType!.IsInstanceOfType(props))
        {
            return;
        }

        float cost = lightCost(props);
        if (lantern == null || getLight(lantern) < cost)
        {
            pawn.health.RemoveHediff(parent);
            return;
        }

        float radius = effectRadius(props);
        Pawn? chosen = null;
        Map? map = pawn.Map;
        if (map != null)
        {
            Candidates.Clear();
            try
            {
                IReadOnlyList<Pawn> spawned = map.mapPawns.AllPawnsSpawned;
                for (int i = 0; i < spawned.Count; i++)
                {
                    Pawn other = spawned[i];
                    if (other == null || other == pawn)
                    {
                        continue;
                    }

                    if (!GenHostility.HostileTo(other, pawn.Faction))
                    {
                        continue;
                    }

                    if (!other.Position.InHorDistOf(pawn.Position, radius))
                    {
                        continue;
                    }

                    if (!GenSight.LineOfSight(pawn.Position, other.Position, map, false))
                    {
                        continue;
                    }

                    Candidates.Add(other);
                }

                int count = Candidates.Count;
                if (count == 1)
                {
                    chosen = Candidates[0];
                }
                else if (count > 1)
                {
                    // One RNG draw, strictly uniform over the verified candidate list.
                    CandidateDraws++;
                    chosen = Candidates[Rand.Range(0, count)];
                }
            }
            finally
            {
                Candidates.Clear();
            }
        }

        if (chosen != null)
        {
            ThingDef? beamDef = beamEffect(props);
            EffecterDef? impactDef = impactEffecter(props);
            DamageDef? damageDef = damageDefField.GetValue(comp) as DamageDef;
            if (beamDef != null && impactDef != null && damageDef != null)
            {
                float amount = damageAmount(props);
                float armor = armorPenetration(props);
                TargetInfo source = new(pawn.Position, pawn.Map, false);
                TargetInfo target = new(chosen.Position, chosen.Map, false);
                MoteDualAttached beam = (MoteDualAttached)ThingMaker.MakeThing(beamDef, null);
                beam.Attach(source, target, sourceOffset(props), Vector3.zero);
                beam.Scale = 1f;
                GenSpawn.Spawn(beam, chosen.Position, chosen.Map, WipeMode.Vanish);

                Effecter impact = impactDef.Spawn();
                impact.Trigger(chosen, chosen, -1);
                impact.Cleanup();

                chosen.stances?.stunner?.StunFor(50, pawn, true, true, false);

                chosen.TakeDamage(new DamageInfo(
                    damageDef,
                    amount,
                    armor,
                    -1f,
                    pawn,
                    null,
                    null,
                    (DamageInfo.SourceCategory)0,
                    chosen,
                    true,
                    true,
                    QualityCategory.Normal,
                    true,
                    false));
                chosen.TakeDamage(new DamageInfo(
                    DamageDefOf.EMP,
                    10f,
                    0f,
                    -1f,
                    null,
                    null,
                    null,
                    (DamageInfo.SourceCategory)0,
                    null,
                    true,
                    true,
                    QualityCategory.Normal,
                    true,
                    false));

                float remaining = getLight(lantern) - cost;
                setLight(lantern, remaining);

                EffecterDef? originalSource = sourceEffecter(props);
                if (originalSource != null)
                {
                    Effecter sourceEffect = originalSource.Spawn();
                    sourceEffect.Trigger(pawn, pawn, -1);
                    sourceEffect.Cleanup();
                }
            }
        }
        else if (pawn.Faction != Faction.OfPlayer)
        {
            pawn.health.RemoveHediff(parent);
            return;
        }

        float after = getLight(lantern) - 5f;
        if (after < 0f)
        {
            after = 0f;
        }

        setLight(lantern, after);
    }

    /// <summary>Mirrors HediffComp_LightDamage.FindLightComp (equipment first, then worn apparel).</summary>
    private static ThingComp? FindLightComp(Pawn pawn)
    {
        if (getLanternComp == null)
        {
            return null;
        }

        ThingWithComps? primary = pawn.equipment?.Primary;
        if (primary != null)
        {
            ThingComp? comp = getLanternComp(primary);
            if (comp != null)
            {
                return comp;
            }
        }

        if (pawn.apparel != null)
        {
            List<Apparel> worn = pawn.apparel.WornApparel;
            for (int i = 0; i < worn.Count; i++)
            {
                Apparel apparel = worn[i];
                if (apparel == null)
                {
                    continue;
                }

                ThingComp? comp = getLanternComp(apparel);
                if (comp != null)
                {
                    return comp;
                }
            }
        }

        return null;
    }
}
