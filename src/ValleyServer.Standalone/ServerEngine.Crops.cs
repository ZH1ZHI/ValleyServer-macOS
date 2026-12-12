using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> ResolveCropDamageAsync(ResolveCropDamage command) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        if (!ItemFlowModel.ValidReference(command.Source) || command.ExpectedPlantingId == Guid.Empty)
            return Reject(ErrorCode.InvalidPayload);
        if (string.IsNullOrWhiteSpace(command.LocationId) || !_locations.TryGetValue(command.LocationId, out var location))
            return Reject(ErrorCode.InvalidLocation);
        if (!SoilTile.CanTill(location, command.Target)) return Reject(ErrorCode.InvalidPayload);
        var key = (command.LocationId, command.Target);
        if (!_soil.TryGetValue(key, out var tile)) return Reject(ErrorCode.InvalidSoil);
        if (command.ExpectedDayId != _calendar.DayId || tile.Version != command.ExpectedSoilVersion
            || tile.Crop?.ConsumptionId != command.ExpectedPlantingId) return Reject(ErrorCode.StaleEntity);
        if (tile.Giant != null || tile.Crop.IsWithered) return Reject(ErrorCode.InvalidCrop);

        var cleared = tile with { Crop = null, Version = tile.Version + 1 };
        _soil[key] = cleared;
        _revision++;
        Broadcast(Emit(new CropEaten(command.Source, _calendar.DayId, tile, cleared)));
        return Applied();
    });

    private CommandResult Harvest(HarvestCrop command, long playerId, SoilTile tile)
    {
        if (tile.Crop is not { } crop) return Reject(ErrorCode.InvalidCrop);
        if (!crop.IsMature) return Reject(ErrorCode.CropNotMature);
        var bag = _inventories[InventoryModel.BackpackId(playerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        var definition = _itemDefinitions[crop.SeedId].Crop!;
        ImmutableArray<SoilTile> members = tile.Giant is { } giant
            ? GiantCrop.Area(giant.Origin).Select(p => _soil[(tile.LocationId, p)]).ToImmutableArray() : [tile];
        bool fertilized = members.All(t => t.Crop!.FertilizedDays == t.Crop.GrowthDays);
        var produce = new ItemStack(definition.Id, tile.Giant == null ? definition.Yield : definition.GiantYield,
            fertilized ? ItemQuality.Silver : ItemQuality.Normal);
        var player = _players[playerId];
        string source = FormattableString.Invariant($"harvest:{tile.LocationId}:{tile.Position.X}:{tile.Position.Y}");
        var activity = PlanCollection(player, CollectionKind.Harvested, produce.DefinitionId, produce.Quantity, produce.Quality, source);
        if (activity is null) return Reject(ErrorCode.CapacityExceeded);
        var regrowth = definition.RegrowDays == 0 ? null : crop with
        {
            GrowthDays = 0, FertilizedDays = 0, Stage = definition.StageDays.Length - 1,
            MaturedDayId = null, LastHarvestDayId = _calendar.DayId
        };
        var updated = members.Select(t => t with { Version = t.Version + 1, Crop = regrowth, Giant = null }).ToImmutableArray();
        var id = Guid.NewGuid();
        var result = ApplyItemFlow(ItemFlowKind.Grant, id, bag.Id, command.TargetSlot, produce, bag.Version, source);
        if (result.Kind != ResultKind.Applied) return result;
        _players[playerId] = player with { Activity = activity.State };
        foreach (var next in updated) _soil[(next.LocationId, next.Position)] = next;
        if (tile.Giant is not null)
            Broadcast(Emit(new GiantCropHarvested(playerId, tile.Giant, members, updated, produce, id)));
        else
            Broadcast(Emit(new CropHarvested(playerId, tile, updated[0], produce, id)));
        if (regrowth != null) Broadcast(Emit(new CropRegrowthStarted(playerId, updated[0], definition.RegrowDays)));
        PublishActivity(activity);
        // Award once within the successful harvest transaction, independent of any
        // client prediction, quality or repeated interaction with the same tile.
        AwardSkill(playerId, SkillKind.Farming, definition.RegrowDays > 0 ? 9 : 8, source);
        return result;
    }
}
