using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace WhiteGiver.Monolyn.PerfFix;

/// <summary>
/// Fail-closed reflection handles for the audited ASEL build. Nothing here is resolved with a
/// hard cast at patch time; a missing type or member only disables the module that asked for it.
/// </summary>
internal static class MonolynReflection
{
    internal static Type? CrucibleType;
    internal static Type? LanternStorageType;
    internal static Type? LightChargeType;
    internal static Type? UtilityType;
    internal static Type? FormatorType;
    internal static Type? OverseerType;
    internal static Type? AlertType;
    internal static Type? BaptismalFontType;
    internal static Type? HarmonyPatchesType;
    internal static Type? KinGeneType;
    internal static Type? ComponentType;
    internal static Type? DistributorType;
    internal static Type? LightBuilderType;
    internal static Type? LightDamageType;
    internal static Type? RecipeType;

    internal static Type? MiscDefOfType;
    internal static Type? GeneDefOfType;

    internal static void ResolveAll()
    {
        CrucibleType = ResolveType("ASEL.Building_Crucible");
        LanternStorageType = ResolveType("ASEL.CompLightStorageLantern");
        LightChargeType = ResolveType("ASEL.CompLightCharge");
        UtilityType = ResolveType("ASEL.MonolynUtility");
        FormatorType = ResolveType("ASEL.Building_ConstructFormator");
        OverseerType = ResolveType("ASEL.CompFormatorOverseer");
        AlertType = ResolveType("ASEL.Alert_insufficientLight");
        BaptismalFontType = ResolveType("ASEL.Building_BaptismalFont");
        HarmonyPatchesType = ResolveType("ASEL.HarmonyPatches");
        KinGeneType = ResolveType("ASEL.Gene_UnitaryCohesion");
        ComponentType = ResolveType("ASEL.ASELComponent");
        DistributorType = ResolveType("ASEL.CompLightDistributor");
        LightBuilderType = ResolveType("ASEL.CompLightBuilder");
        LightDamageType = ResolveType("ASEL.HediffComp_LightDamage");
        RecipeType = ResolveType("ASEL.MonolynRecipeDef");
        MiscDefOfType = ResolveType("ASEL.MNMiscDefOf");
        GeneDefOfType = ResolveType("ASEL.MNGeneDefOf");
    }

    internal static Type? ResolveType(string fullName)
    {
        try
        {
            return AccessTools.TypeByName(fullName);
        }
        catch (Exception exception)
        {
            MonolynPerfFix.Warn("could not resolve type " + fullName + ": " + exception.Message);
            return null;
        }
    }

    /// <summary>Resolves an exact-shape method; returns null and warns on any drift.</summary>
    internal static MethodInfo? Method(Type? owner, string name, Type[] parameters, bool isStatic, Type? returnType, string label)
    {
        if (owner == null)
        {
            MonolynPerfFix.Warn(label + " skipped: declaring type not found.");
            return null;
        }

        MethodInfo? method;
        try
        {
            method = AccessTools.Method(owner, name, parameters);
        }
        catch (Exception exception)
        {
            MonolynPerfFix.Warn(label + " skipped: " + exception.Message);
            return null;
        }

        if (method == null)
        {
            MonolynPerfFix.Warn(label + " skipped: method not found.");
            return null;
        }

        if (method.DeclaringType != owner)
        {
            MonolynPerfFix.Warn(label + " skipped: method moved to " + method.DeclaringType + ".");
            return null;
        }

        if (method.IsStatic != isStatic)
        {
            MonolynPerfFix.Warn(label + " skipped: static shape changed.");
            return null;
        }

        if (returnType != null && method.ReturnType != returnType)
        {
            MonolynPerfFix.Warn(label + " skipped: return type changed to " + method.ReturnType + ".");
            return null;
        }

        return method;
    }

    internal static PropertyInfo? PropertyGetter(Type? owner, string name, Type? returnType, string label)
    {
        if (owner == null)
        {
            MonolynPerfFix.Warn(label + " skipped: declaring type not found.");
            return null;
        }

        PropertyInfo? property;
        try
        {
            property = AccessTools.DeclaredProperty(owner, name);
        }
        catch (Exception exception)
        {
            MonolynPerfFix.Warn(label + " skipped: " + exception.Message);
            return null;
        }

        if (property?.GetGetMethod(true) == null)
        {
            MonolynPerfFix.Warn(label + " skipped: property getter not found.");
            return null;
        }

        if (returnType != null && property.PropertyType != returnType)
        {
            MonolynPerfFix.Warn(label + " skipped: property type changed to " + property.PropertyType + ".");
            return null;
        }

        return property;
    }

    internal static FieldInfo? Field(Type? owner, string name, Type? fieldType, bool? isStatic, string label)
    {
        if (owner == null)
        {
            MonolynPerfFix.Warn(label + " skipped: declaring type not found.");
            return null;
        }

        FieldInfo? field;
        try
        {
            field = AccessTools.Field(owner, name);
        }
        catch (Exception exception)
        {
            MonolynPerfFix.Warn(label + " skipped: " + exception.Message);
            return null;
        }

        if (field == null)
        {
            MonolynPerfFix.Warn(label + " skipped: field not found.");
            return null;
        }

        if (fieldType != null && field.FieldType != fieldType)
        {
            MonolynPerfFix.Warn(label + " skipped: field type changed to " + field.FieldType + ".");
            return null;
        }

        if (isStatic.HasValue && field.IsStatic != isStatic.Value)
        {
            MonolynPerfFix.Warn(label + " skipped: field static shape changed.");
            return null;
        }

        return field;
    }
}
