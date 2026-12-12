using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // A vanilla passenger predicts a debit before walking to the vehicle.
    // This is a short-lived intent, not a ticket or a reservation of shared gold.
    private sealed record PendingFare(PassengerRoute Route, long Epoch, long Day, long Expires);

    private static PassengerRoute? FareAt(string location) => location switch
    {
        "BusStop" => PassengerRoute.Bus,
        _ => null
    };

    private void ApplyFareMoney(PeerSession session, OnlinePlayer actor, PrivatePlayerState state,
        PassengerRoute route, int amount)
    {
        session.Fare = null;
        if (amount == -route.Fare && CanExchange(session) && state.Gold >= route.Fare &&
            (route != PassengerRoute.Bus || state.Restoration.BusReady) &&
            route.IsOpen(session.Date) && Math.Abs(actor.Position.X - route.Counter.X) <= 1.5 &&
            Math.Abs(actor.Position.Y - route.Counter.Y) <= 1.5)
            session.Fare = new(route, actor.MovementEpoch, session.Date.DayId, tradeClock.ElapsedMilliseconds + 30_000);
    }

    // These are map requests observed in 1.6.15, not the final disembarkation
    // positions. The engine checks the actual boarding point, calendar, unlock
    // and balance again before atomically moving and charging the passenger.
    private PassengerRoute? BoardPassenger(PeerSession session, OnlinePlayer actor, WarpRequest warp)
    {
        var fare = session.Fare;
        session.Fare = null;
        if (!CanExchange(session)) return null;
        var route = (actor.LocationId, warp.Location, warp.Tile.X, warp.Tile.Y) switch
        {
            ("BusStop", "Desert", 16, 24) => PassengerRoute.Bus,
            ("Desert", "BusStop", 22, 10) => PassengerRoute.BusReturn,
            _ => null
        };
        if (route == null || route.Fare == 0) return route;
        return fare != null && fare.Route == route && fare.Day == session.Date.DayId &&
            fare.Epoch == actor.MovementEpoch && tradeClock.ElapsedMilliseconds <= fare.Expires ? route : null;
    }
}
