using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private static PassengerRoute? FareAt(string location) => location switch
    {
        "BusStop" => PassengerRoute.Bus,
        "BoatTunnel" => PassengerRoute.Ferry,
        _ => null
    };

    // These are map requests observed in 1.6.15, not the final disembarkation
    // positions. The engine checks the actual boarding point, calendar, unlock
    // and balance again before atomically moving and charging the passenger.
    private static PassengerRoute? BoardPassenger(PeerSession session, OnlinePlayer actor, WarpRequest warp)
    {
        var fare = session.Fare;
        session.Fare = null;
        if (!CanExchange(session)) return null;
        var route = (actor.LocationId, warp.Location, warp.Tile.X, warp.Tile.Y) switch
        {
            ("BusStop", "Desert", 16, 24) => PassengerRoute.Bus,
            ("Desert", "BusStop", 22, 10) => PassengerRoute.BusReturn,
            ("BoatTunnel", "IslandSouth", 21, 43) => PassengerRoute.Ferry,
            ("IslandSouth", "BoatTunnel", 6, 9) => PassengerRoute.FerryReturn,
            _ => null
        };
        if (route == null || route.Fare == 0) return route;
        return fare?.Matches(session.Id, actor.MovementEpoch, session.Date.DayId, route) == true ? route : null;
    }
}
