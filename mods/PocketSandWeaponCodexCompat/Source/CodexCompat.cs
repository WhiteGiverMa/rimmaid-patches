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

[StaticConstructorOnStartup]
internal static class Startup
{
    static Startup() => CodexCompat.Install();
}

public static class CodexCompat
{
    public const string HarmonyId = "whitegiver.pocketsand.weaponcodexcompat";
    private const string MenuId = HarmonyId + ".aselmenu";
    private const string LogPrefix = "[Pocket Sand Weapon Codex Compat]";
    private static UpstreamContract? upstream;
    private static MenuContract? menu;
    private static bool attempted;
    // PS_Equip does not use Job.count. A negative sentinel survives Scribe when
    // A's destroyed/missing reference would otherwise load as an unarmed order.
    internal const int StoredTargetMarker = -771743;

    public static bool Install()
    {
        if (attempted) return upstream != null;
        attempted = true;
        var harmony = new Harmony(HarmonyId);
        Assembly asel;
        try
        {
            var pocket = FindAssembly("PocketSand");
            asel = FindAssembly("ASEL");
            var contract = UpstreamContract.Bind(pocket, asel);
            harmony.Patch(contract.Enumerate, prefix: Hook(nameof(Enumerate)));
            harmony.Patch(contract.Find, prefix: Hook(nameof(Find)));
            harmony.Patch(contract.EquipOrder, prefix: Hook(nameof(GuardOrder)), transpiler: Hook(nameof(AllowCodexOperand)));
            harmony.Patch(contract.DropOrder, prefix: Hook(nameof(GuardOrder)));
            harmony.Patch(contract.EquipAction, prefix: Hook(nameof(Equip)));
            harmony.Patch(contract.DropAction, prefix: Hook(nameof(Drop)));
            harmony.Patch(AccessTools.Method(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.Notify_EquipmentRemoved), new[] { typeof(ThingWithComps) })
                ?? throw new MissingMethodException("Pawn_EquipmentTracker.Notify_EquipmentRemoved"), postfix: Hook(nameof(EquipmentRemoved)));
            harmony.Patch(AccessTools.Method(typeof(Pawn_ApparelTracker), nameof(Pawn_ApparelTracker.Notify_ApparelRemoved), new[] { typeof(Apparel) })
                ?? throw new MissingMethodException("Pawn_ApparelTracker.Notify_ApparelRemoved"), postfix: Hook(nameof(ApparelRemoved)));
            upstream = contract;
        }
        catch (Exception ex)
        {
            string reason = ex.GetBaseException().Message;
            try { harmony.UnpatchAll(HarmonyId); }
            catch (Exception rollback) { reason += "; Harmony rollback failed: " + rollback.GetBaseException().Message; }
            Log.Warning($"{LogPrefix} Disabled; upstream contract or Harmony binding failed: {reason}");
            return false;
        }

