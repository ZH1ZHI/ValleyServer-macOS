using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

// A sign stores an icon, never an inventory slot or an item instance.
public sealed record SignDisplay(string DefinitionId, ItemQuality Quality, int UpgradeLevel)
{
    internal bool Valid(IReadOnlyDictionary<string, ItemDefinition> definitions) =>
        !string.IsNullOrWhiteSpace(DefinitionId) && definitions.TryGetValue(DefinitionId, out var item) &&
        Enum.IsDefined(Quality) && UpgradeLevel is >= 0 and <= 10 && (UpgradeLevel == 0 || item.IsInstance);
}

public sealed record WorldObjectState(string Id, string LocationId, Position Position, ItemStack ReturnItem,
    long Version = 0)
{
    public CrabPotBatch? Pot { get; init; }
    public FixtureState? Fixture { get; init; }
    public MachineState? Machine { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SignDisplay? Display { get; init; }
}

public sealed record PlaceObject(Guid SessionId, int SourceSlot, Position Position,
    long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);
public sealed record SetSignDisplay(Guid SessionId, string ObjectId, long ExpectedObjectVersion,
    long ExpectedMovementEpoch, long ExpectedBackpackVersion, int? SourceSlot) : AwakePlayerCommand(SessionId);
public sealed record RemoveObject(Guid SessionId, string ObjectId, int TargetSlot,
    long ExpectedObjectVersion, long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);

public sealed record ObjectPlaced(long PlayerId, WorldObjectState Object, SlotChange ConsumedItem,
    InventoryVersion BackpackVersion) : ServerEvent;
public sealed record SignDisplayChanged(long PlayerId, WorldObjectState Before, WorldObjectState After) : ServerEvent;
public sealed record ObjectRemoved(long PlayerId, WorldObjectState Object, long RemovalVersion,
    SlotChange ReturnedItem, InventoryVersion BackpackVersion) : ServerEvent;
