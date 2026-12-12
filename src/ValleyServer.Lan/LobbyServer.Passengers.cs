using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // In 1.6.15 the bus hides the boarding sprite at pixel X = -10000.
    // Echoing a correction onto the DesertBus tile prompts a second trip.
    // This is never a move or an approval. The usual warp checks still apply.
    private static bool HiddenBusSprite(OnlinePlayer actor, Position tile)
    {
        if (tile.X != -10000d / 64) return false;
        var route = actor.LocationId switch
        {
            "BusStop" => PassengerRoute.Bus,
            "Desert" => PassengerRoute.BusReturn,
            _ => null
        };
        return route != null && Math.Floor(tile.Y) == route.Boarding.Y &&
            Math.Abs(actor.Position.X - route.Boarding.X) <= 1.5 &&
            Math.Abs(actor.Position.Y - route.Boarding.Y) <= 1.5;
    }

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
