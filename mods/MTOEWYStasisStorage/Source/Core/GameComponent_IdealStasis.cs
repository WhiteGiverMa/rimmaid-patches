using System.Collections.Generic;
using RimWorld;
using Verse;

namespace WhiteGiver.MTOEWYStasisStorage;

/// <summary>Compatibility shell for saves written before stasis moved to WorldComponent.</summary>
public sealed class GameComponent_IdealStasis : GameComponent, IThingHolder, IIdealStasisContainer
{
    private const string ContentsNodeName = "contents";
    private ThingOwner<Thing> contents;

    public GameComponent_IdealStasis()
    {
        contents = CreateContents();
    }

    public GameComponent_IdealStasis(Game game) : this()
    {
    }

    public static GameComponent_IdealStasis? Current => Verse.Current.Game?.GetComponent<GameComponent_IdealStasis>();

    public IThingHolder? ParentHolder => null;

    public ThingOwner<Thing> Contents => contents;

    public ThingOwner GetDirectlyHeldThings() => contents;

    public void GetChildHolders(List<IThingHolder> outChildren)
    {
        if (outChildren != null)
        {
            ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, contents);
        }
    }

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Deep.Look(ref contents, ContentsNodeName, this);
        contents ??= CreateContents();
        contents.dontTickContents = true;
    }

    public override void LoadedGame() => IdealStasisContainer.MigrateLegacyStorage();

    public override void FinalizeInit() => IdealStasisContainer.MigrateLegacyStorage();

    public bool Contains(Thing thing) => contents.Contains(thing);

    internal void MigrateTo(WorldComponent_IdealStasis destination)
    {
        for (int index = contents.Count - 1; index >= 0; index--)
        {
            Thing thing = contents[index];
            if (thing is Pawn { timetable: null } pawn)
            {
                pawn.timetable = new Pawn_TimetableTracker(pawn);
            }
            if (!contents.TryTransferToContainer(thing, destination.Contents,
                    canMergeWithExistingStacks: false))
            {
                throw new InvalidOperationException(
                    $"Could not migrate {thing.GetUniqueLoadID()} to world stasis storage.");
            }
        }
    }

    private ThingOwner<Thing> CreateContents() => new(this) { dontTickContents = true };
}
