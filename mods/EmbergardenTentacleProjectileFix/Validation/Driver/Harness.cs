using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

internal static class Harness
{
    internal static Assembly Embergarden = null!;
    internal static Type TentacleType = null!;
    internal static Type PropsType = null!;
    internal static ThingDef Def = null!;
    internal static ProjectileProperties Props = null!;

    private static MethodInfo tickMethod = null!;
    private static MethodInfo hitEffectMethod = null!;

    internal static void Bind(Assembly embergarden)
    {
        Embergarden = embergarden;
        TentacleType = RequireType(embergarden, "Embergarden.Projectile_Tentacle");
        PropsType = RequireType(embergarden, "Embergarden.ProjectileProperties_Tentacle");

        Props = (ProjectileProperties)Activator.CreateInstance(PropsType)!;
        Props.speed = 65f;
        Set(PropsType, "tickPerTentacle", Props, 2);
        Set(PropsType, "colorA", Props, Color.white);
        Set(PropsType, "colorB", Props, Color.white);
        Set(PropsType, "effecterDef", Props, null);
        Set(PropsType, "hitEffecterDef", Props, null);
        Set(PropsType, "tentacleFleck", Props, null);
        Set(PropsType, "tentacleHeadFleck", Props, null);
        Set(PropsType, "tentacleHitFleck", Props, null);

        Def = new ThingDef
        {
            defName = "QA_TentacleProjectile",
            projectile = Props,
        };

        tickMethod = TentacleType.GetMethod("Tick", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(TentacleType.FullName, "Tick");
        hitEffectMethod = TentacleType.GetMethod("HitEffect", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(TentacleType.FullName, "HitEffect");
    }

    internal static Projectile Create(
        int tentacleCount,
        int index,
        float? angle,
        int lifetime,
        int ticksToImpact,
        Vector3 origin,
        Vector3 destination)
    {
        object raw = RuntimeHelpers.GetUninitializedObject(TentacleType);
        Projectile projectile = (Projectile)raw;
        projectile.def = Def;

        Set(typeof(Thing), "mapIndexOrState", raw, (sbyte)-1);
        Set(typeof(Projectile), "origin", raw, origin);
        Set(typeof(Projectile), "destination", raw, destination);
        Set(typeof(Projectile), "lifetime", raw, lifetime);
        Set(typeof(Projectile), "ticksToImpact", raw, ticksToImpact);
        Set(typeof(Projectile), "landed", raw, false);

        List<Vector3> tentacles = new(tentacleCount);
        for (int i = 0; i < tentacleCount; i++)
        {
            tentacles.Add(new Vector3(i, 0f, 0f));
        }

        Set(TentacleType, "tentacles", raw, tentacles);
        Set(TentacleType, "index", raw, index);
        Set(TentacleType, "angle", raw, angle);
        Set(TentacleType, "EmissionColor", raw, (Color?)Color.white);
        return projectile;
    }

    internal static void ConfigureProps(
        int tickPerTentacle = 2,
        EffecterDef? effecterDef = null,
        EffecterDef? hitEffecterDef = null,
        FleckDef? tentacleFleck = null,
        FleckDef? tentacleHeadFleck = null,
        FleckDef? tentacleHitFleck = null)
    {
        Set(PropsType, "tickPerTentacle", Props, tickPerTentacle);
        Set(PropsType, "effecterDef", Props, effecterDef);
        Set(PropsType, "hitEffecterDef", Props, hitEffecterDef);
        Set(PropsType, "tentacleFleck", Props, tentacleFleck);
        Set(PropsType, "tentacleHeadFleck", Props, tentacleHeadFleck);
        Set(PropsType, "tentacleHitFleck", Props, tentacleHitFleck);
    }

    internal static Exception? InvokeTick(Projectile projectile)
    {
        return Invoke(tickMethod, projectile);
    }

    internal static Exception? InvokeHitEffect(Projectile projectile)
    {
        return Invoke(hitEffectMethod, projectile);
    }

    internal static int Index(Projectile projectile) => (int)Get(TentacleType, "index", projectile)!;

    internal static int TicksToImpact(Projectile projectile) => (int)Get(typeof(Projectile), "ticksToImpact", projectile)!;

    internal static int Lifetime(Projectile projectile) => (int)Get(typeof(Projectile), "lifetime", projectile)!;

    internal static int TentacleCount(Projectile projectile) =>
        ((List<Vector3>)Get(TentacleType, "tentacles", projectile)!).Count;

    internal static float? Angle(Projectile projectile) => (float?)Get(TentacleType, "angle", projectile);

    private static Exception? Invoke(MethodInfo method, object instance)
    {
        try
        {
            method.Invoke(instance, null);
            return null;
        }
        catch (TargetInvocationException exception)
        {
            return exception.InnerException ?? exception;
        }
    }

    private static Type RequireType(Assembly assembly, string name)
    {
        return assembly.GetType(name, throwOnError: false)
            ?? throw new InvalidOperationException("Missing type " + name + " in " + assembly.GetName().Name);
    }

    private static void Set(Type owner, string name, object instance, object? value)
    {
        FieldInfo field = owner.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(owner.FullName, name);
        field.SetValue(instance, value);
    }

    private static object? Get(Type owner, string name, object instance)
    {
        FieldInfo field = owner.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(owner.FullName, name);
        return field.GetValue(instance);
    }
}