        try
        {
            var contract = upstream.BindMenu(asel);
            new Harmony(MenuId).Patch(contract.Action, prefix: Hook(nameof(BeforeMenuEquip)), postfix: Hook(nameof(AfterMenuEquip)));
            menu = contract;
        }
        catch (Exception ex)
        {
            // An incompletely installed observer remains inert while menu is null.
            Log.Warning($"{LogPrefix} Only the optional ASEL menu origin tracking is disabled: {ex.GetBaseException().Message}");
        }
        return true;
    }

    private static Assembly FindAssembly(string name) => AppDomain.CurrentDomain.GetAssemblies()
        .SingleOrDefault(a => a.GetName().Name == name) ?? throw new TypeLoadException($"{name}.dll is not loaded.");

    private static HarmonyMethod Hook(string name) => new(typeof(CodexCompat), name);

    internal static bool CanUse(Pawn? pawn) => pawn is { Destroyed: false, Discarded: false, health: not null, Dead: false }
        && pawn.def?.race?.Humanlike == true && pawn.equipment != null && pawn.inventory?.innerContainer != null;

    internal static bool ValidWeapon(Pawn pawn, ThingWithComps? weapon)
    {
        if (weapon is not { Destroyed: false, Discarded: false, def.IsWeapon: true }) return false;
        var bio = weapon.TryGetComp<CompBiocodable>();
        return bio == null || !bio.Biocoded || bio.CodedPawn == pawn;
    }

    private static IEnumerable<ThingWithComps> Candidates(Pawn pawn)
    {
        var seen = new HashSet<ThingWithComps>(ReferenceEqualityComparer.Instance);
        if (pawn.equipment.Primary is { } primary) seen.Add(primary);
        foreach (Thing thing in pawn.inventory.innerContainer)
            if (thing is ThingWithComps weapon && ValidWeapon(pawn, weapon) && seen.Add(weapon)) yield return weapon;

        // ASEL holds detached Things, not ThingOwners. Don't offer an object that
        // is erroneously still listed but has already moved into the game world.
        var codices = upstream!.WornCodices(pawn).ToArray();
        foreach (var codex in codices)
            foreach (var thing in codex.Weapons)
                if (thing is ThingWithComps weapon && !weapon.Spawned && weapon.holdingOwner == null
                    && ValidWeapon(pawn, weapon) && Locate(pawn, weapon, codices) != null && seen.Add(weapon)) yield return weapon;
    }

    private static bool Enumerate(Pawn __0, bool __1, ref IEnumerable<ThingWithComps> __result)
    {
        if (upstream == null) return true;
        __result = CanUse(__0) ? Ordered(__0, __1) : Array.Empty<ThingWithComps>();
        return false;
    }

    private static IEnumerable<ThingWithComps> Ordered(Pawn pawn, bool includePrimary)
    {
        if (!CanUse(pawn) || upstream == null) yield break;
        if (includePrimary && pawn.equipment.Primary is { Destroyed: false } primary) yield return primary;
        foreach (var weapon in Candidates(pawn).OrderByDescending(w => w.MarketValue)) yield return weapon;
    }

    private static bool Find(Pawn __0, ThingDef __1, bool __2, ref ThingWithComps? __3, ref bool __result)
    {
        if (upstream == null) return true;
        __3 = null;
        if (CanUse(__0))
        {
            __3 = Candidates(__0).Where(w => w.def == __1).OrderByDescending(w => w.MarketValue).FirstOrDefault();
            // Stock group drop checks unheld weapons first even with inclEquipped.
            if (__3 == null && __2 && __0.equipment.Primary is { Destroyed: false } primary && primary.def == __1)
                __3 = primary;
        }
        __result = __3 != null;
        return false;
    }

    private static bool GuardOrder(Pawn __0, ThingWithComps? __1) => upstream == null
        || (CanUse(__0) && __0.jobs != null && (__1 == null || (!__1.Destroyed && !__1.Discarded)));

    private static IEnumerable<CodeInstruction> AllowCodexOperand(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var contains = AccessTools.Method(typeof(ThingOwner), nameof(ThingOwner.Contains), new[] { typeof(Thing) });
        var expected = code.Where(i => i.opcode == OpCodes.Callvirt && i.OperandIs(contains)).ToArray();
        if (expected.Length != 1) throw new InvalidOperationException("EquipFromInventory no longer has one ThingOwner.Contains operand guard.");
        expected[0].opcode = OpCodes.Call;
        expected[0].operand = AccessTools.Method(typeof(CodexCompat), nameof(InventoryOrCodexContains));
        var makeJob = AccessTools.Method(typeof(JobMaker), nameof(JobMaker.MakeJob), new[] { typeof(JobDef), typeof(LocalTargetInfo), typeof(LocalTargetInfo) });
        var orders = code.Where(i => i.Calls(makeJob)).ToArray();
        if (orders.Length != 1) throw new InvalidOperationException("EquipFromInventory no longer creates one two-target equip job.");
        code.Insert(code.IndexOf(orders[0]) + 1, CodeInstruction.Call(typeof(CodexCompat), nameof(MarkStoredTarget)));
        return code;
    }

    private static Job MarkStoredTarget(Job job)
    {
        if (upstream != null && job.targetA.HasThing) job.count = StoredTargetMarker;
        return job;
    }

    private static bool InventoryOrCodexContains(ThingOwner owner, Thing thing) => owner.Contains(thing)
        || (upstream != null && owner.Owner is Pawn_InventoryTracker tracker && tracker.pawn is { } pawn
            && CanUse(pawn) && thing is ThingWithComps weapon && ValidWeapon(pawn, weapon)
            && Locate(pawn, weapon) != null);

    internal static Codex? Locate(Pawn pawn, ThingWithComps weapon, IEnumerable<Codex>? knownCodices = null)
    {
        if (weapon.Destroyed || weapon.Discarded || weapon.Spawned || weapon.holdingOwner != null) return null;
        Codex? found = null;
        foreach (var codex in knownCodices ?? upstream!.WornCodices(pawn))
        {
            int first = codex.Weapons.IndexOf(weapon);
            if (first < 0) continue;
            // Refuse an already ambiguous upstream object; never remove just one
            // of multiple aliases and equip an item still referenced by a list.
            if (found != null || codex.Weapons.LastIndexOf(weapon) != first) return null;
            found = codex;
        }
        return found;
    }

    private static bool Equip(JobDriver __instance)
    {
        if (upstream == null || !CanUse(__instance.pawn)) return true;
        SwapToil.Equip(__instance, upstream, (bool)upstream.FromFloor.GetValue(__instance)!);
        return false;
    }

    private static bool Drop(JobDriver __instance) => upstream == null || !CanUse(__instance.pawn) || SwapToil.Drop(__instance, (bool)upstream.IsEquipment.GetValue(__instance)!);

    private static void EquipmentRemoved(Pawn_EquipmentTracker __instance, ThingWithComps __0)
    {
        if (upstream != null) ReturnMemory.Current?.Forget(__instance.pawn, __0);
    }

    private static void ApparelRemoved(Pawn_ApparelTracker __instance, Apparel __0)
    {
        if (upstream != null) ReturnMemory.Current?.ForgetSource(__instance.pawn, __0);
    }

    private static void BeforeMenuEquip(object __instance, out (Pawn?, ThingWithComps?, Apparel?) __state)
    {
        __state = default;
        if (upstream == null || menu == null) return;
        var (pawn, comp, weapon) = menu.Read(__instance);
        if (pawn != null && CanUse(pawn) && weapon != null && Locate(pawn, weapon) is { } source && comp == source.Comp)
            __state = (pawn, weapon, source.Apparel);
    }

    private static void AfterMenuEquip((Pawn?, ThingWithComps?, Apparel?) __state)
    {
        var (pawn, weapon, source) = __state;
        if (pawn != null && weapon != null && source != null && pawn.equipment.Primary == weapon)
            ReturnMemory.Current?.Remember(pawn, weapon, source);
    }
}
