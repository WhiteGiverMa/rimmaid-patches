using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace WhiteGiver.PocketSandWeaponCodexCompat;

internal sealed class UpstreamContract
{
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic;
    internal readonly MethodInfo Enumerate, Find, EquipOrder, DropOrder, EquipAction, DropAction;
    internal readonly FieldInfo FromFloor, IsEquipment;
    private readonly Type storageType, propertiesType;
    private readonly FieldInfo weapons, capacity;
    private readonly PropertyInfo props;

    internal static UpstreamContract Bind(Assembly pocket, Assembly asel) => new(pocket, asel);

    private UpstreamContract(Assembly pocket, Assembly asel)
    {
        var extensions = RequireType(pocket, "PocketSand.PawnExtensions");
        Enumerate = Method(extensions, "EnumerateWeapons", true, typeof(IEnumerable<ThingWithComps>), typeof(Pawn), typeof(bool));
        Find = Method(extensions, "TryFindInInventory", true, typeof(bool), typeof(Pawn), typeof(ThingDef), typeof(bool), typeof(ThingWithComps).MakeByRefType());
        if (!Find.GetParameters()[3].IsOut) throw new MissingMethodException("TryFindInInventory lacks its out weapon parameter.");
        EquipOrder = Method(extensions, "EquipFromInventory", true, typeof(void), typeof(Pawn), typeof(ThingWithComps));
        DropOrder = Method(extensions, "DropFromInventory", true, typeof(void), typeof(Pawn), typeof(ThingWithComps));

        var equip = RequireType(pocket, "PocketSand.JobDriver_Equip", typeof(JobDriver));
        var drop = RequireType(pocket, "PocketSand.JobDriver_DropEquipment", typeof(JobDriver));
        FromFloor = Field(equip, "fromFloor", typeof(bool));
        IsEquipment = Field(drop, "isEquipment", typeof(bool));
        EquipAction = FinalAction(equip, "<MakeNewToils>b__11_2");
        DropAction = FinalAction(drop, "<MakeNewToils>b__7_0");

        storageType = RequireType(asel, "ASEL.CompWeaponCodexStorage", typeof(ThingComp));
        propertiesType = RequireType(asel, "ASEL.CompProperties_WeaponCodexStorage", typeof(CompProperties));
        weapons = Field(storageType, "weapons", typeof(List<Thing>));
        props = storageType.GetProperty("Props", Declared | BindingFlags.Instance)
            ?? throw new MissingMemberException(storageType.FullName, "Props");
        if (props.PropertyType != propertiesType || props.GetMethod == null || props.GetIndexParameters().Length != 0)
            throw new MissingMemberException(storageType.FullName, "Props: " + propertiesType.Name);
        capacity = Field(propertiesType, "storage", typeof(int));
    }

    internal IEnumerable<Codex> WornCodices(Pawn pawn)
    {
        if (pawn.apparel?.WornApparel is not { } apparel) yield break;
        foreach (var item in apparel)
        {
            if (item == null || item.Destroyed || item.Discarded) continue;
            foreach (var comp in item.AllComps)
            {
                if (!storageType.IsInstanceOfType(comp) || comp.parent != item
                    || !propertiesType.IsInstanceOfType(comp.props)
                    || weapons.GetValue(comp) is not List<Thing> list
                    || props.GetValue(comp) is not { } typedProps) continue;
                yield return new Codex(comp, item, list, (int)capacity.GetValue(typedProps)!);
            }
        }
    }

