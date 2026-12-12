namespace ValleyServer.Standalone;

public enum ResourceKind { Rule, Chest, Object, Building }
public readonly record struct ResourceKey(ResourceKind Kind, string Id);
public sealed record ResourceLock(ResourceKey Resource, Guid SessionId, long PlayerId, Guid LeaseId);

// Trusted rule requests. The session identifies the active player on whose behalf the rule runs.
public sealed record AcquireResourceLock(Guid SessionId, ResourceKey Resource);
public sealed record ReleaseResourceLock(Guid SessionId, ResourceKey Resource, Guid LeaseId);
public sealed record ResourceLockResult(CommandResult Result, ResourceLock? Lease);

public sealed record ResourceLockGranted(ResourceLock Lease) : ServerEvent;
public sealed record ResourceLockReleased(ResourceLock Lease, string Reason) : ServerEvent;
