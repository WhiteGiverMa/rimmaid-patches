using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using RimWorld;
using Verse;

internal static class PersistenceCases
{
    // The fixture factory creates independent holders so cross references cannot
    // accidentally resolve to the objects from the saving side of the test.
    internal static void Run(string scratch, Game game, Type memoryType,
        Func<(Pawn Pawn, ThingWithComps Weapon, Apparel Source)> makeEquipped,
        Action<bool, string> check)
    {
        var original = makeEquipped();
        var leftHand = makeEquipped();
        var destroyed = makeEquipped();
        var loaded = makeEquipped();
        loaded.Pawn.thingIDNumber = original.Pawn.thingIDNumber;
        loaded.Weapon.thingIDNumber = original.Weapon.thingIDNumber;
        loaded.Source.thingIDNumber = original.Source.thingIDNumber;

        var remember = memoryType.GetMethod("Remember", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var preferred = memoryType.GetMethod("Preferred", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var savedMemory = (GameComponent)Activator.CreateInstance(memoryType, game)!;
        foreach (var item in new[] { original, leftHand, destroyed })
            remember.Invoke(savedMemory, new object[] { item.Pawn, item.Weapon, item.Source });
        object? Get(GameComponent memory, (Pawn Pawn, ThingWithComps Weapon, Apparel Source) item) =>
            preferred.Invoke(memory, new object[] { item.Pawn, item.Weapon });
        if (Get(savedMemory, original) != original.Source || Get(savedMemory, leftHand) != leftHand.Source
            || Get(savedMemory, destroyed) != destroyed.Source)
            throw new InvalidOperationException("Scribe test setup failed to create three valid associations.");

        // Deliberately skip notifications on these two test cases to make the
        // save-time prune work even when a third-party mod bypasses the hooks.
        leftHand.Pawn.equipment.AllEquipmentListForReading.Remove(leftHand.Weapon);
        typeof(Thing).GetField("mapIndexOrState", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(destroyed.Weapon, (sbyte)-2);

        var file = Path.Combine(scratch, "return-memory.fixture.xml");
        Scribe.saver.InitSaving(file, "fixture");
        foreach (Thing t in new Thing[] { original.Pawn, original.Weapon, original.Source })
            Scribe.saver.loadIDsErrorsChecker.RegisterDeepSaved(t, "holder-fixture");
        Scribe_Deep.Look(ref savedMemory, "memory", game);
        Scribe.saver.FinalizeSaving();

        var rows = XDocument.Load(file).Descendants("weaponCodexReturnOrigins").Single().Elements().ToArray();
        check(rows.Length == 1 && (string?)rows[0].Element("weapon") == original.Weapon.GetUniqueLoadID(),
            "Scribe save prunes destroyed and unequipped origins without writing dirty references");

        GameComponent loadedMemory = null!;
        Scribe.loader.InitLoading(file);
        // Register canonical instances at the same boundary used by Scribe_Deep
        // when loading map pawns and their real equipment and apparel holders.
        var refs = Scribe.loader.crossRefs;
        var loadedObjects = (LoadedObjectDirectory)typeof(CrossRefHandler)
            .GetField("loadedObjectDirectory", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(refs)!;
        foreach (Thing t in new Thing[] { loaded.Pawn, loaded.Weapon, loaded.Source }) loadedObjects.RegisterLoaded(t);
        // The objects were initialized by the in-memory fixture, not deep-loaded
        // XML; don't replay their unrelated cross-ref ExposeData calls.
        // Register just this mod as loaded for Scribe's real XML-to-type lookup.
        var pack = (ModContentPack)RuntimeHelpers.GetUninitializedObject(typeof(ModContentPack));
        pack.assemblies = new ModAssemblyHandler(pack);
        pack.assemblies.loadedAssemblies.Add(memoryType.Assembly);
        LoadedModManager.RunningModsListForReading.Add(pack);
        try
        {
            Scribe_Deep.Look(ref loadedMemory, "memory", game);
            Scribe.loader.FinalizeLoading();
        }
        finally
        {
            LoadedModManager.RunningModsListForReading.Remove(pack);
            GenTypes.ClearCache();
        }
        if (loadedMemory == null) throw new InvalidOperationException("Scribe did not restore the sidecar game component.");
        loadedMemory.LoadedGame();
        check(!ReferenceEquals(loaded.Weapon, original.Weapon) && !ReferenceEquals(loaded.Source, original.Source)
            && ReferenceEquals(Get(loadedMemory, loaded), loaded.Source) && Get(loadedMemory, original) == null,
            "real Scribe resolves the origin to the newly loaded pawn, weapon and apparel instances");
    }
}
