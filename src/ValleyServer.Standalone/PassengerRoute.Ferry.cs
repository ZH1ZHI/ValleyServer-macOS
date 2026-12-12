namespace ValleyServer.Standalone;

public sealed partial class PassengerRoute
{
    // Normal shop entry after the repair. Willy comes to the boat even when
    // he isn't behind his counter. Special keys and festivals need separate travel.
    public static PassengerRoute Ferry { get; } = new("BoatTunnel", new(4, 9), new(6, 6),
        "IslandSouth", new(21, 43.25), 0, TravelProgress.Ferry, 1000, c =>
            c.TimeOfDay is >= 800 and < 1700 &&
            (c.Season, c.Day) is not ((0, 13 or 24) or (1, 11 or 28) or (2, 16) or (3, 8 or 25)));

    public static PassengerRoute FerryReturn { get; } = new("IslandSouth", new(19, 43), new(15, 43),
        "BoatTunnel", new(6, 9.25), 2, TravelProgress.Ferry, 0, _ => true);
}
