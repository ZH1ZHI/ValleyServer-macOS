namespace ValleyServer.Standalone;

// All inventory references resolve to the bound player's own backpack.
public sealed record PlaceChest(Guid SessionId, int SourceSlot, Position Position,
    long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);
public sealed record HitChest(Guid SessionId, string ChestId, long ExpectedChestVersion, long ExpectedMovementEpoch,
    int VisibleSlots) : AwakePlayerCommand(SessionId)
{
    // The adapter may reserve tiles occupied by client-visible furniture.
    public bool AllowPush { get; init; } = true;
    public static Position PushTarget(Position origin, Position chest) =>
        new(chest.X * 2 - Math.Floor(origin.X), chest.Y * 2 - Math.Floor(origin.Y));
}
public sealed record MoveChest(Guid SessionId, string ChestId, Position Position,
    long ExpectedChestVersion) : AwakePlayerCommand(SessionId);
public sealed record RemoveChest(Guid SessionId, string ChestId, int TargetSlot,
    long ExpectedChestVersion, long ExpectedChestInventoryVersion, long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);

// Each event describes one committed transaction. Its embedded slot change must not be applied again
// by a second inventory handler. New entity IDs are server-generated and never reused.
public sealed record ChestPlaced(long PlayerId, ChestState Chest, InventoryState Inventory,
    SlotChange ConsumedItem, InventoryVersion BackpackVersion) : ServerEvent;
public sealed record ChestMoved(long PlayerId, ChestState Before, ChestState After) : ServerEvent;
public sealed record ChestRemoved(long PlayerId, ChestState Chest, InventoryState Inventory,
    long RemovalVersion, SlotChange ReturnedItem, InventoryVersion BackpackVersion, bool InventoryRetained = false) : ServerEvent;

public sealed record ChangeChestAppearance(Guid SessionId, string ChestId, int? ColorRgb,
    long ExpectedChestVersion, Guid? ChestLeaseId = null) : AwakePlayerCommand(SessionId);
public sealed record ChestAppearanceChanged(long PlayerId, ChestState Before, ChestState After) : ServerEvent;