    internal MenuContract BindMenu(Assembly asel)
    {
        // Optional and deliberately isolated from the core contract. We only observe
        // the retail closure that stashes/drops the old item and equips the selected one.
        var ability = RequireType(asel, "ASEL.CompAbilityEffect_WeaponCodex", typeof(CompAbilityEffect));
        var apply = Method(ability, "Apply", false, typeof(void), typeof(LocalTargetInfo), typeof(LocalTargetInfo));
        var root = ability.GetNestedType("<>c__DisplayClass4_0", BindingFlags.NonPublic)
            ?? throw new MissingMemberException(ability.FullName, "codex menu parent closure");
        var child = ability.GetNestedType("<>c__DisplayClass4_2", BindingFlags.NonPublic)
            ?? throw new MissingMemberException(ability.FullName, "codex menu weapon closure");
        var action = Method(child, "<Apply>b__4", false, typeof(void));
        if (!PatchProcessor.GetOriginalInstructions(apply).Any(i => i.opcode == OpCodes.Ldftn && i.OperandIs(action))
            || !PatchProcessor.GetOriginalInstructions(action).Any(i => i.Calls(AccessTools.Method(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.AddEquipment)))))
            throw new MissingMethodException("ASEL codex Apply no longer wires the expected equip callback.");
        return new MenuContract(action, Field(child, "CS$<>8__locals2", root), Field(root, "wearer", typeof(Pawn)),
            Field(root, "codex", storageType), Field(child, "twc", typeof(ThingWithComps)));
    }

    private static MethodInfo FinalAction(Type driver, string callback)
    {
        var make = Method(driver, "MakeNewToils", false, typeof(IEnumerable<Toil>));
        var action = Method(driver, callback, false, typeof(void));
        var moveNext = AccessTools.EnumeratorMoveNext(make) ?? throw new MissingMethodException(driver.FullName, "MakeNewToils.MoveNext");
        var lastDelegate = PatchProcessor.GetOriginalInstructions(moveNext).LastOrDefault(i => i.opcode == OpCodes.Ldftn);
        if (lastDelegate == null || !lastDelegate.OperandIs(action))
            throw new MissingMethodException(driver.FullName, "final MakeNewToils delegate: " + callback);
        var original = PatchProcessor.GetOriginalInstructions(action);
        var end = AccessTools.Method(typeof(JobDriver), nameof(JobDriver.EndJobWith));
        var equipment = driver.Name == "JobDriver_Equip"
            ? AccessTools.Method(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.AddEquipment))
            : AccessTools.Method(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.TryDropEquipment));
        if (!original.Any(i => i.Calls(end)) || !original.Any(i => i.Calls(equipment)))
            throw new MissingMethodException(driver.FullName, "expected equipment and termination calls in " + callback);
        return action;
    }

    private static Type RequireType(Assembly asm, string name, Type? expectedBase = null)
    {
        Type? result = asm.GetType(name, throwOnError: false);
        if (result == null || (expectedBase != null && !expectedBase.IsAssignableFrom(result)))
            throw new TypeLoadException($"Expected {name} in {asm.GetName().Name}.");
        return result;
    }

    private static MethodInfo Method(Type type, string name, bool isStatic, Type returns, params Type[] parameters)
    {
        var result = type.GetMethod(name, Declared | (isStatic ? BindingFlags.Static : BindingFlags.Instance), null, parameters, null);
        if (result == null || result.ReturnType != returns) throw new MissingMethodException(type.FullName, name);
        return result;
    }

    private static FieldInfo Field(Type type, string name, Type valueType)
    {
        var result = type.GetField(name, Declared | BindingFlags.Instance);
        if (result == null || result.FieldType != valueType) throw new MissingFieldException(type.FullName, name);
        return result;
    }
}

internal sealed class Codex(ThingComp comp, Apparel apparel, List<Thing> weapons, int capacity)
{
    internal ThingComp Comp { get; } = comp;
    internal Apparel Apparel { get; } = apparel;
    internal List<Thing> Weapons { get; } = weapons;
    internal bool CanStore(ThingWithComps weapon) => Weapons.Count < capacity && !Weapons.Contains(weapon)
        && weapon.def.weaponTags?.Contains("Dogma") != true;
}

internal sealed class MenuContract(MethodInfo action, FieldInfo closure, FieldInfo wearer, FieldInfo source, FieldInfo weapon)
{
    internal MethodInfo Action { get; } = action;
    internal (Pawn?, ThingComp?, ThingWithComps?) Read(object instance)
    {
        object? parent = closure.GetValue(instance);
        return parent == null ? default : ((Pawn?)wearer.GetValue(parent), (ThingComp?)source.GetValue(parent), (ThingWithComps?)weapon.GetValue(instance));
    }
}
