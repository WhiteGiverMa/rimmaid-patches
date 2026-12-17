using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace WhiteGiver.EmbergardenTentacleProjectileFix;

/// <summary>
/// Sidecar entry point. The upstream type is resolved by name at runtime; the project has no
/// compile-time reference to Embergarden.dll. A renamed/moved member only disables this patch.
/// </summary>
[StaticConstructorOnStartup]
public static class EmbergardenTentacleProjectileFix
{
    public const string HarmonyId = "whitegiver.embergarden.tentacleprojectilefix";

    internal const string LogPrefix = "[Embergarden Tentacle Projectile Fix]";

    internal const string AuditedEmbergardenSha256 = "05BE81EA179C84900A64038824F079992796507049D9EECC6F646A87E1426B68";

    private static Harmony? harmony;

    public static bool IsApplied => harmony != null;

    static EmbergardenTentacleProjectileFix()
    {
        Apply();
    }

    public static void Apply()
    {
        if (harmony != null)
        {
            return;
        }

        try
        {
            if (!ProjectileTentacleContract.Resolve())
            {
                Log.Warning(LogPrefix + " could not resolve Embergarden.Projectile_Tentacle and its expected members; sidecar is inactive.");
                return;
            }

            WarnIfUpstreamChanged();

            Harmony instance = new(HarmonyId);
            instance.Patch(
                ProjectileTentacleContract.TickMethod,
                new HarmonyMethod(typeof(ProjectileTentacleTickPatch), nameof(ProjectileTentacleTickPatch.Prefix)),
                null,
                null,
                null);

            harmony = instance;
            Log.Message(LogPrefix + " active: Projectile_Tentacle.Tick guarded (index lower bound, empty trail, index-1 guard).");
        }
        catch (Exception exception)
        {
            Log.Error(LogPrefix + " failed to install: " + exception);
        }
    }

    public static void Unapply()
    {
        if (harmony == null)
        {
            return;
        }

        try
        {
            harmony.UnpatchAll(HarmonyId);
        }
        catch (Exception exception)
        {
            Log.Error(LogPrefix + " failed to remove patches: " + exception);
        }
        finally
        {
            harmony = null;
        }
    }

    private static void WarnIfUpstreamChanged()
    {
        try
        {
            string? path = ProjectileTentacleContract.TentacleType?.Assembly.Location;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }

            using FileStream stream = File.OpenRead(path);
            string hash = Convert.ToHexString(SHA256.HashData(stream));
            if (!string.Equals(hash, AuditedEmbergardenSha256, StringComparison.OrdinalIgnoreCase))
            {
                Log.Warning(LogPrefix + " Embergarden.dll changed since the audited build (expected " +
                    AuditedEmbergardenSha256 + ", got " + hash + "). The index guards still apply, but re-check the upstream Tick/HitEffect before keeping this patch.");
            }
        }
        catch (Exception exception)
        {
            Log.Warning(LogPrefix + " could not hash Embergarden.dll: " + exception.Message);
        }
    }
}

/// <summary>
/// Explicit contract for the audited upstream shape. Every member is required; any missing or
/// retyped member makes <see cref="Resolve"/> fail so the original method is left untouched.
/// </summary>
internal static class ProjectileTentacleContract
{
    internal static Type? TentacleType;
    internal static Type? PropsType;
    internal static MethodInfo TickMethod = null!;
    internal static MethodInfo ImpactMethod = null!;

    internal static AccessTools.FieldRef<object, List<Vector3>> Tentacles = null!;
    internal static AccessTools.FieldRef<object, int> Index = null!;
    internal static AccessTools.FieldRef<object, float?> Angle = null!;
    internal static AccessTools.FieldRef<object, Color?> EmissionColor = null!;
    internal static AccessTools.FieldRef<object, int> TickPerTentacle = null!;
    internal static AccessTools.FieldRef<object, EffecterDef> Effecter = null!;
    internal static AccessTools.FieldRef<object, EffecterDef> HitEffecter = null!;
    internal static AccessTools.FieldRef<object, FleckDef> TentacleFleck = null!;
    internal static AccessTools.FieldRef<object, FleckDef> HeadFleck = null!;
    internal static AccessTools.FieldRef<object, FleckDef> HitFleck = null!;
    internal static AccessTools.FieldRef<object, Color> ColorA = null!;
    internal static AccessTools.FieldRef<object, Color> ColorB = null!;

