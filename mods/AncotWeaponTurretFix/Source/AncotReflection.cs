using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace WhiteGiver.AncotWeaponTurretFix;

/// <summary>
/// Cached, fail-closed handles to the Ancot Library members this sidecar needs.
/// The sidecar never references AncotLibrary.dll at compile time: every type and
/// member is resolved by name once, and a missing handle only disables the patch
/// that depends on it instead of breaking mod loading.
/// </summary>
internal static class AncotReflection
{
    internal const string WeaponChargeTypeName = "AncotLibrary.CompWeaponCharge";
    internal const string VerbSwitchTypeName = "AncotLibrary.CompRangeWeaponVerbSwitch";
    internal const string VerbSwitchPropsTypeName = "AncotLibrary.CompProperties_RangeWeaponVerbSwitch";
    internal const string SustainedShootTypeName = "AncotLibrary.CompSustainedShoot";
    internal const string SustainedShootVerbTypeName = "AncotLibrary.Verb_ShootSustained";
    internal const string EquipmentUtilityTypeName = "AncotLibrary.EquipmentUtility";

    internal static Type? WeaponChargeType;
    internal static Type? VerbSwitchType;
    internal static Type? VerbSwitchPropsType;
    internal static Type? SustainedShootType;
    internal static Type? SustainedShootVerbType;

    internal static FieldInfo? SwitchedField;
    internal static FieldInfo? SecondVerbPropsField;
    internal static FieldInfo? BurstShotsLeftField;
    internal static FieldInfo? IsActiveField;
    internal static FieldInfo? IdleTicksField;
    internal static MethodInfo? VerbSwitchRefreshMethod;

    /// <summary>Resolves every optional member. Never throws.</summary>
    internal static void Resolve()
    {
        WeaponChargeType = ResolveType(WeaponChargeTypeName);
        VerbSwitchType = ResolveType(VerbSwitchTypeName);
        VerbSwitchPropsType = ResolveType(VerbSwitchPropsTypeName);
        SustainedShootType = ResolveType(SustainedShootTypeName);
        SustainedShootVerbType = ResolveType(SustainedShootVerbTypeName);

        SwitchedField = TryField(VerbSwitchType, "switched");
        VerbSwitchRefreshMethod = TryMethod(VerbSwitchType, "VerbRefresh", Type.EmptyTypes);
        SecondVerbPropsField = TryField(VerbSwitchPropsType, "verbProps");
        BurstShotsLeftField = TryField(SustainedShootType, "cachedBurstShotsLeft");
        IsActiveField = TryField(SustainedShootType, "isActive");
        IdleTicksField = TryField(SustainedShootType, "idelTicks");
    }

    internal static Type? ResolveType(string fullName)
    {
        try
        {
            return AccessTools.TypeByName(fullName);
        }
        catch (Exception exception)
        {
            Log.Warning(AncotWeaponTurretFix.LogPrefix + " could not resolve type " + fullName + ": " + exception.Message);
            return null;
        }
    }

    private static FieldInfo? TryField(Type? owner, string name)
    {
        if (owner == null)
        {
            return null;
        }

        try
        {
            return AccessTools.Field(owner, name);
        }
        catch (Exception exception)
        {
            Log.Warning(AncotWeaponTurretFix.LogPrefix + " could not resolve field " + owner.FullName + "." + name + ": " + exception.Message);
            return null;
        }
    }

    private static MethodInfo? TryMethod(Type? owner, string name, Type[] parameters)
    {
        if (owner == null)
        {
            return null;
        }

        try
        {
            return AccessTools.Method(owner, name, parameters);
        }
        catch (Exception exception)
        {
            Log.Warning(AncotWeaponTurretFix.LogPrefix + " could not resolve method " + owner.FullName + "." + name + ": " + exception.Message);
            return null;
        }
    }

    /// <summary>Primary verb of a weapon thing, or null when it has no CompEquippable/verb.</summary>
    internal static Verb? WeaponVerb(Thing? weapon) => weapon?.TryGetComp<CompEquippable>()?.PrimaryVerb;

    internal static bool IsSustainedShootVerb(Verb? verb) =>
        verb != null && SustainedShootVerbType != null && SustainedShootVerbType.IsInstanceOfType(verb);

    /// <summary>Mirrors the tail of CompSustainedShoot.VerbReset for the paths we intercept.</summary>
    internal static void ResetSustainedShootFields(ThingComp comp)
    {
        BurstShotsLeftField?.SetValue(comp, 0);
        IsActiveField?.SetValue(comp, false);
        IdleTicksField?.SetValue(comp, 0);
    }
}
