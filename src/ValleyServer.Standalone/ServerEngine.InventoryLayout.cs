using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> ResizeInventoryAsync(ResizeInventory command) => InvokeAsync(() =>
    {
        if (_phase != WorldPhase.Running) return Reject(_phase == WorldPhase.Stopping ? ErrorCode.ServerStopping : ErrorCode.InvalidPhase);
        if (!_players.ContainsKey(command.PlayerId)) return Reject(ErrorCode.InvalidContainer);
        return Resize(_inventories[InventoryModel.BackpackId(command.PlayerId)], command.Capacity, command.ExpectedInventoryVersion);
    });

    public Task<CommandResult> ResizeContainerAsync(ResizeContainer command) => InvokeAsync(() =>
    {
        if (_phase != WorldPhase.Running) return Reject(_phase == WorldPhase.Stopping ? ErrorCode.ServerStopping : ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.ChestId) || !_chests.TryGetValue(command.ChestId, out var chest)) return Reject(ErrorCode.InvalidContainer);
        if (command.ExpectedChestVersion != chest.Version) return Reject(ErrorCode.StaleEntity);
        if (MultipleEndpoints(chest) || InventoryLocked(chest.InventoryId)) return Reject(ErrorCode.ContainerBusy);
        return Resize(_inventories[chest.InventoryId], command.Capacity, command.ExpectedInventoryVersion, chest);
    });

    private CommandResult Resize(InventoryState inventory, int capacity, long expectedVersion, ChestState? chest = null)
    {
        if (capacity is < 1 or > 1024) return Reject(ErrorCode.InvalidPayload);
        if (inventory.Version != expectedVersion) return Reject(ErrorCode.StaleInventory);
        int previousCapacity = inventory.Slots.Length;
        if (capacity == previousCapacity) return NoChange();
        if (inventory.Slots.Skip(capacity).Any(slot => slot is not null)) return Reject(ErrorCode.InventoryFull, "Empty the removed slots first.");
        if (inventory.Version == long.MaxValue || chest?.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);

        var slots = inventory.Slots.ToBuilder();
        slots.Count = capacity;
        var resized = inventory with { Slots = slots.ToImmutable(), Version = inventory.Version + 1 };
        ContainerCapacityChanged? containerChange = null;
        if (chest is not null)
        {
            var packed = chest.ReturnItem!;
            var definition = ChestDefinitionForCapacity(packed.DefinitionId, capacity);
            var resizedChest = chest with { Version = chest.Version + 1, ReturnItem = packed with { DefinitionId = definition.Id } };
            _itemDefinitions.TryAdd(definition.Id, definition);
            _chests[chest.Id] = resizedChest;
            containerChange = new(chest, resizedChest, definition, previousCapacity, capacity);
        }
        _inventories[inventory.Id] = resized;
        _revision++;
        Broadcast(Emit(new InventoryCapacityChanged(new(inventory.Id, inventory.Version, resized.Version), previousCapacity, capacity)));
        if (containerChange is not null) Broadcast(Emit(containerChange));
        PublishFridge(inventory, resized, "resize");
        return Applied();
    }

    // The packed item must recreate this capacity without changing other copies of the base item.
    private ItemDefinition ChestDefinitionForCapacity(string itemId, int capacity)
    {
        var original = _itemDefinitions[_itemDefinitions[itemId].BaseChestId ?? itemId];
        if (original.ChestCapacity == capacity) return original;
        var existing = _itemDefinitions.Values.FirstOrDefault(d => d.BaseChestId == original.Id && d.ChestCapacity == capacity);
        if (existing is not null) return existing;
        string prefix = $"chest-capacity:{original.Id}:{capacity}";
        string id = prefix;
        for (int n = 1; _itemDefinitions.ContainsKey(id); n++) id = $"{prefix}:{n}";
        return new(id, $"{original.Name} ({capacity})", original.MaxStack, capacity, original.Id);
    }

    private CommandResult Reorder(ReorderBackpack command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != command.ExpectedVersion) return Reject(ErrorCode.StaleInventory);
        return ReorderSlots(actor, bag, command.Moves);
    }

    private CommandResult ReorderSlots(OnlinePlayer actor, InventoryState bag, ImmutableArray<StackMove> moves)
    {
        if (moves.IsDefaultOrEmpty || moves.Length > 2 * bag.Slots.Length)
            return Reject(ErrorCode.InvalidPayload);

        // Account for every withdrawal before applying any deposit. A swap cannot spend an
        // incoming item, and a split cannot spend the same source stack twice.
        var slots = bag.Slots.ToBuilder();
        foreach (var move in moves)
        {
            if (move.From < 0 || move.To < 0 || move.From >= slots.Count || move.To >= slots.Count)
                return Reject(ErrorCode.InvalidSlot);
            if (move.Quantity < 1 || move.From == move.To) return Reject(ErrorCode.InvalidPayload);
            if (slots[move.From] is not { } original || move.Quantity > original.Quantity)
                return Reject(ErrorCode.InsufficientItems);
            slots[move.From] = move.Quantity == original.Quantity ? null :
                original with { Quantity = original.Quantity - move.Quantity };
        }
        foreach (var move in moves)
        {
            var original = bag.Slots[move.From]!;
            var other = slots[move.To];
            if (other != null && (other.DefinitionId != original.DefinitionId || other.Quality != original.Quality ||
                other.Instance != null || original.Instance != null)) return Reject(ErrorCode.IncompatibleStack);
            int count = other?.Quantity ?? 0;
            if (move.Quantity > _itemDefinitions[original.DefinitionId].MaxStack - count) return Reject(ErrorCode.InventoryFull);
            slots[move.To] = original with { Quantity = count + move.Quantity };
        }
        if (slots.SequenceEqual(bag.Slots)) return NoChange();
        if (bag.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        int? selected = bag.ActiveSlot is int i && slots[i] != null ? i : null;
        var updated = bag with { Slots = slots.ToImmutable(), ActiveSlot = selected, Version = bag.Version + 1 };
        _inventories[bag.Id] = updated;
        _revision++;
        Broadcast(Emit(new InventorySorted(actor.PlayerId, updated, bag.Version)));
        if (bag.Id != InventoryModel.BackpackId(actor.PlayerId))
        {
            PublishFridge(bag, updated, "sort");
            return Applied();
        }
        if (selected is int held && bag.Slots[held] != updated.Slots[held])
        {
            InterruptCharge(actor.PlayerId, ToolPowerReason.SelectionChanged);
            Broadcast(Emit(new ActiveItemChanged(actor.PlayerId, held, held, updated.Slots[held],
                new(bag.Id, bag.Version, updated.Version))));
        }
        else PublishSelection(actor.PlayerId, bag, updated);
        return Applied();
    }

    private CommandResult Sort(SortInventory command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.InventoryId)) return Reject(ErrorCode.InvalidPayload);
        if (!CanAccessInventory(player, command.InventoryId, command.ChestLeaseId)) return Reject(ErrorCode.AccessDenied);
        var inventory = _inventories[command.InventoryId];
        if (inventory.Version != command.ExpectedInventoryVersion) return Reject(ErrorCode.StaleInventory);

        var sorted = ImmutableArray.CreateBuilder<ItemStack?>(inventory.Slots.Length);
        var groups = inventory.Slots.OfType<ItemStack>().GroupBy(s => (s.DefinitionId, s.Quality, s.Instance))
            .OrderBy(g => g.Key.DefinitionId, StringComparer.Ordinal).ThenBy(g => g.Key.Quality);
        foreach (var group in groups)
        {
            int limit = _itemDefinitions[group.Key.DefinitionId].MaxStack;
            long remaining = group.Sum(s => (long)s.Quantity);
            while (remaining > 0)
            {
                int quantity = (int)Math.Min(limit, remaining);
                sorted.Add(new(group.Key.DefinitionId, quantity, group.Key.Quality, group.Key.Instance));
                remaining -= quantity;
            }
        }
        sorted.Count = inventory.Slots.Length;
        var slots = sorted.MoveToImmutable();
        if (slots.SequenceEqual(inventory.Slots)) return NoChange();
        if (inventory.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        int? active = null;
        if (inventory.ActiveSlot is int index)
        {
            var held = inventory.Slots[index]!;
            active = Enumerable.Range(0, slots.Length).First(i => slots[i] is { } candidate
                && candidate.DefinitionId == held.DefinitionId && candidate.Quality == held.Quality && candidate.Instance == held.Instance);
        }
        var updated = inventory with { Slots = slots, Version = inventory.Version + 1, ActiveSlot = active };
        _inventories[inventory.Id] = updated;
        _revision++;
        Broadcast(Emit(new InventorySorted(player.PlayerId, updated, inventory.Version)));
        PublishSelection(player.PlayerId, inventory, updated);
        PublishFridge(inventory, updated, "sort");
        return Applied();
    }
}
