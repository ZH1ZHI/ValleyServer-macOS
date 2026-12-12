using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public abstract record ServerCommand;
public abstract record AwakePlayerCommand(Guid SessionId) : ServerCommand;
public sealed record OpenSession(Guid SessionId) : ServerCommand;
public sealed record ReservePlayer(Guid SessionId, long PlayerId, long ExpectedProfileVersion) : ServerCommand;
public sealed record JoinPlayer(Guid SessionId, long PlayerId) : ServerCommand
{
    public long? ExpectedRevision { get; init; }
}
public sealed record LeavePlayer(Guid SessionId, string Reason = "requested") : ServerCommand;
// Sequence and epoch are supplied by a future adapter, not invented Stardew wire fields.
public sealed record ApplyPlayerMovement(Guid SessionId, Position Position, int Facing,
    long Sequence, long MovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record ChangePlayerLocation(Guid SessionId, string LocationId, Position Position,
    int Facing, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record AdvanceSimulation(TimeSpan Elapsed) : ServerCommand;

public abstract record ServerEvent;
public sealed record ConnectionOpened(Guid SessionId) : ServerEvent;
public sealed record PlayerJoinReserved(Guid SessionId, long PlayerId, Guid AttemptId = default) : ServerEvent;
public sealed record PlayerJoined(Guid SessionId, long PlayerId, string LocationId, Position Position,
    long BaselineRevision) : ServerEvent;
public sealed record PlayerLeft(Guid SessionId, long PlayerId, string LocationId, string Reason) : ServerEvent;
public sealed record SessionClosed(Guid SessionId, string Reason) : ServerEvent;
public sealed record PlayerPositionChanged(long PlayerId, string LocationId, Position PreviousPosition,
    Position Position, int Facing, long MovementEpoch) : ServerEvent;
public sealed record PlayerLocationChanged(long PlayerId, string FromLocationId, string ToLocationId,
    Position FromPosition, Position ToPosition, int Facing, long MovementEpoch) : ServerEvent;
public sealed record WorldClockPaused(string Reason) : ServerEvent;
public sealed record WorldClockResumed : ServerEvent;
public sealed record GameTimeAdvanced(Calendar Previous, Calendar Current) : ServerEvent;
public sealed record DayBoundaryReached(Calendar Calendar) : ServerEvent;
public sealed record SimulationTimeDiscarded(TimeSpan Elapsed) : ServerEvent;
public sealed record WorldLoaded(Guid WorldId, long Revision) : ServerEvent;
public sealed record WorldSaveStarted(Guid SaveId, long SnapshotRevision, string Reason) : ServerEvent;
public sealed record WorldSaveCompleted(Guid SaveId, long SnapshotRevision) : ServerEvent;
public sealed record WorldSaveFailed(Guid SaveId, long SnapshotRevision, string Error) : ServerEvent;
public sealed record EventEnvelope(Guid EventId, Guid RunId, long Sequence, long WorldRevision, long Tick,
    Guid CausationId, Guid CorrelationId, ServerEvent Payload);

// In-memory synchronization contract, deliberately independent of original message IDs and NetRoot.
public abstract record ReplicationPayload;
public sealed record AvailablePlayers(ImmutableArray<PlayerRecord> Players, Calendar Calendar) : ReplicationPayload;
public sealed record JoinBaseline(WorldSnapshot World, ImmutableArray<OnlinePlayer> OnlinePlayers,
    ImmutableArray<string> Subscriptions, ImmutableArray<ChestLease> ChestAccess,
    ImmutableArray<ResourceLock> ResourceLocks = default, ImmutableArray<string> ActiveLocations = default,
    ImmutableArray<AnimalPresence> AnimalPositions = default, ImmutableArray<DungeonLevel> DungeonLevels = default) : ReplicationPayload
{
    public ImmutableArray<SocialInvitation> Invitations { get; init; } = [];
    public ReadyCheck? ReadyCheck { get; init; }
}
public sealed record LocationBaseline(LocationDefinition Location, ImmutableArray<OnlinePlayer> Players,
    ImmutableArray<string> ActiveLocations = default) : ReplicationPayload;
public sealed record EventUpdate(EventEnvelope Event) : ReplicationPayload;
public sealed record OutboundMessage(long Sequence, long WorldRevision, ReplicationPayload Payload);
