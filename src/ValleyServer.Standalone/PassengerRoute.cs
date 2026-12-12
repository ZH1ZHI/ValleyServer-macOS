namespace ValleyServer.Standalone;

// Clients select a trip. They cannot specify the charge, the destination or a return fare.
public sealed partial class PassengerRoute
{
    private PassengerRoute(string origin, Position counter, Position boarding, string destination,
        Position landing, int facing, string unlock, int fare, Func<Calendar, bool> open)
    {
        Origin = origin; Counter = counter; Boarding = boarding; Destination = destination;
        Landing = landing; Facing = facing; Unlock = unlock; Fare = fare; _open = open;
    }

    public string Origin { get; }
    public Position Counter { get; }
    public Position Boarding { get; }
    public string Destination { get; }
    public Position Landing { get; }
    public int Facing { get; }
    public string Unlock { get; }
    public int Fare { get; }
    private readonly Func<Calendar, bool> _open;
    public bool IsOpen(Calendar date) => _open(date);

    // The stock client walks the traveler from the machine to the door before
    // requesting a map. Both ends of that animation are legitimate positions.
    public static PassengerRoute Bus { get; } = new("BusStop", new(17, 11), new(22, 9),
        "Desert", new(18, 28.25), 2, TravelProgress.Bus, 500, c => PamOnDuty(c) || SelfDrive(c));
    public static PassengerRoute BusReturn { get; } = new("Desert", new(18, 27), new(18, 27),
        "BusStop", new(22, 10.25), 2, TravelProgress.Bus, 0, _ => true);

    // The ordinary 1.6 timetable, including the clinic and the driver's own
    // Desert Festival visit. Random island vacations are not simulated.
    public static bool SelfDrive(Calendar c) => c.Season == 0 && c.Day is 16 or 25;
    public static bool PamOnDuty(Calendar c) => (c.Season, c.Day) switch
    {
        (0, 15 or 17) => c.TimeOfDay is >= 850 and < 2450,
        (0, 13 or 16 or 24 or 25) or (1, 11) or (2, 16) or (3, 8 or 25) => false,
        _ => c.TimeOfDay is >= 1000 and < 1700
    };
}

public sealed partial class ServerEngine
{
    // A successful departure advances the movement epoch. A repeat request from
    // that epoch cannot spend a second fare. The normal warp path never buys a ride.
    public Task<CommandResult> RideAsync(Guid session, long epoch, PassengerRoute route) => InvokeAsync(() =>
    {
        var error = CheckActor(session, epoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (route == null || actor.LocationId != route.Origin ||
            !_locations.TryGetValue(route.Destination, out var destination) ||
            !destination.Contains(route.Landing) || destination.InstanceId != null || destination.BuildingId != null)
            return Reject(ErrorCode.InvalidLocation);
        if (actor.Minigame != null || actor.Fishing != null || actor.MountId != null)
            return Reject(ErrorCode.ResourceBusy);
        if (!CanReachPosition(actor, route.Counter) && !CanReachPosition(actor, route.Boarding))
            return Reject(ErrorCode.OutOfReach);
        if (route.Fare > 0 && !HasTravelFlag(route.Unlock)) return Reject(ErrorCode.MissingPrerequisite);
        if (!route.IsOpen(_calendar)) return Reject(ErrorCode.InvalidPhase);
        var wallet = _wallet;
        if (route.Fare > 0)
        {
            error = _wallet.Plan(actor.PlayerId, CurrencyKind.Gold, -route.Fare, out wallet);
            if (error != ErrorCode.None) return Reject(error);
        }

        int required = 2 + (route.Fare > 0 ? 1 : 0) + _locks.Values.Count(l => l.SessionId == session);
        if (_sessions[session].Outbox.Count + required > _options.OutboundCapacity)
            return Reject(ErrorCode.CapacityExceeded);
        ReleaseLocks(actor, "passenger departure");
        _revision++;
        if (route.Fare > 0) CommitWallet(wallet, route.Unlock);
        Relocate(actor, destination, route.Landing, route.Facing);
        return Applied();
    });
}
