using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    // New tiles must start above every version a removed tile could have had.
    private long _lastSoilRemovalRevision;
    private readonly Dictionary<(string LocationId, Position Position), SoilTile> _soil;

    private ImmutableArray<SoilTile> CaptureSoil() => _soil.Values.OrderBy(t => t.LocationId, StringComparer.Ordinal)
        .ThenBy(t => t.Position.Y).ThenBy(t => t.Position.X).ToImmutableArray();

    // Runs after reach and inventory checks, before any tool costs are committed.
    private ErrorCode PlanSoil(TargetedToolCommand command, OnlinePlayer actor, ItemStack tool, out SoilTile? next, bool sweep)
    {
        next = null;
        if (command is UseTool) return ErrorCode.None;
        var location = _locations[actor.LocationId];
        var key = (actor.LocationId, command.Target);
        bool canWater = _itemDefinitions[tool.DefinitionId].WaterCapacity.HasValue;
        if (command is TillSoil)
        {
            if (canWater || tool.DefinitionId != "tool") return ErrorCode.InvalidTool;
            if (!SoilTile.CanTill(location, command.Target)) return ErrorCode.PositionBlocked;
            // PlanToolUse already checked tile geometry and reach, including a
            // verified charged row. Preserve occupancy checks for every tile.
            var error = CheckVacant(actor, command.Target, standingTiles: sweep);
            if (error != ErrorCode.None) return error;
            var weather = _conditions.ForLocation(location)!.Today.Kind;
            next = new(actor.LocationId, command.Target, _calendar.DayId, actor.LocationId != "Greenhouse" &&
                (_worldEvents.Mist != null || SoilTile.Raining(weather)), _lastSoilRemovalRevision);
            return ErrorCode.None;
        }
        if (command is RemoveSoil remove)
        {
            if (canWater || tool.DefinitionId != "tool") return ErrorCode.InvalidTool;
            if (!_soil.TryGetValue(key, out next)) return ErrorCode.InvalidSoil;
            if (next.Version != remove.ExpectedSoilVersion) return ErrorCode.StaleEntity;
            return next.Crop is null ? ErrorCode.None : ErrorCode.CropPresent;
        }
        if (command is not WaterSoil water || !canWater) return ErrorCode.InvalidTool;
        if (!_soil.TryGetValue(key, out var tile)) return ErrorCode.InvalidSoil;
        if (tile.Version != water.ExpectedSoilVersion) return ErrorCode.StaleEntity;
        if (tile.IsWet) return ErrorCode.AlreadyWatered;
        if (tile.Version == long.MaxValue) return ErrorCode.InvalidPhase;
        next = tile.WithMoisture(true);
        return ErrorCode.None;
    }

    private void CommitSoil(long playerId, Guid toolId, SoilTile tile, TargetedToolCommand command)
    {
        var key = (tile.LocationId, tile.Position);
        if (command is RemoveSoil)
        {
            _soil.Remove(key);
            _occupancy.Remove(key);
            _lastSoilRemovalRevision = _revision;
            if (tile.Fertilizer is not null)
                Broadcast(Emit(new FertilizerRemoved(playerId, FertilizerRemovalReason.SoilRemoved, [new(tile, null)])));
            Broadcast(Emit(new SoilRemoved(playerId, toolId, tile)));
            return;
        }
        if (_soil.TryAdd(key, tile))
        {
            _occupancy.Add(key);
            Broadcast(Emit(new SoilTilled(playerId, toolId, tile)));
            return;
        }
        var previous = _soil[key];
        _soil[key] = tile;
        Broadcast(Emit(new SoilWatered(playerId, toolId, tile)));
        Broadcast(Emit(new SoilMoistureChanged(_calendar.DayId, MoistureCause.WateringCan, [new(previous, tile)])));
    }

    // Only Farm-region locations are cultivable. Rain wets existing soil immediately.
    // At dawn yesterday's manual watering expires, even in inactive locations.
    private static WorldSnapshot UpdateSoilOvernight(WorldSnapshot world)
    {
        bool wet = world.Events.LastNight?.Outcome == NightOutcome.Dew || SoilTile.Raining(world.Conditions.Regions[WeatherRegion.Farm].Today.Kind);
        var entities = world.Entities!;
        var seeds = entities.ItemDefinitions.Where(d => d.Crop != null).ToDictionary(d => d.Id, d => d.Crop!);
        SoilTile AdvanceTile(SoilTile tile)
        {
            var crop = tile.Crop?.AdvanceCropGrowth(seeds[tile.Crop.SeedId], tile, world.Calendar.DayId);
            bool indoor = tile.LocationId == "Greenhouse";
            var fertilizer = !indoor && world.Calendar.Day == 1 ? null : tile.Fertilizer;
            bool nextWet = !indoor && wet || (tile.IsWet && fertilizer?.Kind == FertilizerKind.Retaining);
            if (crop == tile.Crop && fertilizer == tile.Fertilizer) return tile.WithMoisture(nextWet);
            return tile with { Crop = crop, Giant = crop is { IsWithered: true } ? null : tile.Giant,
                Fertilizer = fertilizer, IsWet = nextWet, Version = checked(tile.Version + 1) };
        }
        var morning = entities.Soil.Select(AdvanceTile).ToImmutableArray();
        var soil = GiantCrop.FormGiantCrops(entities.Soil, morning, seeds, world.Calendar.DayId);
        return world with { Entities = entities with { Soil = soil } };
    }

    private void ApplySoilUpdates(ImmutableArray<SoilTile> tiles, MoistureCause cause)
    {
        var giants = ImmutableArray.CreateBuilder<SoilTile>();
        var growth = ImmutableArray.CreateBuilder<CropGrowthChange>();
        var withered = ImmutableArray.CreateBuilder<SoilTile>();
        var matured = ImmutableArray.CreateBuilder<SoilTile>();
        var changes = ImmutableArray.CreateBuilder<MoistureChange>();
        var expired = ImmutableArray.CreateBuilder<FertilizerRemoval>();
        foreach (var tile in tiles)
        {
            var key = (tile.LocationId, tile.Position);
            var before = _soil[key];
            if (before == tile) continue;
            _soil[key] = tile;
            if (before.Giant is null && tile.Giant != null) giants.Add(tile);
            if (tile.Crop is { IsWithered: true } && before.Crop is { IsWithered: false }) withered.Add(tile);
            else if (before.Crop != tile.Crop)
            {
                growth.Add(new(before, tile));
                if (tile.Crop is { IsMature: true } && before.Crop is { IsMature: false }) matured.Add(tile);
            }
            if (before.IsWet != tile.IsWet) changes.Add(new(before, tile));
            if (before.Fertilizer is not null && tile.Fertilizer is null) expired.Add(new(before, tile));
        }
        if (withered.Count > 0)
            Broadcast(Emit(new CropWithered(_calendar.DayId, withered.ToImmutable())));
        if (growth.Count > 0)
            Broadcast(Emit(new CropGrowthAdvanced(_calendar.DayId, growth.ToImmutable())));
        if (matured.Count > 0)
            Broadcast(Emit(new CropMatured(_calendar.DayId, matured.ToImmutable())));
        if (giants.Count > 0)
            Broadcast(Emit(new GiantCropFormed(_calendar.DayId, giants.ToImmutable())));
        if (expired.Count > 0)
            Broadcast(Emit(new FertilizerRemoved(null, FertilizerRemovalReason.SeasonChanged, expired.ToImmutable())));
        if (changes.Count > 0)
            Broadcast(Emit(new SoilMoistureChanged(_calendar.DayId, cause, changes.ToImmutable())));
    }
}