    internal static AccessTools.FieldRef<Projectile, int> Lifetime = null!;
    internal static AccessTools.FieldRef<Projectile, int> TicksToImpact = null!;
    internal static AccessTools.FieldRef<Projectile, Vector3> Origin = null!;
    internal static AccessTools.FieldRef<Projectile, Vector3> Destination = null!;
    internal static AccessTools.FieldRef<Projectile, bool> Landed = null!;

    internal static bool Resolve()
    {
        try
        {
            TentacleType = AccessTools.TypeByName("Embergarden.Projectile_Tentacle");
            PropsType = AccessTools.TypeByName("Embergarden.ProjectileProperties_Tentacle");

            if (TentacleType == null || PropsType == null)
            {
                return false;
            }

            if (!typeof(Projectile).IsAssignableFrom(TentacleType) ||
                !typeof(ProjectileProperties).IsAssignableFrom(PropsType))
            {
                return false;
            }

            TickMethod = AccessTools.Method(TentacleType, "Tick", Type.EmptyTypes);
            ImpactMethod = AccessTools.Method(TentacleType, "Impact", new[] { typeof(Thing), typeof(bool) });

            if (TickMethod == null ||
                TickMethod.DeclaringType != TentacleType ||
                TickMethod.IsStatic ||
                TickMethod.ReturnType != typeof(void) ||
                TickMethod.GetParameters().Length != 0)
            {
                return false;
            }

            if (ImpactMethod == null ||
                ImpactMethod.DeclaringType != TentacleType ||
                ImpactMethod.IsStatic ||
                ImpactMethod.ReturnType != typeof(void))
            {
                return false;
            }

            if (!FieldIs(TentacleType, "tentacles", typeof(List<Vector3>)) ||
                !FieldIs(TentacleType, "index", typeof(int)) ||
                !FieldIs(TentacleType, "angle", typeof(float?)) ||
                !FieldIs(TentacleType, "EmissionColor", typeof(Color?)))
            {
                return false;
            }

            if (!FieldIs(PropsType, "tickPerTentacle", typeof(int)) ||
                !FieldIs(PropsType, "effecterDef", typeof(EffecterDef)) ||
                !FieldIs(PropsType, "hitEffecterDef", typeof(EffecterDef)) ||
                !FieldIs(PropsType, "tentacleFleck", typeof(FleckDef)) ||
                !FieldIs(PropsType, "tentacleHeadFleck", typeof(FleckDef)) ||
                !FieldIs(PropsType, "tentacleHitFleck", typeof(FleckDef)) ||
                !FieldIs(PropsType, "colorA", typeof(Color)) ||
                !FieldIs(PropsType, "colorB", typeof(Color)))
            {
                return false;
            }

            if (!FieldIs(typeof(Projectile), "lifetime", typeof(int)) ||
                !FieldIs(typeof(Projectile), "ticksToImpact", typeof(int)) ||
                !FieldIs(typeof(Projectile), "origin", typeof(Vector3)) ||
                !FieldIs(typeof(Projectile), "destination", typeof(Vector3)) ||
                !FieldIs(typeof(Projectile), "landed", typeof(bool)))
            {
                return false;
            }

            Tentacles = AccessTools.FieldRefAccess<List<Vector3>>(TentacleType, "tentacles");
            Index = AccessTools.FieldRefAccess<int>(TentacleType, "index");
            Angle = AccessTools.FieldRefAccess<float?>(TentacleType, "angle");
            EmissionColor = AccessTools.FieldRefAccess<Color?>(TentacleType, "EmissionColor");

            TickPerTentacle = AccessTools.FieldRefAccess<int>(PropsType, "tickPerTentacle");
            Effecter = AccessTools.FieldRefAccess<EffecterDef>(PropsType, "effecterDef");
            HitEffecter = AccessTools.FieldRefAccess<EffecterDef>(PropsType, "hitEffecterDef");
            TentacleFleck = AccessTools.FieldRefAccess<FleckDef>(PropsType, "tentacleFleck");
            HeadFleck = AccessTools.FieldRefAccess<FleckDef>(PropsType, "tentacleHeadFleck");
            HitFleck = AccessTools.FieldRefAccess<FleckDef>(PropsType, "tentacleHitFleck");
            ColorA = AccessTools.FieldRefAccess<Color>(PropsType, "colorA");
            ColorB = AccessTools.FieldRefAccess<Color>(PropsType, "colorB");

            Lifetime = AccessTools.FieldRefAccess<Projectile, int>("lifetime");
            TicksToImpact = AccessTools.FieldRefAccess<Projectile, int>("ticksToImpact");
            Origin = AccessTools.FieldRefAccess<Projectile, Vector3>("origin");
            Destination = AccessTools.FieldRefAccess<Projectile, Vector3>("destination");
            Landed = AccessTools.FieldRefAccess<Projectile, bool>("landed");

            return true;
        }
        catch (Exception exception)
        {
            Log.Warning(EmbergardenTentacleProjectileFix.LogPrefix + " contract resolution failed: " + exception.Message);
            return false;
        }
    }

