using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// Roster management is a host capability. A player command cannot select another identity.
public sealed record CreatePlayer(long PlayerId, string Name, string Home, Position Bed, long ExpectedRevision);
public sealed record CustomizePlayer(long PlayerId, string Name, int ColorRgb, long ExpectedProfileVersion);
public sealed record AssignCabin(long PlayerId, string Home, Position Bed, long ExpectedProfileVersion);
public sealed record DeletePlayer(long PlayerId, long BeneficiaryId, long ExpectedRevision);

public sealed record PlayerCreated(PlayerRecord Player, InventoryState Backpack) : ServerEvent;
public sealed record PlayerCustomizationChanged(long PlayerId, string PreviousName, int PreviousColorRgb,
    string Name, int ColorRgb, long ProfileVersion) : ServerEvent;
public sealed record CabinAssigned(long PlayerId, string PreviousHome, Position PreviousBed, string Home, Position Bed,
    long ProfileVersion, bool ResumeMoved) : ServerEvent;
public sealed record PlayerDeleted(long PlayerId, string Home, Position Bed, string RemovedInventory,
    long BeneficiaryId, InventoryState RecipientBackpack) : ServerEvent;

internal static class PlayerRoster
{
    internal static bool ValidName(string name) => ItemFlowModel.ValidReference(name) && name.Length <= 48;

    internal static PlayerRecord New(long id, string name, string home, Position bed) =>
        new(id, name, home, home, bed, 2, PlayerVitals.Initial)
        {
            Access = new(), BedPosition = bed, Skills = SkillProgress.InitialSkills, Professions = ProfessionState.InitialStates,
            Activity = PlayerActivity.Initial, PersonalFlags = ImmutableDictionary<string, WorldFlagState>.Empty
        };

    internal static void Validate(WorldSnapshot world, HashSet<long> live)
    {
        if (world.RetiredPlayers == null || world.RetiredPlayers.Count > world.Revision
            || (world.SchemaVersion < 36 && !world.RetiredPlayers.IsEmpty)
            || world.RetiredPlayers.Any(id => id <= 0 || live.Contains(id)))
            throw new InvalidDataException("Invalid retired player identifiers.");
        foreach (var player in world.Players)
            if (player.ProfileVersion < 0 || player.ProfileVersion > world.Revision || player.ColorRgb is < 0 or > 0xFFFFFF
                || (player.ProfileVersion == 0 && player.ColorRgb != 0)
                || (world.SchemaVersion < 36 && player.ProfileVersion != 0))
                throw new InvalidDataException("Invalid player profile.");
    }
}
