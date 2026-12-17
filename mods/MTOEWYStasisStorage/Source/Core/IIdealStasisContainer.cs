using Verse;

namespace WhiteGiver.MTOEWYStasisStorage;

/// <summary>Storage abstraction used only while old GameComponent saves are migrated.</summary>
internal interface IIdealStasisContainer
{
    ThingOwner<Thing> Contents { get; }

    bool Contains(Thing thing);
}
