namespace ValleyServer.Standalone;

// World-owned permissions. A map's presence in the catalogue does not unlock it.
public static class TravelProgress
{
    public const string Practice = "travel.practice";
    public const string Center = "travel.community-center";
    public const string Bus = "travel.bus";
    public const string Ferry = "travel.ferry";
    public const string Enabled = "open";
}

public sealed partial class ServerEngine
{
    private bool HasTravelFlag(string key) => _teamFlags.GetValueOrDefault(key)?.Value == TravelProgress.Enabled;

    // A regular map change carries no proof of payment. Route availability
    // and the sample Town counter's projects cannot stand in for a ticket.
    // The sample island instance keeps its own rules in Warp.
    private ErrorCode CheckTravel(string from, string destination, long playerId)
    {
        if (destination == from) return ErrorCode.None;
        if (destination == "Greenhouse")
        {
            if (from != "Farm") return ErrorCode.AccessDenied;
            return _restoration.RestoredRooms.Contains(0) ? ErrorCode.None : ErrorCode.MissingPrerequisite;
        }
        if (destination == "SandyHouse")
            return from == "Desert" ? ErrorCode.None : ErrorCode.AccessDenied;
        if (from == "SandyHouse" && destination == "Desert") return ErrorCode.None;
        if (destination == "WizardHouse")
        {
            if (from != "Forest") return ErrorCode.AccessDenied;
            if (!HasTravelFlag(TravelProgress.Center) || !_restoration.HasWizardInvitation(playerId, _calendar.DayId))
                return ErrorCode.MissingPrerequisite;
            return _calendar.TimeOfDay is >= 600 and < 2300 ? ErrorCode.None : ErrorCode.AccessDenied;
        }
        if (destination == "BoatTunnel")
        {
            if (from != "FishShop") return ErrorCode.AccessDenied;
            return HasTravelFlag(TravelProgress.Center) && _restoration.BoatInvitation
                ? ErrorCode.None : ErrorCode.MissingPrerequisite;
        }
        if (destination is not ("CommunityCenter" or "Desert" or "IslandSouth") ||
            HasTravelFlag(TravelProgress.Practice)) return ErrorCode.None;

        if (destination == "CommunityCenter")
        {
            if (!HasTravelFlag(TravelProgress.Center)) return ErrorCode.MissingPrerequisite;
            return from == "Town" ? ErrorCode.None : ErrorCode.AccessDenied;
        }
        var route = destination == "Desert" ? TravelProgress.Bus : TravelProgress.Ferry;
        return HasTravelFlag(route) ? ErrorCode.AccessDenied : ErrorCode.MissingPrerequisite;
    }
}
