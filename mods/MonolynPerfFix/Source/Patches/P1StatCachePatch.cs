using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace WhiteGiver.Monolyn.PerfFix;

/// <summary>
/// P1: Building_Crucible.MaxHeat/CoolingRate and the lantern light stats are recomputed through
/// StatWorker on every read (Tick and DrawAt included). ASEL's StatDefs do not set cacheable, so
/// the vanilla temporaryStatCache stays null and passing cacheStaleAfterTicks=60 there is a no-op.
/// This module keeps a 60 tick (1 s) weak memo per thing/property instead: values are identical to
/// the uncached calculation, facility/quality changes are picked up within one second, and weak
/// keys never pin destroyed things.
/// </summary>
internal static class P1StatCachePatch
{
    internal const string Label = "P1 stat cache";
    private const int CacheStaleAfterTicks = 60;

    private sealed class Entry
    {
        internal float Value;
        internal int Tick;
    }

    /// <summary>Weak per-thing memo for one computed property.</summary>
    private sealed class CachedValue
    {
        private readonly ConditionalWeakTable<Thing, Entry> cache = new();
        private readonly Func<Thing, float?> compute;

        internal CachedValue(Func<Thing, float?> compute)
        {
            this.compute = compute;
        }

        internal bool TryGet(Thing thing, out float value)
        {
            int? now = CurrentTick();
            if (now == null)
            {
                float? uncached = compute(thing);
                value = uncached.GetValueOrDefault();
                return uncached.HasValue;
            }

            int tick = now.Value;
            if (cache.TryGetValue(thing, out Entry? entry) && entry.Tick <= tick && tick - entry.Tick < CacheStaleAfterTicks)
            {
                value = entry.Value;
                return true;
            }

            float? computed = compute(thing);
            if (!computed.HasValue)
            {
                value = 0f;
                return false;
            }

            cache.AddOrUpdate(thing, new Entry { Value = computed.Value, Tick = tick });
            value = computed.Value;
            return true;
        }

