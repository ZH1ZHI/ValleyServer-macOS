namespace ValleyServer.Standalone;

public enum PassoutReason { HealthDepleted, Exhaustion, DayBoundary }

public sealed record PassoutState(Guid Id, PassoutReason Reason, Calendar When, string LocationId, Position Position)
{
    internal static PassoutState Create(PlayerRecord player, Calendar when, PassoutReason reason) =>
        new(Guid.NewGuid(), reason, when, player.ResumeLocationId, player.ResumePosition);

    internal bool Valid(PlayerRecord player, Calendar now) =>
        Id != Guid.Empty && When is not null && When == (now with { TimeOfDay = When.TimeOfDay })
        && When.TimeOfDay >= 600 && When.TimeOfDay <= now.TimeOfDay && When.TimeOfDay % 100 < 60
        && When.TimeOfDay % 10 == 0 && LocationId == player.ResumeLocationId && Position == player.ResumePosition
        && Reason switch
        {
            PassoutReason.HealthDepleted => player.Vitals!.Health == 0,
            PassoutReason.Exhaustion => player.Vitals!.Exhausted && When.TimeOfDay < 2600,
            PassoutReason.DayBoundary => When.TimeOfDay == 2600,
            _ => false
        };
}

// Host-only. The engine derives the cause from the current vitals.
public sealed record ResolvePassout(long PlayerId, long ExpectedDayId, long ExpectedVitalsVersion);
public sealed record RescuePlayer(long PlayerId, Guid PassoutId);
public sealed record PlayerPassedOut(long PlayerId, PassoutState Incident, PlayerVitals Vitals) : ServerEvent;
public sealed record PlayerRescued(long PlayerId, PassoutState Incident, string LocationId, Position Position,
    PlayerVitals Before, PlayerVitals After, bool Overnight) : ServerEvent;
