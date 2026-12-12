using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record RequestResync(Guid SessionId, long LastRevision) : ServerCommand;
public sealed record WorldCreated(Guid WorldId, int SchemaVersion) : ServerEvent;
public sealed record WorldMigrated(Guid WorldId, int PreviousSchema, int CurrentSchema, long PreviousRevision) : ServerEvent;
public sealed record WorldRecoveryCompleted(Guid WorldId, long RecoveredRevision) : ServerEvent;
public sealed record ServerStopping(Guid WorldId, int ActivePlayers) : ServerEvent;
public sealed record ServerStopped(Guid WorldId, Guid SaveId, long SavedRevision) : ServerEvent;
public sealed record PlayerJoinAborted(Guid SessionId, long PlayerId, Guid AttemptId, ErrorCode Reason) : ServerEvent;
public sealed record ReplicationBaselineEstablished(Guid SessionId, long PlayerId, long Revision, bool Resync) : ServerEvent;
public sealed record ReplicationScopeChanged(Guid SessionId, ImmutableArray<string> Before, ImmutableArray<string> After) : ServerEvent;
public sealed record ReplicationResyncRequired(Guid SessionId, long? LastRevision, string Reason) : ServerEvent;
