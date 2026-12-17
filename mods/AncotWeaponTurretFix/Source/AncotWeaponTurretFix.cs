using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using WhiteGiver.AncotWeaponTurretFix.Patches;

namespace WhiteGiver.AncotWeaponTurretFix;

/// <summary>
/// Sidecar entry point. Every Harmony target is resolved explicitly and validated against the
/// expected shape; a renamed or moved upstream member only disables its own patch. Nothing here
/// throws into mod loading.
/// </summary>
public static class AncotWeaponTurretFix
{
    public const string HarmonyId = "whitegiver.ancot.weaponturretfix";

    internal const string LogPrefix = "[Ancot Weapon Turret Fix]";

    private static Harmony? harmony;

    public static bool IsApplied => harmony != null;

    public static void Apply()
    {
        if (harmony != null)
        {
            return;
        }

        Harmony instance = new(HarmonyId);
        int targets = 0;
        int installed = 0;

        try
        {
            AncotReflection.Resolve();

            targets++;
            installed += Install(
                instance,
                RequireMethod(AncotReflection.WeaponChargeType, "Notify_AISwitchSecondVerb", Type.EmptyTypes, isStatic: false,
                    "AncotLibrary.CompWeaponCharge.Notify_AISwitchSecondVerb"),
                new HarmonyMethod(typeof(AiSwitchSecondVerbPatch), nameof(AiSwitchSecondVerbPatch.Prefix)),
                null,
                null) ? 1 : 0;

            targets++;
            installed += Install(
                instance,
                RequiresVerbSwitchMembers()
                    ? RequireMethod(AncotReflection.VerbSwitchType, "Notify_VerbSwitch", new[] { typeof(bool) }, isStatic: false,
                        "AncotLibrary.CompRangeWeaponVerbSwitch.Notify_VerbSwitch")
                    : null,
                new HarmonyMethod(typeof(VerbSwitchPatch), nameof(VerbSwitchPatch.Prefix)),
                null,
                null) ? 1 : 0;

            targets++;
            installed += Install(
                instance,
                RequiresSustainedShootMembers()
                    ? RequireMethod(AncotReflection.SustainedShootType, "VerbReset", Type.EmptyTypes, isStatic: false,
                        "AncotLibrary.CompSustainedShoot.VerbReset")
                    : null,
                new HarmonyMethod(typeof(SustainedShootResetPatch), nameof(SustainedShootResetPatch.Prefix)),
                null,
                null) ? 1 : 0;

            targets++;
            installed += Install(
                instance,
                RequireMethod(AncotReflection.WeaponChargeType, "ForceStopBurst", Type.EmptyTypes, isStatic: false,
                    "AncotLibrary.CompWeaponCharge.ForceStopBurst"),
                new HarmonyMethod(typeof(WeaponChargeVerbResetGuard), nameof(WeaponChargeVerbResetGuard.Prefix)),
                null,
                new HarmonyMethod(typeof(WeaponChargeVerbResetGuard), nameof(WeaponChargeVerbResetGuard.Finalizer))) ? 1 : 0;

            targets++;
            installed += Install(
                instance,
                RequireMethod(AncotReflection.WeaponChargeType, "Empty", Type.EmptyTypes, isStatic: false,
                    "AncotLibrary.CompWeaponCharge.Empty"),
                new HarmonyMethod(typeof(WeaponChargeVerbResetGuard), nameof(WeaponChargeVerbResetGuard.Prefix)),
                null,
                new HarmonyMethod(typeof(WeaponChargeVerbResetGuard), nameof(WeaponChargeVerbResetGuard.Finalizer))) ? 1 : 0;

            targets++;
            installed += Install(
                instance,
                RequireEquipmentVerbRefresh(),
                new HarmonyMethod(typeof(EquipmentVerbRefreshGuard), nameof(EquipmentVerbRefreshGuard.Prefix)),
                null,
                new HarmonyMethod(typeof(EquipmentVerbRefreshGuard), nameof(EquipmentVerbRefreshGuard.Finalizer))) ? 1 : 0;

            targets++;
            installed += Install(
                instance,
                RequiresWeaponChargeType()
                    ? RequireMethod(typeof(Building_TurretGun), "Tick", Type.EmptyTypes, isStatic: false,
                        "RimWorld.Building_TurretGun.Tick")
                    : null,
                null,
                new HarmonyMethod(typeof(TurretWeaponChargeTickPatch), nameof(TurretWeaponChargeTickPatch.Postfix)),
                null) ? 1 : 0;
        }
        catch (Exception exception)
        {
            Log.Error(LogPrefix + " aborted while installing patches: " + exception);
        }

        harmony = instance;

        if (installed == 0)
        {
            Log.Warning(LogPrefix + " found none of the " + targets + " expected Ancot Library targets; sidecar is inactive. Ancot Library may be missing or renamed.");
        }
        else
        {
            Log.Message(LogPrefix + " active: " + installed + "/" + targets + " patch targets installed.");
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

    private static bool RequiresWeaponChargeType() => AncotReflection.WeaponChargeType != null;

    private static bool RequiresVerbSwitchMembers()
    {
        if (AncotReflection.VerbSwitchType == null || AncotReflection.VerbSwitchPropsType == null)
        {
            return false;
        }

        if (AncotReflection.SwitchedField == null || AncotReflection.SecondVerbPropsField == null || AncotReflection.VerbSwitchRefreshMethod == null)
        {
            Log.Warning(LogPrefix + " CompRangeWeaponVerbSwitch members changed (switched/verbProps/VerbRefresh); Notify_VerbSwitch guard skipped.");
            return false;
        }

        return true;
    }

    private static bool RequiresSustainedShootMembers()
    {
        if (AncotReflection.SustainedShootType == null || AncotReflection.SustainedShootVerbType == null)
        {
            return false;
        }

        if (AncotReflection.BurstShotsLeftField == null || AncotReflection.IsActiveField == null || AncotReflection.IdleTicksField == null)
        {
            Log.Warning(LogPrefix + " CompSustainedShoot fields changed (cachedBurstShotsLeft/isActive/idelTicks); VerbReset guard skipped.");
            return false;
        }

        return true;
    }

    private static MethodInfo? RequireEquipmentVerbRefresh()
    {
        MethodInfo? method = RequireMethod(AncotReflection.ResolveType(AncotReflection.EquipmentUtilityTypeName), "VerbRefresh",
            new[] { typeof(CompEquippable) }, isStatic: true, "AncotLibrary.EquipmentUtility.VerbRefresh");
        if (method == null)
        {
            return null;
        }

        ParameterInfo parameter = method.GetParameters()[0];
        if (parameter.Name != "comp")
        {
            Log.Warning(LogPrefix + " EquipmentUtility.VerbRefresh parameter renamed to '" + parameter.Name + "'; callback guard skipped.");
            return null;
        }

        return method;
    }

    /// <summary>Resolves a target and rejects any drift from the audited shape.</summary>
    private static MethodInfo? RequireMethod(Type? owner, string name, Type[] parameters, bool isStatic, string label)
    {
        if (owner == null)
        {
            Log.Warning(LogPrefix + " " + label + " skipped: declaring type not found.");
            return null;
        }

        MethodInfo? method;
        try
        {
            method = AccessTools.Method(owner, name, parameters);
        }
        catch (Exception exception)
        {
            Log.Warning(LogPrefix + " " + label + " skipped: " + exception.Message);
            return null;
        }

        if (method == null)
        {
            Log.Warning(LogPrefix + " " + label + " skipped: method not found.");
            return null;
        }

        if (method.DeclaringType != owner)
        {
            Log.Warning(LogPrefix + " " + label + " skipped: method moved to " + method.DeclaringType + ".");
            return null;
        }

        if (method.IsStatic != isStatic)
        {
            Log.Warning(LogPrefix + " " + label + " skipped: static shape changed.");
            return null;
        }

        if (method.ReturnType != typeof(void))
        {
            Log.Warning(LogPrefix + " " + label + " skipped: return type changed to " + method.ReturnType + ".");
            return null;
        }

        return method;
    }

    private static bool Install(Harmony instance, MethodInfo? target, HarmonyMethod? prefix, HarmonyMethod? postfix, HarmonyMethod? finalizer)
    {
        if (target == null)
        {
            return false;
        }

        try
        {
            instance.Patch(target, prefix: prefix, postfix: postfix, finalizer: finalizer);
            return true;
        }
        catch (Exception exception)
        {
            Log.Error(LogPrefix + " failed to patch " + target.FullDescription() + ": " + exception);
            return false;
        }
    }
}

public sealed class AncotWeaponTurretFixMod : Mod
{
    public AncotWeaponTurretFixMod(ModContentPack content) : base(content)
    {
        AncotWeaponTurretFix.Apply();
    }
}
