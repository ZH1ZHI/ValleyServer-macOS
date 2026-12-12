namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly Dictionary<string, WorldDropState> _drops;

    public Task<bool> PickUpStackAsync(Guid sessionId, string dropId, long expectedVersion, int visibleSlots) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var actor) || string.IsNullOrEmpty(dropId) ||
            !_drops.TryGetValue(dropId, out var drop) || drop.Version != expectedVersion) return false;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        int slot = FindReceiveSlot(bag, drop.Item, visibleSlots);
        return slot >= 0 && Dispatch(new PickUpDrop(sessionId, dropId, slot, drop.Item.Quantity, expectedVersion, bag.Version))
            .Kind == ResultKind.Applied;
    });

    private CommandResult Discard(DropItems command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        var backpack = _inventories[InventoryModel.BackpackId(player.PlayerId)];
        if (backpack.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        if (command.SourceSlot < 0 || command.SourceSlot >= backpack.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (command.Quantity <= 0) return Reject(ErrorCode.InvalidPayload);
        var source = backpack.Slots[command.SourceSlot];
        if (source is null || source.Quantity < command.Quantity) return Reject(ErrorCode.InsufficientItems);
        if (_drops.Count >= _options.MaxWorldDrops) return Reject(ErrorCode.CapacityExceeded);
        if (backpack.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var drop = new WorldDropState(Guid.NewGuid().ToString("N"), player.LocationId, player.Position,
            source with { Quantity = command.Quantity }, player.PlayerId,
            ExpiresAtStep: _calendar.Step + DropTime.LifetimeSteps);
        ItemStack? remainder = source.Quantity == command.Quantity ? null : source with { Quantity = source.Quantity - command.Quantity };
        var updated = backpack.ReplaceSlot(command.SourceSlot, remainder);

        _drops.Add(drop.Id, drop);
        _inventories[backpack.Id] = updated;
        _revision++;
        Broadcast(Emit(new ItemsDiscarded(player.PlayerId, drop.Id,
            new(backpack.Id, command.SourceSlot, source, remainder), new(backpack.Id, backpack.Version, updated.Version))));
        Broadcast(Emit(new WorldDropSpawned(drop)));
        PublishSelection(player.PlayerId, backpack, updated);
        return Applied();
    }

    private CommandResult PickUp(PickUpDrop command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.DropId) || !_drops.TryGetValue(command.DropId, out var drop)) return Reject(ErrorCode.InvalidDrop);
        if (drop.Version != command.ExpectedDropVersion) return Reject(ErrorCode.StaleEntity);
        if (drop.Claim is { } claim && claim.PlayerId != player.PlayerId) return Reject(ErrorCode.AccessDenied);
        if (drop.LocationId != player.LocationId || !CanReachPosition(player, drop.Position)) return Reject(ErrorCode.OutOfReach);
        var backpack = _inventories[InventoryModel.BackpackId(player.PlayerId)];
        if (backpack.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        if (command.TargetSlot < 0 || command.TargetSlot >= backpack.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (command.Quantity <= 0) return Reject(ErrorCode.InvalidPayload);
        if (command.Quantity > drop.Item.Quantity) return Reject(ErrorCode.InsufficientItems);
        var target = backpack.Slots[command.TargetSlot];
        if (target is not null && (target.DefinitionId != drop.Item.DefinitionId || target.Quality != drop.Item.Quality))
            return Reject(ErrorCode.IncompatibleStack);
        if (command.Quantity > _itemDefinitions[drop.Item.DefinitionId].MaxStack - (target?.Quantity ?? 0))
            return Reject(ErrorCode.InventoryFull);
        if ((drop.Claim is not null && command.Quantity < drop.Item.Quantity && drop.Version >= long.MaxValue - 1)
            || drop.Version == long.MaxValue || backpack.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var received = drop.Item with { Quantity = (target?.Quantity ?? 0) + command.Quantity };
        var updated = backpack with { Version = backpack.Version + 1, Slots = backpack.Slots.SetItem(command.TargetSlot, received) };
        WorldDropState? remaining = command.Quantity == drop.Item.Quantity ? null
            : drop with { Version = drop.Version + 1, Item = drop.Item with { Quantity = drop.Item.Quantity - command.Quantity } };

        if (remaining is null) _drops.Remove(drop.Id);
        else _drops[drop.Id] = remaining;
        _inventories[backpack.Id] = updated;
        _revision++;
        Broadcast(Emit(new WorldDropPickedUp(player.PlayerId, command.Quantity, drop, remaining,
            new(backpack.Id, command.TargetSlot, target, received), new(backpack.Id, backpack.Version, updated.Version))));
        return Applied();
    }

    private CommandResult ChangeClaim(SetDropClaim command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.DropId) || !_drops.TryGetValue(command.DropId, out var drop)) return Reject(ErrorCode.InvalidDrop);
        if (drop.Version != command.ExpectedDropVersion) return Reject(ErrorCode.StaleEntity);
        if (drop.Claim is { } current && current.PlayerId != player.PlayerId) return Reject(ErrorCode.AccessDenied);
        if (command.Claim && (player.LocationId != drop.LocationId || !CanReachPosition(player, drop.Position))) return Reject(ErrorCode.OutOfReach);
        if (command.Claim == (drop.Claim is not null)) return NoChange();
        if (_revision == long.MaxValue || drop.Version == long.MaxValue || (command.Claim && drop.Version == long.MaxValue - 1))
            return Reject(ErrorCode.InvalidPhase);
        DropClaim? claim = command.Claim ? new(player.PlayerId, Math.Min(drop.ExpiresAtStep, _calendar.Step + DropTime.ClaimSteps)) : null;
        _revision++;
        UpdateClaim(drop, claim, command.Claim ? DropClaimReason.Claimed : DropClaimReason.Released);
        return Applied();
    }

    private void UpdateClaim(WorldDropState drop, DropClaim? claim, DropClaimReason reason)
    {
        var after = drop with { Version = drop.Version + 1, Claim = claim };
        _drops[drop.Id] = after;
        Broadcast(Emit(new WorldDropClaimChanged(drop, after, reason)));
    }

    private void AdvanceDropDeadlines()
    {
        long step = _calendar.Step;
        // Part of the clock step's revision. Expiration wins coincident deadlines.
        foreach (var drop in _drops.Values.Where(d => d.ExpiresAtStep <= step || d.Claim?.UntilStep <= step)
            .OrderBy(d => d.Id, StringComparer.Ordinal).ToArray())
        {
            if (drop.ExpiresAtStep <= step) RemoveDrop(drop, DropRemovalReason.Expired);
            else UpdateClaim(drop, null, DropClaimReason.TimedOut);
        }
    }

    public Task<CommandResult> MoveWorldDropAsync(MoveWorldDrop command) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.DropId) || !_drops.TryGetValue(command.DropId, out var drop))
            return Reject(ErrorCode.InvalidDrop);
        if (drop.Version != command.ExpectedDropVersion) return Reject(ErrorCode.StaleEntity);
        if (!_locations[drop.LocationId].Contains(command.Position)) return Reject(ErrorCode.InvalidPayload);
        if (drop.Position == command.Position) return NoChange();
        // Reserve one additional version for releasing an active claim.
        if (_revision == long.MaxValue || drop.Version == long.MaxValue
            || (drop.Claim is not null && drop.Version == long.MaxValue - 1)) return Reject(ErrorCode.InvalidPhase);

        var moved = drop with { Position = command.Position, Version = drop.Version + 1 };
        _drops[drop.Id] = moved;
        _revision++;
        Broadcast(Emit(new WorldDropPositionChanged(drop, moved)));
        return Applied();
    });

    public Task<CommandResult> CleanupDropAsync(CleanupDrop command) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.TransitionPending) return Reject(ErrorCode.InvalidPhase);
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (string.IsNullOrWhiteSpace(command.DropId) || !_drops.TryGetValue(command.DropId, out var drop)) return Reject(ErrorCode.InvalidDrop);
        if (drop.Version != command.ExpectedDropVersion) return Reject(ErrorCode.StaleEntity);
        if (_revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        _revision++;
        RemoveDrop(drop, DropRemovalReason.Cleanup);
        return Applied();
    });

    private void RemoveDrop(WorldDropState drop, DropRemovalReason reason)
    {
        _drops.Remove(drop.Id);
        Broadcast(Emit(new WorldDropRemoved(drop, reason)));
    }
}
