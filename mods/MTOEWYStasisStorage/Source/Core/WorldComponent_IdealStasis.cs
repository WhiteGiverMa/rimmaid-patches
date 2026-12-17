using System.Collections.Generic;
using RimWorld.Planet;
using Verse;

namespace WhiteGiver.MTOEWYStasisStorage;

/// <summary>
/// Loads frozen pawns only after World, FactionManager, IdeoManager and WorldPawns are ready.
/// </summary>
public sealed class WorldComponent_IdealStasis : WorldComponent, IThingHolder, IIdealStasisContainer
{
    private const string ContentsNodeName = "contents";
    private ThingOwner<Thing> contents;

    public WorldComponent_IdealStasis(World world) : base(world)
    {
        contents = CreateContents();
    }

    public static WorldComponent_IdealStasis? Current => Find.World?.GetComponent<WorldComponent_IdealStasis>();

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

    public override void FinalizeInit(bool fromLoad)
    {
        base.FinalizeInit(fromLoad);
        IdealStasisContainer.MigrateLegacyStorage();
    }

    public bool Contains(Thing thing) => contents.Contains(thing);

    private ThingOwner<Thing> CreateContents() => new(this) { dontTickContents = true };
}
