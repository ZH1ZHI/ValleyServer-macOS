namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommandResult PlaceContainer(PlaceChest command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        var backpack = _inventories[InventoryModel.BackpackId(player.PlayerId)];
        if (backpack.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        if (command.SourceSlot < 0 || command.SourceSlot >= backpack.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        var stack = backpack.Slots[command.SourceSlot];
        if (stack is null) return Reject(ErrorCode.InsufficientItems);
        if (_itemDefinitions[stack.DefinitionId].ChestCapacity is not int capacity) return Reject(ErrorCode.NotPlaceable);
        var error = CheckPlacement(player, command.Position);
        if (error != ErrorCode.None) return Reject(error);
        if (backpack.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase, "Version range exhausted.");
        var chestId = Guid.NewGuid().ToString("N");
        var inventory = InventoryModel.EmptyInventory($"chest:{chestId}", capacity);
        var chest = new ChestState(chestId, player.LocationId, command.Position, inventory.Id,
            ReturnItem: stack with { Quantity = 1 });
        ItemStack? remaining = stack.Quantity == 1 ? null : stack with { Quantity = stack.Quantity - 1 };
        var updatedBackpack = backpack.ReplaceSlot(command.SourceSlot, remaining);

        _chests.Add(chest.Id, chest);
        _inventories.Add(inventory.Id, inventory);
        _occupancy.Add((chest.LocationId, chest.Position));
        _inventories[backpack.Id] = updatedBackpack;
        _revision++;
        Broadcast(Emit(new ChestPlaced(player.PlayerId, chest, inventory,
            new(backpack.Id, command.SourceSlot, stack, remaining), new(backpack.Id, backpack.Version, updatedBackpack.Version))));
        PublishSelection(player.PlayerId, backpack, updatedBackpack);
        return Applied();
    }

    private CommandResult RecolorChest(ChangeChestAppearance command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (command.ColorRgb is < 0 or > 0xFFFFFF) return Reject(ErrorCode.InvalidPayload);
        if (string.IsNullOrWhiteSpace(command.ChestId) || !_chests.TryGetValue(command.ChestId, out var chest))
            return Reject(ErrorCode.InvalidContainer);
        if (chest.Version != command.ExpectedChestVersion) return Reject(ErrorCode.StaleEntity);
        if (!CanReach(player, chest)) return Reject(ErrorCode.OutOfReach);
        if (_locks.TryGetValue(new(ResourceKind.Chest, chest.Id), out var lease))
        {
            if (lease.SessionId != command.SessionId) return Reject(ErrorCode.ContainerBusy);
            if (lease.LeaseId != command.ChestLeaseId) return Reject(ErrorCode.AccessDenied);
        }
        else if (command.ChestLeaseId.HasValue) return Reject(ErrorCode.AccessDenied);
        if (chest.ColorRgb == command.ColorRgb) return NoChange();
        if (chest.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);

        var updated = chest with { ColorRgb = command.ColorRgb, Version = chest.Version + 1 };
        _chests[chest.Id] = updated;
        _revision++;
        Broadcast(Emit(new ChestAppearanceChanged(player.PlayerId, chest, updated)));
        return Applied();
    }

    private CommandResult UseChestTool(HitChest command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (actor.MovementEpoch != command.ExpectedMovementEpoch) return Reject(ErrorCode.StaleUpdate);
        if (string.IsNullOrEmpty(command.ChestId) || !_chests.TryGetValue(command.ChestId, out var chest))
            return Reject(ErrorCode.InvalidContainer);
        if (chest.Version != command.ExpectedChestVersion) return Reject(ErrorCode.StaleEntity);
        if (!CanReach(actor, chest)) return Reject(ErrorCode.OutOfReach);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.ActiveSlot is not int held || held >= command.VisibleSlots ||
            bag.Slots[held] is not { DefinitionId: "tool", Instance.Durability: > 0 }) return Reject(ErrorCode.InvalidTool);
        var contents = _inventories[chest.InventoryId];
        if (contents.Slots.Any(s => s != null))
        {
            // A push starts at the reachable chest, ends exactly one tile farther along
            // the same axis and never uses a client-supplied destination.
            if (!command.AllowPush) return Reject(ErrorCode.PositionBlocked);
            var target = HitChest.PushTarget(actor.Position, chest.Position);
            if (Math.Abs(target.X - chest.Position.X) + Math.Abs(target.Y - chest.Position.Y) != 1)
                return Reject(ErrorCode.InvalidPayload);
            return MoveContainer(new(command.SessionId, chest.Id, target, chest.Version), push: true);
        }
        int slot = -1;
        for (int i = 0; i < Math.Min(command.VisibleSlots, bag.Slots.Length); i++)
        {
            if (CheckReturnSlot(bag, i, chest.ReturnItem!) != ErrorCode.None) continue;
            if (bag.Slots[i] != null) { slot = i; break; }
            if (slot < 0) slot = i;
        }
        if (slot < 0) return Reject(ErrorCode.InventoryFull);
        return RemoveContainer(new(command.SessionId, chest.Id, slot, chest.Version, contents.Version, bag.Version));
    }

    private CommandResult MoveContainer(MoveChest command, bool push = false)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.ChestId) || !_chests.TryGetValue(command.ChestId, out var chest)) return Reject(ErrorCode.InvalidContainer);
        if (chest.Version != command.ExpectedChestVersion) return Reject(ErrorCode.StaleEntity);
        if (!CanReach(player, chest)) return Reject(ErrorCode.OutOfReach);
        // A close is explicit, even for the requesting player. Never invalidate an active inventory UI silently.
        if (_locks.ContainsKey(new(ResourceKind.Chest, chest.Id))) return Reject(ErrorCode.ContainerBusy);
        if (InventoryLocked(chest.InventoryId)) return Reject(ErrorCode.ContainerBusy);
        if (chest.Position == command.Position) return NoChange();
        if (push && !_locations[player.LocationId].Contains(command.Position)) return Reject(ErrorCode.InvalidPayload);
        var error = push ? CheckVacant(player, command.Position) : CheckPlacement(player, command.Position);
        if (error != ErrorCode.None) return Reject(error);
        if (chest.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase, "Version range exhausted.");
        var moved = chest with { Position = command.Position, Version = chest.Version + 1 };

        _occupancy.Remove((chest.LocationId, chest.Position));
        _occupancy.Add((moved.LocationId, moved.Position));
        _chests[chest.Id] = moved;
        _revision++;
        Broadcast(Emit(new ChestMoved(player.PlayerId, chest, moved)));
        return Applied();
    }

    private CommandResult RemoveContainer(RemoveChest command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.ChestId) || !_chests.TryGetValue(command.ChestId, out var chest)) return Reject(ErrorCode.InvalidContainer);
        if (chest.Version != command.ExpectedChestVersion) return Reject(ErrorCode.StaleEntity);
        if (!CanReach(player, chest)) return Reject(ErrorCode.OutOfReach);
        if (_locks.ContainsKey(new(ResourceKind.Chest, chest.Id))) return Reject(ErrorCode.ContainerBusy);
        var inventory = _inventories[chest.InventoryId];
        var backpack = _inventories[InventoryModel.BackpackId(player.PlayerId)];
        if (inventory.Version != command.ExpectedChestInventoryVersion || backpack.Version != command.ExpectedBackpackVersion)
            return Reject(ErrorCode.StaleInventory);
        bool retained = MultipleEndpoints(chest);
        if (InventoryLocked(chest.InventoryId)) return Reject(ErrorCode.ContainerBusy);
        if (!retained && inventory.Slots.Any(s => s is not null)) return Reject(ErrorCode.ContainerNotEmpty);
        var error = CheckReturnSlot(backpack, command.TargetSlot, chest.ReturnItem!);
        if (error != ErrorCode.None) return Reject(error);
        if (chest.Version == long.MaxValue || backpack.Version == long.MaxValue || _revision == long.MaxValue)
            return Reject(ErrorCode.InvalidPhase, "Version range exhausted.");
        var target = backpack.Slots[command.TargetSlot];
        var combined = chest.ReturnItem! with { Quantity = (target?.Quantity ?? 0) + 1 };
        var updatedBackpack = backpack with { Version = backpack.Version + 1, Slots = backpack.Slots.SetItem(command.TargetSlot, combined) };

        _chests.Remove(chest.Id);
        if (!retained) _inventories.Remove(inventory.Id);
        _occupancy.Remove((chest.LocationId, chest.Position));
        _inventories[backpack.Id] = updatedBackpack;
        _revision++;
        Broadcast(Emit(new ChestRemoved(player.PlayerId, chest, inventory, chest.Version + 1,
            new(backpack.Id, command.TargetSlot, target, combined), new(backpack.Id, backpack.Version, updatedBackpack.Version), retained)));
        return Applied();
    }
}
