using Verse;

namespace WhiteGiver.MTOEWYStasisStorage;

internal static class IdealStasisContainer
{
    internal static IIdealStasisContainer? Current
    {
        get
        {
            WorldComponent_IdealStasis? current = WorldComponent_IdealStasis.Current;
            if (current == null)
            {
                return null;
            }

            GameComponent_IdealStasis.Current?.MigrateTo(current);
            return current;
        }
    }

    internal static void MigrateLegacyStorage()
    {
        WorldComponent_IdealStasis? current = WorldComponent_IdealStasis.Current;
        if (current != null)
        {
            GameComponent_IdealStasis.Current?.MigrateTo(current);
        }
    }
}
