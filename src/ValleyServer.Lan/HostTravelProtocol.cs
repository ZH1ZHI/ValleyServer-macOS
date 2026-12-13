using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // Farmer.hasCompletedCommunityCenter reads the six keys on the farmer
    // being queried. Publish the same overnight rewards on the host and
    // each playable farmer, independently of their personal scrolls.
    private static readonly string[] RoomRewards =
        ["ccPantry", "ccCraftsRoom", "ccFishTank", "ccBoilerRoom", "ccVault", "ccBulletin"];

    internal static List<string> SharedTravelMail(RestorationState state)
    {
        var mail = new List<string>(state.RestoredRooms.Count);
        foreach (int room in state.RestoredRooms) mail.Add(RoomRewards[room]);
        BoatRepair.AppendMail(mail, state);
        return mail;
    }
}
