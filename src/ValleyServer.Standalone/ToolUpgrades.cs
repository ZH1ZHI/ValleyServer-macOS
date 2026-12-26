using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

// The actual instance lives in escrow, including water, durability and quality.
public sealed record ToolUpgradeOrder(Guid Id, ItemStack Tool, long StartDayId, int TargetLevel,
    [property: JsonRequired] bool Ready)
{
    public long ReadyDayId => StartDayId + 2;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AtBlacksmith { get; init; }
    public long Price => AtBlacksmith ? SmithUpgrade.At(TargetLevel)?.Gold ?? 0 : 50L * TargetLevel;

    internal static bool Supports(ItemDefinition d) => d.IsInstance && (d.Id == "tool" || d.WaterCapacity.HasValue)
        && d.Equipment == null && d.Food == null;

    internal bool Valid(WorldSnapshot world, long playerId, Dictionary<string, ItemDefinition> definitions) =>
        world.SchemaVersion >= 35 && Id != Guid.Empty && StartDayId >= 1 && StartDayId <= world.Calendar.DayId
        && Ready == (ReadyDayId <= world.Calendar.DayId) && TargetLevel is >= 1 and <= 10
        && Tool is { Instance: { } instance, Quantity: 1, DefinitionId: not null }
        && Enum.IsDefined(Tool.Quality) && definitions.TryGetValue(Tool.DefinitionId, out var d) && Supports(d)
        && instance.UpgradeLevel == TargetLevel - (Ready ? 0 : 1)
        && (!AtBlacksmith || world.SchemaVersion >= 56 && (d.Id == "tool" ||
            d is { Id: "watering-can", WaterCapacity: SmithUpgrade.BaseWater }) &&
            SmithUpgrade.At(TargetLevel)?.Paid(world, playerId, Id) == true);

    internal static WorldSnapshot Complete(WorldSnapshot world, Guid _) => world with
    {
        Players = world.Players.Select(p =>
        {
            if (p.Upgrade is not { Ready: false } order || order.ReadyDayId > world.Calendar.DayId) return p;
            var tool = order.Tool with { Instance = order.Tool.Instance! with { UpgradeLevel = order.TargetLevel } };
            return p with { Upgrade = order with { Ready = true, Tool = tool } };
        }).ToImmutableArray()
    };
}

public sealed record StartToolUpgrade(Guid SessionId, int SourceSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedWalletVersion)
    : TownCommand(SessionId, ExpectedBackpackVersion, ExpectedMovementEpoch)
{
    public int? SmithTier { get; init; }
    public int VisibleSlots { get; init; }
}
public sealed record CollectToolUpgrade(Guid SessionId, Guid OrderId, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch) : TownCommand(SessionId, ExpectedBackpackVersion, ExpectedMovementEpoch);

public sealed record ToolUpgradeStarted(long PlayerId, ToolUpgradeOrder Order, SlotChange Change,
    InventoryVersion Version, long WalletVersion) : ServerEvent;
public sealed record ToolUpgradeCompleted(long PlayerId, ToolUpgradeOrder Order) : ServerEvent;
public sealed record ToolUpgradeCollected(long PlayerId, Guid OrderId, SlotChange Change, InventoryVersion Version) : ServerEvent;
