using System;
using System.Reflection;
using Verse;

internal static class MenuCases
{
    internal static void Run(Assembly asel, GameComponent memory, Pawn pawn, ThingComp storage, ThingWithComps stored, Action<bool, string> check)
    {
        var effectDefs = asel.GetType("ASEL.MNEffecterDefOf", throwOnError: true)!;
        foreach (var name in new[] { "Effecter_MNCodexBlink", "MNWeaponSwap" })
            effectDefs.GetField(name, BindingFlags.Static | BindingFlags.Public)!.SetValue(null, new EffecterDef { children = new() });

        // Invoke the genuine action that ASEL attaches to a FloatMenuOption,
        // without opening a Window or requiring a running renderer.
        var ability = asel.GetType("ASEL.CompAbilityEffect_WeaponCodex", throwOnError: true)!;
        var parentType = ability.GetNestedType("<>c__DisplayClass4_0", BindingFlags.NonPublic)!;
        var actionType = ability.GetNestedType("<>c__DisplayClass4_2", BindingFlags.NonPublic)!;
        var parent = Activator.CreateInstance(parentType, nonPublic: true)!;
        var action = Activator.CreateInstance(actionType, nonPublic: true)!;
        parentType.GetField("wearer")!.SetValue(parent, pawn);
        parentType.GetField("codex")!.SetValue(parent, storage);
        actionType.GetField("twc")!.SetValue(action, stored);
        actionType.GetField("CS$<>8__locals2")!.SetValue(action, parent);
        actionType.GetMethod("<Apply>b__4", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(action, null);

        var preferred = memory.GetType().GetMethod("Preferred", BindingFlags.Instance | BindingFlags.NonPublic)!;
        check(pawn.equipment.Primary == stored && ReferenceEquals(preferred.Invoke(memory, new object[] { pawn, stored }), storage.parent),
            "real ASEL skill menu callback equips the weapon and records its A2 origin without altering the menu");
    }
}
