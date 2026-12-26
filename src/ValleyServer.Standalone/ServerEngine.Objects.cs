namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly Dictionary<string, WorldObjectState> _objects;

    // Shared tile index rebuilt from validated chests, ordinary objects, trees, terrain resources and soil.
    private readonly HashSet<(string LocationId, Position Position)> _occupancy;

    private static bool CanReachPosition(OnlinePlayer player, Position position) => position.IsFinite
        && Math.Abs(player.Position.X - position.X) <= 1.5 && Math.Abs(player.Position.Y - position.Y) <= 1.5;

    private ErrorCode CheckTargetTile(OnlinePlayer player, Position destination)
    {
        if (!_locations[player.LocationId].Contains(destination) || destination.X != Math.Floor(destination.X)
            || destination.Y != Math.Floor(destination.Y)) return ErrorCode.InvalidPayload;
        if (!CanReachPosition(player, destination)) return ErrorCode.OutOfReach;
        return ErrorCode.None;
    }

    private ErrorCode CheckPlacement(OnlinePlayer player, Position destination)
    {
        var error = CheckTargetTile(player, destination);
        if (error != ErrorCode.None) return error;
        return CheckVacant(player, destination);
    }

    private ErrorCode CheckVacant(OnlinePlayer player, Position destination, bool standingTiles = false)
    {
        if (_occupancy.Contains((player.LocationId, destination)))
            return ErrorCode.PositionBlocked;
        if (_members[player.LocationId].Any(id => standingTiles
            ? _online[id].StandingTile() == destination
            : Math.Floor(_online[id].Position.X) == destination.X && Math.Floor(_online[id].Position.Y) == destination.Y)) return ErrorCode.PositionBlocked;
        return ErrorCode.None;
    }

    private ErrorCode CheckReturnSlot(InventoryState backpack, int slot, ItemStack returned)
    {
        if (slot < 0 || slot >= backpack.Slots.Length) return ErrorCode.InvalidSlot;
        var target = backpack.Slots[slot];
        if (target is null) return ErrorCode.None;
        if (target.DefinitionId != returned.DefinitionId || target.Quality != returned.Quality)
            return ErrorCode.IncompatibleStack;
        return target.Quantity >= _itemDefinitions[returned.DefinitionId].MaxStack ? ErrorCode.InventoryFull : ErrorCode.None;
    }

    private CommandResult PlaceWorldObject(PlaceObject command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        var bag = _inventories[InventoryModel.BackpackId(player.PlayerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        int slot = command.SourceSlot;
        if (slot < 0 || slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        var source = bag.Slots[slot];
        if (source is null) return Reject(ErrorCode.InsufficientItems);
        if (!_itemDefinitions[source.DefinitionId].PlaceableObject) return Reject(ErrorCode.NotPlaceable);
        var error = CheckPlacement(player, command.Position);
        if (error != ErrorCode.None) return Reject(error);
        if (bag.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);

        var definition = _itemDefinitions[source.DefinitionId];
        var cycle = definition.Machine is { } device && OutdoorCycle.Supports(device)
            ? OutdoorCycle.Start(device, _calendar.DayId) : null;
        if (cycle != null && player.LocationId != "Farm") return Reject(ErrorCode.InvalidLocation);
        if (cycle != null && !_itemDefinitions.ContainsKey(cycle.ProductId)) return Reject(ErrorCode.InvalidRecipe);
        if (definition.CrabPot && !Fishing.NearWater(_locations[player.LocationId], command.Position)) return Reject(ErrorCode.InvalidWaterSource);
        if (definition.Fixture is { } kind)
        {
            error = CheckFixturePlacement(player, kind, command.Position);
            if (error != ErrorCode.None) return Reject(error);
        }
        var obj = new WorldObjectState(Guid.NewGuid().ToString("N"), player.LocationId, command.Position,
            source with { Quantity = 1 }) {
                Machine = definition.Machine.HasValue ? new(true) { Cycle = cycle } : null,
                Fixture = definition.Fixture is { } fixture ? FixtureState.New(fixture) : null
            };
        var remainder = source.Quantity == 1 ? null : source with { Quantity = source.Quantity - 1 };
        var updated = bag.ReplaceSlot(slot, remainder);
        _objects.Add(obj.Id, obj);
        _occupancy.Add((obj.LocationId, obj.Position));
        _inventories[bag.Id] = updated;
        _revision++;
        Broadcast(Emit(new ObjectPlaced(player.PlayerId, obj, new(bag.Id, slot, source, remainder),
            new(bag.Id, bag.Version, updated.Version))));
        if (obj.Fixture?.Kind == FixtureKind.Furniture) Broadcast(Emit(new FurniturePlaced(player.PlayerId, obj)));
        else if (obj.Fixture != null) PublishBarrier(null, obj, "placed");
        PublishSelection(player.PlayerId, bag, updated);
        return Applied();
    }

    private CommandResult ChangeSignDisplay(SetSignDisplay command)
    {
        var error = CheckActor(command.SessionId, command.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (string.IsNullOrWhiteSpace(command.ObjectId) || !_objects.TryGetValue(command.ObjectId, out var sign) ||
            sign.ReturnItem.DefinitionId != "sign") return Reject(ErrorCode.InvalidObject);
        if (sign.Version != command.ExpectedObjectVersion) return Reject(ErrorCode.StaleEntity);
        if (sign.LocationId != actor.LocationId || !CanReachPosition(actor, sign.Position)) return Reject(ErrorCode.OutOfReach);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        SignDisplay? icon = null;
        if (command.SourceSlot is int slot)
        {
            if (bag.ActiveSlot != slot || bag.Slots[slot] is not { } item) return Reject(ErrorCode.InvalidSlot);
            icon = new(item.DefinitionId, item.Quality, item.Instance?.UpgradeLevel ?? 0);
        }
        if (icon == sign.Display) return NoChange();
        if (sign.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var updated = sign with { Version = sign.Version + 1, Display = icon };
        _objects[sign.Id] = updated;
        _revision++;
        Broadcast(Emit(new SignDisplayChanged(actor.PlayerId, sign, updated)));
        return Applied();
    }

    private CommandResult RemoveWorldObject(RemoveObject command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.ObjectId) || !_objects.TryGetValue(command.ObjectId, out var obj))
            return Reject(ErrorCode.InvalidObject);
        if (obj.Version != command.ExpectedObjectVersion) return Reject(ErrorCode.StaleEntity);
        if (obj.LocationId != player.LocationId || !CanReachPosition(player, obj.Position)) return Reject(ErrorCode.OutOfReach);
        var bag = _inventories[InventoryModel.BackpackId(player.PlayerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        if (obj.Machine?.Batch != null || obj.Machine?.Cycle?.Ready == true || obj.Pot != null ||
            _locks.ContainsKey(new(ResourceKind.Object, obj.Id))) return Reject(ErrorCode.ResourceBusy);
        int slot = command.TargetSlot;
        var error = CheckReturnSlot(bag, slot, obj.ReturnItem);
        if (error != ErrorCode.None) return Reject(error);
        if (obj.Version == long.MaxValue || bag.Version == long.MaxValue || _revision == long.MaxValue)
            return Reject(ErrorCode.InvalidPhase);

        var target = bag.Slots[slot];
        var combined = obj.ReturnItem with { Quantity = (target?.Quantity ?? 0) + 1 };
        var updated = bag with { Slots = bag.Slots.SetItem(slot, combined), Version = bag.Version + 1 };
        _objects.Remove(obj.Id);
        _occupancy.Remove((obj.LocationId, obj.Position));
        _inventories[bag.Id] = updated;
        _revision++;
        Broadcast(Emit(new ObjectRemoved(player.PlayerId, obj, obj.Version + 1, new(bag.Id, slot, target, combined),
            new(bag.Id, bag.Version, updated.Version))));
        if (obj.Fixture?.Kind == FixtureKind.Furniture) Broadcast(Emit(new FurnitureRemoved(player.PlayerId, obj)));
        else if (obj.Fixture != null) PublishBarrier(obj, null, "removed");
        return Applied();
    }
}
