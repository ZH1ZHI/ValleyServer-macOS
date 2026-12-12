namespace ValleyServer.Standalone;

public sealed record WorldObjectState(string Id, string LocationId, Position Position, ItemStack ReturnItem,
    long Version = 0)
{
    public CrabPotBatch? Pot { get; init; }
    public FixtureState? Fixture { get; init; }
    public MachineState? Machine { get; init; }
}

public sealed record PlaceObject(Guid SessionId, int SourceSlot, Position Position,
    long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);
public sealed record RemoveObject(Guid SessionId, string ObjectId, int TargetSlot,
    long ExpectedObjectVersion, long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);

public sealed record ObjectPlaced(long PlayerId, WorldObjectState Object, SlotChange ConsumedItem,
    InventoryVersion BackpackVersion) : ServerEvent;
public sealed record ObjectRemoved(long PlayerId, WorldObjectState Object, long RemovalVersion,
    SlotChange ReturnedItem, InventoryVersion BackpackVersion) : ServerEvent;
