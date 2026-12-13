using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    internal static List<string> TravelHostMail(RestorationState state)
    {
        var mail = new List<string>();
        if (state.RestoredRooms.Contains(1)) mail.Add("ccCraftsRoom");
        if (state.BusReady) mail.Add("ccVault");
        BoatRepair.AppendMail(mail, state);
        return mail;
    }
}
