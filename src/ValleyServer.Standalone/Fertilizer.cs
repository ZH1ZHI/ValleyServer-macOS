using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum FertilizerKind { Basic, Retaining, Quality }
public sealed record FertilizerState(string ItemId, FertilizerKind Kind, long AppliedDayId, long PlayerId, Guid ConsumptionId)
{
    internal static readonly ItemDefinition[] Samples =
    [
        new("fertilizer", "Sample fertilizer", 99, Fertilizer: FertilizerKind.Basic),
        new("retaining-soil", "Sample retaining soil", 99, Fertilizer: FertilizerKind.Retaining)
    ];
    internal static readonly ItemDefinition Quality = new("quality-fertilizer", "Quality fertilizer", 999,
        Fertilizer: FertilizerKind.Quality);

    internal static string Destination(SoilTile tile) =>
        FormattableString.Invariant($"fertilize:{tile.LocationId}:{tile.Position.X}:{tile.Position.Y}");

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        var entities = world.Entities!;
        if (entities.LastSoilRemovalRevision < 0 || entities.LastSoilRemovalRevision > world.Revision
            || (world.SchemaVersion < 25 && entities.LastSoilRemovalRevision != 0))
            throw new InvalidDataException("Invalid soil removal revision.");
        if (entities.Soil.IsDefaultOrEmpty) return;
        var pending = new Dictionary<Guid, SoilTile>();
        foreach (var tile in entities.Soil)
        {
            if (tile.Fertilizer is not { } f) continue;
            if (world.SchemaVersion < 25 || tile.Version == 0 || string.IsNullOrWhiteSpace(f.ItemId)
                || !definitions.TryGetValue(f.ItemId, out var item) || item.Fertilizer != f.Kind
                || f.AppliedDayId < tile.TilledDayId || f.AppliedDayId > world.Calendar.DayId
                || tile.LocationId != "Greenhouse" && (f.AppliedDayId - 1) / 28 != (world.Calendar.DayId - 1) / 28
                || !world.WasPlayer(f.PlayerId) || !pending.TryAdd(f.ConsumptionId, tile))
                throw new InvalidDataException("Invalid soil fertilizer.");
        }
        if (pending.Count == 0) return;
        foreach (var flow in world.ItemFlows!)
        {
            if (!pending.Remove(flow.OperationId, out var tile)) continue;
            var f = tile.Fertilizer!;
            if (flow.Kind != ItemFlowKind.Consume || flow.Item.DefinitionId != f.ItemId || flow.Item.Quantity != 1
                || flow.Change.InventoryId != InventoryModel.BackpackId(f.PlayerId) || flow.RuleReference != Destination(tile))
                throw new InvalidDataException("Fertilizer consumption mismatch.");
        }
        if (pending.Count > 0) throw new InvalidDataException("Missing fertilizer consumption.");
    }
}

public sealed record RemoveSoil(Guid SessionId, Position Target, long ExpectedBackpackVersion, long ExpectedVitalsVersion,
    long ExpectedPowerVersion, long ExpectedMovementEpoch, long ExpectedSoilVersion)
    : TargetedToolCommand(SessionId, Target, ExpectedBackpackVersion, ExpectedVitalsVersion, ExpectedPowerVersion, ExpectedMovementEpoch);
public sealed record ApplyFertilizer(Guid SessionId, Position Target, int SourceSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedSoilVersion)
    : SoilItemAction(SessionId, Target, SourceSlot, ExpectedBackpackVersion, ExpectedMovementEpoch, ExpectedSoilVersion);
public sealed record RemoveFertilizer(Guid SessionId, Position Target, long ExpectedMovementEpoch, long ExpectedSoilVersion)
    : SoilAction(SessionId, Target, ExpectedMovementEpoch, ExpectedSoilVersion);

public sealed record SoilRemoved(long PlayerId, Guid ToolId, SoilTile Tile) : ServerEvent;
public sealed record FertilizerApplied(long PlayerId, SoilTile Before, SoilTile After) : ServerEvent;
public enum FertilizerRemovalReason { Manual, SoilRemoved, SeasonChanged }
public sealed record FertilizerRemoval(SoilTile Before, SoilTile? After);
public sealed record FertilizerRemoved(long? PlayerId, FertilizerRemovalReason Reason,
    ImmutableArray<FertilizerRemoval> Changes) : ServerEvent;
