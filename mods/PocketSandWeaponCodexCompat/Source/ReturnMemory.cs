using System.Collections.Generic;
using RimWorld;
using Verse;

namespace WhiteGiver.PocketSandWeaponCodexCompat;

public sealed class ReturnMemory(Game game) : GameComponent
{
    private readonly Game owner = game;
    private List<Record>? entries = new();

    internal static ReturnMemory? Current => Verse.Current.Game?.GetComponent<ReturnMemory>();

    internal Apparel? Preferred(Pawn pawn, ThingWithComps weapon)
    {
        var record = entries?.Find(e => e?.Weapon == weapon && e.Pawn == pawn);
        if (record?.Valid == true) return record.Source;
        Forget(pawn, weapon);
        return null;
    }

    internal void Remember(Pawn pawn, ThingWithComps weapon, Apparel source)
    {
        Forget(pawn, weapon);
        var record = new Record { Pawn = pawn, Weapon = weapon, Source = source };
        if (record.Valid) (entries ??= new()).Add(record);
    }

    internal void Forget(Pawn pawn, ThingWithComps weapon) => entries?.RemoveAll(e => e?.Weapon == weapon && e.Pawn == pawn);
    internal void ForgetSource(Pawn pawn, Apparel source) => entries?.RemoveAll(e => e?.Source == source && e.Pawn == pawn);

    private void Prune() => entries?.RemoveAll(e => e?.Valid != true);

    public override void GameComponentTick()
    {
        if (owner.tickManager.TicksGame % 2500 == 0) Prune();
    }

    public override void ExposeData()
    {
        if (Scribe.mode == LoadSaveMode.Saving) Prune();
        Scribe_Collections.Look(ref entries, "weaponCodexReturnOrigins", LookMode.Deep);
        if (Scribe.mode == LoadSaveMode.PostLoadInit) entries ??= new();
    }

    // Don't inspect equipment in ResolvingCrossRefs: other holders may not be ready yet.
    public override void LoadedGame() => Prune();

    private sealed class Record : IExposable
    {
        public Record() { }

        internal Pawn? Pawn;
        internal ThingWithComps? Weapon;
        internal Apparel? Source;

        // The origin must still be worn by this pawn. This also guarantees it is
        // saved by an ordinary holder; an off-map, discarded origin is not referenced.
        internal bool Valid => Pawn is { Destroyed: false, Discarded: false, health: not null, Dead: false }
            && Weapon is { Destroyed: false, Discarded: false } && Pawn.equipment?.Primary == Weapon
            && Source is { Destroyed: false, Discarded: false } && Pawn.apparel?.WornApparel.Contains(Source) == true;

        public void ExposeData()
        {
            Scribe_References.Look(ref Pawn, "pawn");
            Scribe_References.Look(ref Weapon, "weapon");
            Scribe_References.Look(ref Source, "source");
        }
    }
}
