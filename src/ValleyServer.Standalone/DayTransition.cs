namespace ValleyServer.Standalone;

// Host operations. The calendar's monotonically increasing day ID guards against late retries.
public sealed record BeginDayTransition(long ExpectedDayId);
public sealed record RetryDayTransition(Guid TransitionId);

public enum DayStage { Settlement, Overnight, Saving }
public sealed record DayTransitionStatus(Guid TransitionId, long DayId, DayStage Stage, string? Failure = null);
public sealed record DaySettlement(Guid TransitionId, long DayId, long ClosingRevision, DailyConditions? ClosingConditions = null)
{
    public FarmClose? Economy { get; init; }
}

public sealed record DayTransitionStarted(Guid TransitionId, Calendar ClosingDay) : ServerEvent;
public sealed record DaySettlementCompleted(DaySettlement Settlement) : ServerEvent;
public sealed record OvernightWorldUpdated(Guid TransitionId, Calendar NextDay, int RecoveredPlayers) : ServerEvent;
public sealed record DayTransitionSaveCompleted(Guid TransitionId, Guid SaveId, long Revision) : ServerEvent;
public sealed record DayTransitionFailed(Guid TransitionId, DayStage Stage, string Reason) : ServerEvent;
public sealed record SeasonChanged(int Before, int After) : ServerEvent;
public sealed record YearChanged(int Before, int After) : ServerEvent;
public sealed record DayStarted(Guid TransitionId, Calendar Calendar) : ServerEvent;
