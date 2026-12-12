using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record PondRequest(string ItemId, int Required, int Supplied);
public sealed record PondProduct(long DayId, ItemStack Item);
public sealed record FishPondState(string Species, int Count, bool Expanded = false, PondRequest? Request = null,
    PondProduct? Produce = null)
{
    internal static readonly ImmutableArray<ItemDefinition> Samples =
        [new("river-fish", "River fish", 99), new("lake-fish", "Lake fish", 99), new("roe", "Roe", 99)];
    internal static readonly PondRequest Goal = new("stone", 3, 0);
    internal int Capacity(int level) => Expanded ? 2 + 2 * level : 2;

    internal static bool Available(string species, Dictionary<string, ItemDefinition> definitions) =>
        species is "river-fish" or "lake-fish" && definitions.TryGetValue(species, out var fish)
        && InventoryModel.SupportsResource(fish, 1) && definitions.TryGetValue("roe", out var roe)
        && InventoryModel.SupportsResource(roe, 2) && definitions.TryGetValue(Goal.ItemId, out var stone)
        && InventoryModel.SupportsResource(stone, Goal.Required);

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        foreach (var building in world.Entities!.Buildings)
        {
            if (building.Pond is not { } pond) continue;
            if (world.SchemaVersion < 42 || building.Kind != BuildingKind.Pond || building.Level < 1
                || !Available(pond.Species, definitions) || pond.Count < 1 || pond.Count > pond.Capacity(building.Level)
                || (pond.Request != null) != (!pond.Expanded && pond.Count == 2)
                || pond.Request is { } r && (r.ItemId != Goal.ItemId || r.Required != Goal.Required || r.Supplied < 0 || r.Supplied >= r.Required)
                || pond.Produce is { } product && (product.DayId < 2 || product.DayId > world.Calendar.DayId
                    || product.Item is not { DefinitionId: "roe", Quantity: 1 or 2, Quality: ItemQuality.Normal, Instance: null }))
                throw new InvalidDataException("Invalid pond stock, request or product.");
        }
    }

    internal static WorldSnapshot Advance(WorldSnapshot world, Guid _)
    {
        var entities = world.Entities!;
        if (!entities.Buildings.Any(b => b.Pond != null)) return world;
        var next = entities.Buildings.Select(b =>
        {
            // Upgrades and stocking are serialized. Ponds are idle while the project is pending.
            if (b.Pond is not { } pond || b.Project != null) return b;
            int count = pond.Count >= 2 ? Math.Min(pond.Count + 1, pond.Capacity(b.Level)) : pond.Count;
            var produce = pond.Produce ?? new PondProduct(world.Calendar.DayId, new("roe", count >= 4 ? 2 : 1));
            return count == pond.Count && produce == pond.Produce ? b :
                b with { Version = b.Version + 1, Pond = pond with { Count = count, Produce = produce } };
        }).ToImmutableArray();
        return world with { Entities = entities with { Buildings = next } };
    }
}

public abstract record PondCommand(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    int Slot, long ExpectedBackpackVersion) : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record StockFishPond(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    int Slot, long ExpectedBackpackVersion) : PondCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch, Slot, ExpectedBackpackVersion);
public sealed record SubmitFishPondItem(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    int Slot, long ExpectedBackpackVersion, int Quantity) : PondCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch, Slot, ExpectedBackpackVersion);
public sealed record CollectPondProduce(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    int Slot, long ExpectedBackpackVersion) : PondCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch, Slot, ExpectedBackpackVersion);
public sealed record RemovePondFish(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    int Slot, long ExpectedBackpackVersion) : PondCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch, Slot, ExpectedBackpackVersion);

public sealed record FishPondStockChanged(BuildingChange Change, string Reason, long? PlayerId, Guid? FlowId) : ServerEvent;
public sealed record FishPondRequestChanged(BuildingChange Change, long PlayerId, Guid FlowId) : ServerEvent;
public sealed record FishPondProduced(Guid BuildingId, PondProduct Product, long Version) : ServerEvent;