        private static int? CurrentTick()
        {
            try
            {
                return Current.Game?.tickManager?.TicksGame;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    private static FieldInfo? heatField;
    private static FieldInfo? coolingRateField;
    private static FieldInfo? coolingEfficiencyField;
    private static FieldInfo? lightCapacityField;
    private static FieldInfo? lightDecayField;
    private static FieldInfo? lightCollectionField;

    private static CachedValue? maxHeat;
    private static CachedValue? coolingRate;
    private static CachedValue? maxLight;
    private static CachedValue? decay;
    private static CachedValue? charge;

    private static MethodInfo? maxHeatGetter;
    private static MethodInfo? coolingRateGetter;
    private static MethodInfo? maxLightGetter;
    private static MethodInfo? decayGetter;
    private static MethodInfo? chargeGetter;

    internal static bool ContractOk()
    {
        heatField = StatField("ForgeHeatCapacity", "P1 ForgeHeatCapacity");
        coolingRateField = StatField("ForgeCoolingRate", "P1 ForgeCoolingRate");
        coolingEfficiencyField = StatField("ForgeCoolingEfficiency", "P1 ForgeCoolingEfficiency");
        lightCapacityField = StatField("MNLightCapacity", "P1 MNLightCapacity");
        lightDecayField = StatField("LightDecayAmount", "P1 LightDecayAmount");
        lightCollectionField = StatField("LightCollectionAmount", "P1 LightCollectionAmount");

        maxHeat = heatField == null ? null : new CachedValue(thing => Value(thing, heatField));
        coolingRate = coolingRateField == null || coolingEfficiencyField == null
            ? null
            : new CachedValue(thing =>
            {
                float? rate = Value(thing, coolingRateField);
                float? efficiency = Value(thing, coolingEfficiencyField);
                if (!rate.HasValue || !efficiency.HasValue)
                {
                    return null;
                }

                // Must stay bit-identical to Building_Crucible.CoolingRate.
                return Mathf.Max(2f, rate.Value * efficiency.Value);
            });
        maxLight = lightCapacityField == null ? null : new CachedValue(thing => Value(thing, lightCapacityField));
        decay = lightDecayField == null ? null : new CachedValue(thing => Value(thing, lightDecayField));
        charge = lightCollectionField == null ? null : new CachedValue(thing => Value(thing, lightCollectionField));

        maxHeatGetter = Getter(MonolynReflection.CrucibleType, "MaxHeat", "P1 Building_Crucible.MaxHeat");
        coolingRateGetter = Getter(MonolynReflection.CrucibleType, "CoolingRate", "P1 Building_Crucible.CoolingRate");
        maxLightGetter = Getter(MonolynReflection.LanternStorageType, "MaxLight", "P1 CompLightStorageLantern.MaxLight");
        decayGetter = Getter(MonolynReflection.LightChargeType, "decay", "P1 CompLightCharge.decay");
        chargeGetter = Getter(MonolynReflection.LightChargeType, "charge", "P1 CompLightCharge.charge");

        return heatField != null && coolingRateField != null && coolingEfficiencyField != null
            && lightCapacityField != null && lightDecayField != null && lightCollectionField != null
            && maxHeat != null && coolingRate != null && maxLight != null && decay != null && charge != null
            && maxHeatGetter != null && coolingRateGetter != null && maxLightGetter != null
            && decayGetter != null && chargeGetter != null;
    }

    private static float? Value(Thing thing, FieldInfo defOfField)
    {
        try
        {
            return defOfField.GetValue(null) is StatDef stat
                ? StatExtension.GetStatValue(thing, stat, true, -1)
                : null;
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " P1 could not read " + defOfField.Name + ": " + exception);
            return null;
        }
    }

    private static FieldInfo? StatField(string fieldName, string label)
    {
        return MonolynReflection.Field(MonolynReflection.MiscDefOfType, fieldName, typeof(StatDef), true, label);
    }

    private static MethodInfo? Getter(Type? owner, string name, string label)
    {
        PropertyInfo? property = MonolynReflection.PropertyGetter(owner, name, typeof(float), label);
        return property?.GetGetMethod(true);
    }

    internal static bool Install(Harmony harmony)
    {
        int installed = 0;
        installed += TryPatch(harmony, maxHeatGetter, "P1 MaxHeat", new HarmonyMethod(typeof(P1StatCachePatch), nameof(MaxHeatPrefix)));
        installed += TryPatch(harmony, coolingRateGetter, "P1 CoolingRate", new HarmonyMethod(typeof(P1StatCachePatch), nameof(CoolingRatePrefix)));
        installed += TryPatch(harmony, maxLightGetter, "P1 MaxLight", new HarmonyMethod(typeof(P1StatCachePatch), nameof(MaxLightPrefix)));
        installed += TryPatch(harmony, decayGetter, "P1 decay", new HarmonyMethod(typeof(P1StatCachePatch), nameof(DecayPrefix)));
        installed += TryPatch(harmony, chargeGetter, "P1 charge", new HarmonyMethod(typeof(P1StatCachePatch), nameof(ChargePrefix)));
        return installed > 0;
    }

    private static int TryPatch(Harmony harmony, MethodInfo? target, string label, HarmonyMethod prefix)
    {
        if (target == null)
        {
            MonolynPerfFix.Warn(label + " patch skipped: target missing.");
            return 0;
        }

        try
        {
            harmony.Patch(target, prefix: prefix);
            return 1;
        }
        catch (Exception exception)
        {
            Log.Error(MonolynPerfFix.LogPrefix + " could not patch " + label + ": " + exception);
            return 0;
        }
    }

    internal static bool MaxHeatPrefix(Thing __instance, ref float __result)
    {
        if (__instance == null || maxHeat == null || !maxHeat.TryGet(__instance, out float value))
        {
            return true;
        }

        __result = value;
        return false;
    }

    internal static bool CoolingRatePrefix(Thing __instance, ref float __result)
    {
        if (__instance == null || coolingRate == null || !coolingRate.TryGet(__instance, out float value))
        {
            return true;
        }

        __result = value;
        return false;
    }

    internal static bool MaxLightPrefix(ThingComp __instance, ref float __result)
    {
        Thing? parent = __instance?.parent;
        if (parent == null || maxLight == null || !maxLight.TryGet(parent, out float value))
        {
            return true;
        }

        __result = value;
        return false;
    }

    internal static bool DecayPrefix(ThingComp __instance, ref float __result)
    {
        Thing? parent = __instance?.parent;
        if (parent == null || decay == null || !decay.TryGet(parent, out float value))
        {
            return true;
        }

        __result = value;
        return false;
    }

    internal static bool ChargePrefix(ThingComp __instance, ref float __result)
    {
        Thing? parent = __instance?.parent;
        if (parent == null || charge == null || !charge.TryGet(parent, out float value))
        {
            return true;
        }

        __result = value;
        return false;
    }
}
