namespace ValleyServer.Standalone;

// World-owned permissions. A map's presence in the catalogue does not unlock it.
public static class TravelProgress
{
    public const string Practice = "travel.practice";
    public const string Center = "travel.community-center";
    public const string Bus = "travel.bus";
    public const string Enabled = "open";
}

public sealed partial class ServerEngine
{
    private bool HasTravelFlag(string key) => _teamFlags.GetValueOrDefault(key)?.Value == TravelProgress.Enabled;

    // Gate entry only. Existing characters can always leave a restricted map,
    // including after upgrading an older save or closing a ferry route.
    private bool CanEnterDestination(string destination) => destination switch
    {
        "CommunityCenter" => HasTravelFlag(TravelProgress.Practice) || HasTravelFlag(TravelProgress.Center)
            || _community.Path == DevelopmentPath.Community,
        "Desert" => HasTravelFlag(TravelProgress.Practice) || HasTravelFlag(TravelProgress.Bus),
        "IslandSouth" => HasTravelFlag(TravelProgress.Practice) || (_community.Island.HasValue && _community.Ferry),
        _ => true
    };
}
