namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> ChangeItemAttributesAsync(ChangeItemAttributes command) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.InventoryId) || !_inventories.TryGetValue(command.InventoryId, out var inventory))
            return Reject(ErrorCode.InvalidContainer);
        if (inventory.Version != command.ExpectedVersion) return Reject(ErrorCode.StaleInventory);
        if (ChestLocks.Any(l => _chests[l.Resource.Id].InventoryId == inventory.Id)) return Reject(ErrorCode.ContainerBusy);
        if (command.Slot < 0 || command.Slot >= inventory.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        var before = inventory.Slots[command.Slot];
        if (before is null) return Reject(ErrorCode.InsufficientItems);
        if (!Enum.IsDefined(command.Quality) || command.UpgradeLevel is < 0 or > 10 || command.Durability is < 0 or > 100)
            return Reject(ErrorCode.InvalidPayload);
        var instance = before.Instance;
        if (command.UpgradeLevel.HasValue || command.Durability.HasValue)
        {
            if (instance is null) return Reject(ErrorCode.InvalidPayload);
            instance = instance with { UpgradeLevel = command.UpgradeLevel ?? instance.UpgradeLevel,
                Durability = command.Durability ?? instance.Durability };
        }
        if (instance != null && !instance.ValidCharge(_itemDefinitions[before.DefinitionId]))
            return Reject(ErrorCode.InvalidPayload);
        var after = before with { Quality = command.Quality, Instance = instance };
        if (after == before) return NoChange();
        if (_revision == long.MaxValue || inventory.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var updated = inventory with { Version = inventory.Version + 1, Slots = inventory.Slots.SetItem(command.Slot, after) };
        _inventories[inventory.Id] = updated;
        _revision++;
        if (inventory.ActiveSlot == command.Slot)
            InterruptCharge(_players.Keys.Single(id => InventoryModel.BackpackId(id) == inventory.Id), ToolPowerReason.AttributesChanged);
        Broadcast(Emit(new ItemAttributesChanged(new(inventory.Id, command.Slot, before, after),
            new(inventory.Id, inventory.Version, updated.Version))));
        PublishFridge(inventory, updated, "rule");
        return Applied();
    });

    private CommandResult ChangeEquipment(Guid session, int index, EquipmentSlot slot, long version, bool equip)
    {
        if (!TryPlayer(session, out var online)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        var player = _players[online.PlayerId];
        var bag = _inventories[InventoryModel.BackpackId(player.Id)];
        if (bag.Version != version) return Reject(ErrorCode.StaleInventory);
        if (!Enum.IsDefined(slot) || index < 0 || index >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        var incoming = bag.Slots[index];
        player.Equipment.TryGetValue(slot, out var outgoing);
        if (equip)
        {
            if (incoming is null) return Reject(ErrorCode.InsufficientItems);
            if (!EquipmentModel.Fits(_itemDefinitions[incoming.DefinitionId].Equipment, slot)) return Reject(ErrorCode.InvalidSlot);
        }
        else
        {
            if (outgoing is null) return NoChange();
            if (incoming is not null) return Reject(ErrorCode.InventoryFull);
        }
        if (_revision == long.MaxValue || version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var equipment = incoming is null ? player.Equipment.Remove(slot) : player.Equipment.SetItem(slot, incoming);
        var updated = bag with { Slots = bag.Slots.SetItem(index, outgoing), Version = version + 1,
            ActiveSlot = bag.ActiveSlot == index ? null : bag.ActiveSlot };
        _players[player.Id] = player with { Equipment = equipment };
        _inventories[bag.Id] = updated;
        _revision++;
        Broadcast(Emit(new EquipmentChanged(player.Id, slot, outgoing, incoming,
            new(bag.Id, index, incoming, outgoing), new(bag.Id, version, updated.Version))));
        if (player.TrinketPower != _players[player.Id].TrinketPower)
            Broadcast(Emit(new TrinketEffectChanged(player.Id, player.TrinketPower, _players[player.Id].TrinketPower)));
        PublishSelection(player.Id, bag, updated);
        return Applied();
    }

    private CommandResult SelectItem(SelectActiveItem command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        var bag = _inventories[InventoryModel.BackpackId(player.PlayerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        if (command.Slot is int slot)
        {
            if (slot < 0 || slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
            if (bag.Slots[slot] is null) return Reject(ErrorCode.InsufficientItems);
        }
        if (bag.ActiveSlot == command.Slot) return NoChange();
        if (_revision == long.MaxValue || bag.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var updated = bag with { ActiveSlot = command.Slot, Version = bag.Version + 1 };
        _inventories[bag.Id] = updated;
        _revision++;
        PublishSelection(player.PlayerId, bag, updated);
        return Applied();
    }

    private void PublishSelection(long playerId, InventoryState before, InventoryState after)
    {
        if (before.ActiveSlot == after.ActiveSlot) return;
        InterruptCharge(playerId, ToolPowerReason.SelectionChanged);
        Broadcast(Emit(new ActiveItemChanged(playerId, before.ActiveSlot, after.ActiveSlot,
            after.ActiveSlot is int index ? after.Slots[index] : null, new(before.Id, before.Version, after.Version))));
    }
}