    private static bool FieldIs(Type owner, string name, Type expected)
    {
        FieldInfo? field = owner.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return field != null && field.FieldType == expected;
    }
}

/// <summary>
/// Reimplementation of the upstream <c>Projectile_Tentacle.Tick</c>. It preserves the upstream
/// flow (comp tick, lifetime/flight animation, landed and impact branches) but never feeds a
/// negative or out-of-range index to the tentacle trail list.
/// </summary>
internal static class ProjectileTentacleTickPatch
{
    public static bool Prefix(object __instance)
    {
        if (__instance is not Projectile projectile)
        {
            return true;
        }

        if (ProjectileTentacleContract.PropsType is not { } propsType ||
            projectile.def?.projectile is not { } props ||
            !propsType.IsInstanceOfType(props))
        {
            return true;
        }

        Tick(projectile);
        return false;
    }

    internal static void Tick(Projectile projectile)
    {
        List<ThingComp>? comps = projectile.AllComps;
        if (comps != null)
        {
            for (int i = 0; i < comps.Count; i++)
            {
                comps[i].CompTick();
            }
        }

        ProjectileTentacleContract.Lifetime(projectile)--;
        int lifetime = ProjectileTentacleContract.Lifetime(projectile);

        object props = projectile.def.projectile;
        Vector3 origin = ProjectileTentacleContract.Origin(projectile);
        Vector3 destination = ProjectileTentacleContract.Destination(projectile);
        float startingTicksToImpact = (origin - destination).magnitude / projectile.def.projectile.SpeedTilesPerTick;
        int flightTicks = (int)startingTicksToImpact - lifetime;

        int tickPerTentacle = ProjectileTentacleContract.TickPerTentacle(props);
        if (tickPerTentacle > 0 && flightTicks % tickPerTentacle == 0)
        {
            if (!ProjectileTentacleContract.EmissionColor(projectile).HasValue)
            {
                ProjectileTentacleContract.EmissionColor(projectile) = Color.Lerp(
                    ProjectileTentacleContract.ColorA(props),
                    ProjectileTentacleContract.ColorB(props),
                    Rand.Value);
            }

            int index = flightTicks / tickPerTentacle;
            if (index < 0)
            {
                index = 0;
            }

            ProjectileTentacleContract.Index(projectile) = index;

            List<Vector3> tentacles = ProjectileTentacleContract.Tentacles(projectile);
            if (tentacles != null && index < tentacles.Count)
            {
                float? angle = ProjectileTentacleContract.Angle(projectile);
                FleckDef? tentacleFleck = ProjectileTentacleContract.TentacleFleck(props);
                if (index > 0 && angle.HasValue && tentacleFleck != null)
                {
                    FleckCreationData data = FleckMaker.GetDataStatic(
                        origin + tentacles[index - 1],
                        projectile.MapHeld,
                        tentacleFleck,
                        1f);
                    data.rotation = angle.Value;
                    data.instanceColor = ProjectileTentacleContract.EmissionColor(projectile);
                    projectile.MapHeld.flecks.CreateFleck(data);
                }

                FleckDef? headFleck = ProjectileTentacleContract.HeadFleck(props);
                if (headFleck != null)
                {
                    Vector3 previous = tentacles[Mathf.Max(0, index - 1)];
                    Vector3 next = tentacles[Mathf.Min(tentacles.Count - 1, index + 1)];
                    float newAngle = Vector3Utility.ToAngleFlat(previous - next) - 90f;
                    ProjectileTentacleContract.Angle(projectile) = newAngle;

                    FleckCreationData head = FleckMaker.GetDataStatic(
                        origin + tentacles[index],
                        projectile.MapHeld,
                        headFleck,
                        1f);
                    head.rotation = newAngle;
                    head.instanceColor = ProjectileTentacleContract.EmissionColor(projectile);
                    projectile.MapHeld.flecks.CreateFleck(head);
                }

                EffecterDef? effecter = ProjectileTentacleContract.Effecter(props);
                if (effecter != null)
                {
                    effecter.Spawn(projectile, projectile.Map, tentacles[index]);
                }
            }
        }

        if (ProjectileTentacleContract.Landed(projectile))
        {
            HitEffect(projectile);
            return;
        }

        ProjectileTentacleContract.TicksToImpact(projectile)--;
        if (ProjectileTentacleContract.TicksToImpact(projectile) <= 0)
        {
            HitEffect(projectile);

            IntVec3 destinationCell = new(destination);
            if (GenGrid.InBounds(destinationCell, projectile.Map))
            {
                projectile.Position = destinationCell;
            }

            InvokeImpact(projectile);
        }
    }

