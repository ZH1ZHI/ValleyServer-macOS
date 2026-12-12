namespace ValleyServer.Standalone;

// A simultaneous layout change refers only to slots in the current server backpack.
// It carries neither item identities nor replacement quantities.
public readonly record struct StackMove(int From, int To, int Quantity);
public sealed record ReorderBackpack(Guid SessionId, long ExpectedVersion,
    System.Collections.Immutable.ImmutableArray<StackMove> Moves) : AwakePlayerCommand(SessionId);

// Capacity changes enter only through the host API. Sorting uses the active player's authority.
public sealed record ResizeInventory(long PlayerId, int Capacity, long ExpectedInventoryVersion);
public sealed record ResizeContainer(string ChestId, int Capacity, long ExpectedChestVersion, long ExpectedInventoryVersion);
public sealed record SortInventory(Guid SessionId, string InventoryId, long ExpectedInventoryVersion,
    Guid? ChestLeaseId = null) : AwakePlayerCommand(SessionId);

public sealed record InventoryCapacityChanged(InventoryVersion Version, int PreviousCapacity, int Capacity) : ServerEvent;
public sealed record ContainerCapacityChanged(ChestState Before, ChestState After, ItemDefinition ReturnDefinition,
    int PreviousCapacity, int Capacity) : ServerEvent;
public sealed record InventorySorted(long PlayerId, InventoryState Inventory, long PreviousVersion) : ServerEvent;
