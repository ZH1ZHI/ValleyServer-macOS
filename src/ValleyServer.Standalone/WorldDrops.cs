namespace ValleyServer.Standalone;

public sealed record DropClaim(long PlayerId, long UntilStep);
public sealed record WorldDropState(string Id, string LocationId, Position Position,
    ItemStack Item, long DroppedByPlayerId, long Version = 0, long ExpiresAtStep = 0, DropClaim? Claim = null);

public sealed record DropItems(Guid SessionId, int SourceSlot, int Quantity,
    long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);
public sealed record PickUpDrop(Guid SessionId, string DropId, int TargetSlot, int Quantity,
    long ExpectedDropVersion, long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);

// Discard and spawn are disjoint parts of one committed transaction, sharing envelope cause/revision.
public sealed record ItemsDiscarded(long PlayerId, string DropId, SlotChange Change,
    InventoryVersion BackpackVersion) : ServerEvent;
public sealed record WorldDropSpawned(WorldDropState Drop) : ServerEvent;
// After == null removes the exhausted drop. No second removal event applies the same mutation.
public sealed record WorldDropPickedUp(long PlayerId, int Quantity, WorldDropState Before,
    WorldDropState? After, SlotChange Change, InventoryVersion BackpackVersion) : ServerEvent;

public sealed record SetDropClaim(Guid SessionId, string DropId, long ExpectedDropVersion, bool Claim) : AwakePlayerCommand(SessionId);
// Maintenance request accepted only through the host API.
public sealed record CleanupDrop(string DropId, long ExpectedDropVersion);
public enum DropClaimReason { Claimed, Released, TimedOut }
public enum DropRemovalReason { Expired, Cleanup }
public sealed record WorldDropClaimChanged(WorldDropState Before, WorldDropState After, DropClaimReason Reason) : ServerEvent;
public sealed record WorldDropRemoved(WorldDropState Drop, DropRemovalReason Reason) : ServerEvent;

internal static class DropTime
{
    public const int LifetimeSteps = 12;
    public const int ClaimSteps = 2;
}

// Only the host simulation can move a drop within its current location.
public sealed record MoveWorldDrop(string DropId, Position Position, long ExpectedDropVersion);
public sealed record WorldDropPositionChanged(WorldDropState Before, WorldDropState After) : ServerEvent;
