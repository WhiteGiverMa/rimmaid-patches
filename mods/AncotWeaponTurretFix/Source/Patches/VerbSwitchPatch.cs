using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace WhiteGiver.AncotWeaponTurretFix.Patches;

/// <summary>
/// P1: AncotLibrary.CompRangeWeaponVerbSwitch.Notify_VerbSwitch(bool) casts
/// parent.ParentHolder to Pawn_EquipmentTracker and then dereferences <c>val.pawn</c> without a
/// null check. A weapon mounted in a weapon station has ParentHolder == null (the station keeps
/// it as a plain Thing field), so the cast yields null and the switch throws.
///
/// Pawn equipment keeps the upstream method (it is safe there). For every other holder the
/// switch is replicated exactly, minus the pawn job StopAll, with the turret
/// castCompleteCallback preserved across both Verb.Reset() calls.
/// </summary>
internal static class VerbSwitchPatch
{
    internal static bool Prefix(ThingComp __instance, bool switchToSecond)
    {
        ThingWithComps? parent = __instance.parent;
        if (parent == null)
        {
            return true;
        }

        // Normal pawn gear: Pawn_EquipmentTracker is non-null, upstream cannot throw here.
        if (parent.ParentHolder is Pawn_EquipmentTracker)
        {
            return true;
        }

        CompEquippable? equippable = parent.TryGetComp<CompEquippable>();
        Verb? verb = equippable?.PrimaryVerb;
        FieldInfo? switchedField = AncotReflection.SwitchedField;
        if (verb == null || switchedField == null)
        {
            // Nothing to switch: fail closed instead of running the upstream null dereference.
            return false;
        }

        if (switchedField.GetValue(__instance) is not bool switched || switched == switchToSecond)
        {
            return false;
        }

        VerbProperties? targetProps = ResolveTargetProps(__instance, parent, switchToSecond);
        if (targetProps == null)
        {
            return false;
        }

        Action? savedCallback = verb.castCompleteCallback;
        verb.Reset();
        switchedField.SetValue(__instance, switchToSecond);
        verb.verbProps = targetProps;

        try
        {
            AncotReflection.VerbSwitchRefreshMethod?.Invoke(__instance, null);
        }
        finally
        {
            // EquipmentUtility.VerbRefresh resets the primary verb again; keep the turret callback.
            if (savedCallback != null && verb.castCompleteCallback == null)
            {
                verb.castCompleteCallback = savedCallback;
            }
        }

        return false;
    }

    private static VerbProperties? ResolveTargetProps(ThingComp instance, ThingWithComps parent, bool switchToSecond)
    {
        if (switchToSecond)
        {
            object? props = instance.props;
            if (AncotReflection.VerbSwitchPropsType?.IsInstanceOfType(props) != true)
            {
                return null;
            }

            return AncotReflection.SecondVerbPropsField?.GetValue(props) as VerbProperties;
        }

        List<VerbProperties>? defVerbs = parent.def?.Verbs;
        return defVerbs != null && defVerbs.Count > 0 ? defVerbs[0] : null;
    }
}
