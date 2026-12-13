using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public sealed record FishingAttempt(Guid Id, Guid RodId, string LocationId, Position Target, long BackpackVersion,
    long BiteStep, long EndStep, bool Baited, bool Biting)
{
    // A cast is session state. Do not persist a client's predicted catch.
    internal ImmutableArray<int> EligibleSpecies { get; init; }
}
public sealed record BeginFishing(Guid SessionId, Position Target, int? BaitSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId)
{
    internal bool UseFishingGround { get; init; }
}
public sealed record ResolveFishingAttempt(Guid SessionId, Guid AttemptId, int TargetSlot, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId)
{
    internal int? Species { get; init; }
    internal int Size { get; init; }
}
public sealed record CancelFishing(Guid SessionId, Guid AttemptId) : AwakePlayerCommand(SessionId);

public sealed record FishingCastStarted(long PlayerId, FishingAttempt Attempt) : ServerEvent;
public sealed record FishingBiteTriggered(long PlayerId, FishingAttempt Attempt) : ServerEvent;
public sealed record FishingAttemptEnded(long PlayerId, Guid AttemptId, string Reason) : ServerEvent;
public sealed record FishCaught(long PlayerId, Guid AttemptId, ItemStack Fish, Guid GrantId) : ServerEvent;
public sealed record FishingTreasureGranted(long PlayerId, Guid AttemptId, long Vouchers, long WalletVersion) : ServerEvent;
public sealed record FishingConsumableChanged(long PlayerId, Guid AttemptId, Guid BaitCostId) : ServerEvent;

public sealed record CrabPotBatch(Guid BaitCostId, long PlayerId, long ReadyDayId, [property: JsonRequired] bool Ready);
public sealed record BaitCrabPot(Guid SessionId, string ObjectId, int SourceSlot, long ExpectedVersion,
    long ExpectedBackpackVersion, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record CollectCrabPot(Guid SessionId, string ObjectId, int TargetSlot, long ExpectedVersion,
    long ExpectedBackpackVersion, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record CrabPotBaited(long PlayerId, WorldObjectState Pot) : ServerEvent;
public sealed record CrabPotCatchReady(WorldObjectState Pot, ItemStack Catch) : ServerEvent;
public sealed record CrabPotHarvested(long PlayerId, WorldObjectState Pot, Guid GrantId, Guid BaitCostId) : ServerEvent;

internal static class Fishing
{
    internal static readonly ImmutableArray<ItemDefinition> Samples =
    [
        new("fishing-rod", "Rod", 1), new("bait", "Bait", 99),
        new("crab-pot", "Crab pot", 99, PlaceableObject: true, CrabPot: true)
    ];

    internal static Position? Spot(LocationDefinition location) => location.Id switch
    {
        "Farm" => location.WaterSource, "Town" => new(2, 3), _ => null
    };
    internal static ItemStack Catch(string location) => new(location == "Farm" ? "river-fish" : "lake-fish", 1);
    internal static bool NearWater(LocationDefinition location, Position tile) => Spot(location) is { } p
        && location.Contains(p) && Math.Abs(p.X - tile.X) + Math.Abs(p.Y - tile.Y) == 1;

    internal static void Validate(WorldSnapshot world, Dictionary<string, LocationDefinition> locations,
        Dictionary<string, ItemDefinition> definitions)
    {
        if (world.Entities!.Objects.IsDefaultOrEmpty) return;
        var ids = new Dictionary<Guid, WorldObjectState>();
        foreach (var obj in world.Entities.Objects)
        {
            if (!definitions[obj.ReturnItem.DefinitionId].CrabPot)
            {
                if (obj.Pot != null) throw new InvalidDataException("Unexpected trap state.");
                continue;
            }
            if (world.SchemaVersion < 43 || obj.Version > world.Revision || !NearWater(locations[obj.LocationId], obj.Position))
                throw new InvalidDataException("Invalid crab pot placement.");
            if (obj.Pot is not { } pot) continue;
            if (!ids.TryAdd(pot.BaitCostId, obj) || !world.WasPlayer(pot.PlayerId) || pot.ReadyDayId < 2
                || pot.ReadyDayId > world.Calendar.DayId + 1 || pot.Ready != (pot.ReadyDayId <= world.Calendar.DayId)
                || !definitions.TryGetValue(Catch(obj.LocationId).DefinitionId, out var fish) || !InventoryModel.SupportsResource(fish, 1))
                throw new InvalidDataException("Invalid trap date or product.");
        }
        if (ids.Count == 0) return;
        if (world.ItemFlows!.Any(f => f.ClosedOperationId is Guid id && ids.ContainsKey(id)))
            throw new InvalidDataException("Harvested crab pot still active.");
        foreach (var cost in world.ItemFlows!)
            if (ids.Remove(cost.OperationId, out var obj) && (cost.Kind != ItemFlowKind.Consume
                || cost.Item is not { DefinitionId: "bait", Quantity: 1 } || cost.RuleReference != $"pot:{obj.Id}"
                || cost.Change.InventoryId != InventoryModel.BackpackId(obj.Pot!.PlayerId)))
                throw new InvalidDataException("Invalid trap bait.");
        if (ids.Count != 0) throw new InvalidDataException("Missing trap bait.");
    }

    internal static WorldSnapshot Advance(WorldSnapshot world, Guid _)
    {
        var entities = world.Entities!;
        if (!entities.Objects.Any(o => o.Pot is { Ready: false })) return world;
        var objects = entities.Objects.Select(o => o.Pot is { Ready: false } pot && pot.ReadyDayId <= world.Calendar.DayId
            ? o with { Version = o.Version + 1, Pot = pot with { Ready = true } } : o).ToImmutableArray();
        return world with { Entities = entities with { Objects = objects } };
    }
}
