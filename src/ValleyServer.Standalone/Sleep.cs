using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum SleepState { Awake, InBed, Ready, Sleeping }
public enum SleepCancellation { LeftBed, Host, PlayerJoined, PlayerLeft, DayBoundary, Shutdown, PassedOut, Rescued }

public sealed record ReadyCheck(Guid Id, long DayId, ImmutableSortedSet<long> Participants, ImmutableSortedSet<long> ReadyPlayers);

// Player requests. Each session owns its sleep version, so other players can respond concurrently.
public sealed record EnterBed(Guid SessionId, long ExpectedDayId, long ExpectedSleepVersion) : ServerCommand;
public sealed record LeaveBed(Guid SessionId, Guid CheckId, long ExpectedSleepVersion) : ServerCommand;
public sealed record SetReady(Guid SessionId, Guid CheckId, bool Ready, long ExpectedSleepVersion) : ServerCommand;

// Host-only inputs. The first bed entry also opens a check automatically.
public sealed record BeginReadyCheck(long ExpectedDayId);
public sealed record CancelReadyCheck(Guid CheckId);

public sealed record ReadyCheckStarted(ReadyCheck Check) : ServerEvent;
public sealed record PlayerReadyChanged(Guid CheckId, long PlayerId, bool Ready, long SleepVersion) : ServerEvent;
public sealed record ReadyCheckCompleted(ReadyCheck Check) : ServerEvent;
public sealed record ReadyCheckCancelled(ReadyCheck Check, SleepCancellation Reason, long? PlayerId) : ServerEvent;
public sealed record PlayerSleepStateChanged(Guid CheckId, long PlayerId, Guid SessionId,
    SleepState Before, SleepState After, long Version) : ServerEvent;