    internal static void HitEffect(Projectile projectile)
    {
        List<Vector3> tentacles = ProjectileTentacleContract.Tentacles(projectile);
        if (tentacles == null || tentacles.Count == 0)
        {
            // The upstream clamp would turn this into index = -1 and then index the empty list.
            return;
        }

        int index = ProjectileTentacleContract.Index(projectile);
        if (index >= tentacles.Count)
        {
            index = tentacles.Count - 1;
        }

        if (index < 0)
        {
            index = 0;
        }

        ProjectileTentacleContract.Index(projectile) = index;

        object props = projectile.def.projectile;
        float? angle = ProjectileTentacleContract.Angle(projectile);
        FleckDef? hitFleck = ProjectileTentacleContract.HitFleck(props);
        if (angle.HasValue && hitFleck != null)
        {
            FleckCreationData data = FleckMaker.GetDataStatic(
                ProjectileTentacleContract.Origin(projectile) + tentacles[Mathf.Min(index, tentacles.Count - 1)],
                projectile.MapHeld,
                hitFleck,
                1f);
            data.rotation = angle.Value;
            projectile.MapHeld.flecks.CreateFleck(data);

            EffecterDef? effecter = ProjectileTentacleContract.Effecter(props);
            if (effecter != null)
            {
                effecter.Spawn(projectile, projectile.Map, tentacles[index]);
            }
        }

        EffecterDef? hitEffecter = ProjectileTentacleContract.HitEffecter(props);
        if (hitEffecter != null)
        {
            hitEffecter.Spawn(projectile, projectile.Map, tentacles[index]);
        }
    }

    private static void InvokeImpact(Projectile projectile)
    {
        try
        {
            ProjectileTentacleContract.ImpactMethod.Invoke(
                projectile,
                new object?[] { projectile.usedTarget.Thing, false });
        }
        catch (TargetInvocationException exception) when (exception.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
        }
    }

    // Driver-only entry points; the public patch path is Prefix above.
    internal static void TickForTest(Projectile projectile) => Tick(projectile);

    internal static void HitEffectForTest(Projectile projectile) => HitEffect(projectile);
}
