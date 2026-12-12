namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommandResult ChangeSoil(SoilAction command)
    {
        var (sessionId, target, epoch, version) = command;
        if (!TryPlayer(sessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running || actor.Power is not null || _revision == long.MaxValue)
            return Reject(ErrorCode.InvalidPhase);
        if (actor.MovementEpoch != epoch) return Reject(ErrorCode.StaleUpdate);
        var error = CheckTargetTile(actor, target);
        if (error != ErrorCode.None) return Reject(error);
        var key = (actor.LocationId, target);
        if (!_soil.TryGetValue(key, out var tile)) return Reject(ErrorCode.InvalidSoil);
        if (tile.Version != version) return Reject(ErrorCode.StaleEntity);
        if (tile.Giant != null && command is not HarvestCrop) return Reject(ErrorCode.CropPresent);
        if (command is RemoveCrop)
        {
            if (tile.Crop is null) return Reject(ErrorCode.InvalidCrop);
            var empty = tile with { Version = version + 1, Crop = null };
            _soil[key] = empty;
            _revision++;
            Broadcast(Emit(new CropRemoved(actor.PlayerId, tile, empty)));
            return Applied();
        }
        if (command is HarvestCrop harvest) return Harvest(harvest, actor.PlayerId, tile);
        if (command is RemoveFertilizer)
        {
            if (tile.Fertilizer is null) return NoChange();
            var cleared = tile with { Version = version + 1, Fertilizer = null };
            _soil[key] = cleared;
            _revision++;
            Broadcast(Emit(new FertilizerRemoved(actor.PlayerId, FertilizerRemovalReason.Manual, [new(tile, cleared)])));
            return Applied();
        }

        if (command is not SoilItemAction apply) return Reject(ErrorCode.InvalidPayload);
        if (apply is PlantCrop && tile.Crop is not null) return Reject(ErrorCode.CropPresent);
        if (apply is ApplyFertilizer && tile.Fertilizer is not null) return Reject(ErrorCode.AlreadyFertilized);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != apply.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        int slot = apply.SourceSlot;
        if (slot < 0 || slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (bag.Slots[slot] is not { } stack) return Reject(ErrorCode.InsufficientItems);
        var definition = _itemDefinitions[stack.DefinitionId];
        var id = Guid.NewGuid();
        SoilTile next;
        string destination;
        if (apply is PlantCrop)
        {
            if (definition.Crop is not { } crop) return Reject(ErrorCode.InvalidSeed);
            if (!crop.InSeason(_calendar.DayId)) return Reject(ErrorCode.OutOfSeason);
            next = tile with { Version = version + 1,
                Crop = new(stack.DefinitionId, crop.Id, actor.PlayerId, id, _calendar.DayId, 0, 0, 0, null) };
            destination = CropState.Destination(tile);
        }
        else if (apply is ApplyFertilizer)
        {
            if (definition.Fertilizer is not { } kind) return Reject(ErrorCode.InvalidFertilizer);
            next = tile with { Version = version + 1,
                Fertilizer = new(stack.DefinitionId, kind, _calendar.DayId, actor.PlayerId, id) };
            destination = FertilizerState.Destination(tile);
        }
        else return Reject(ErrorCode.InvalidPayload);

        // Consumption owns the revision, inventory update and selection change.
        var result = ApplyItemFlow(ItemFlowKind.Consume, id, bag.Id, slot, stack with { Quantity = 1 }, bag.Version, destination);
        if (result.Kind != ResultKind.Applied) return result;
        _soil[key] = next;
        Broadcast(Emit(apply is PlantCrop ? new CropPlanted(actor.PlayerId, tile, next)
            : new FertilizerApplied(actor.PlayerId, tile, next)));
        return result;
    }
}
