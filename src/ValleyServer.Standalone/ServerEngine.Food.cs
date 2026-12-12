namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    // Animation requests can refer only to an already held item. Resolve the
    // buff version and test the selection in the same turn as the consumption.
    public Task<bool> ConsumeHeldFoodAsync(Guid sessionId, long epoch, int slot, string definitionId,
        ItemQuality quality, long bagVersion, long vitalsVersion) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var actor) || actor.MovementEpoch != epoch) return false;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.ActiveSlot != slot || bag.Slots[slot] is not { } held ||
            held.DefinitionId != definitionId || held.Quality != quality) return false;
        return Dispatch(new ConsumeFood(sessionId, slot, bagVersion, vitalsVersion, actor.BuffVersion)).Kind == ResultKind.Applied;
    });

    private CommandResult Eat(ConsumeFood command)
    {
        if (!TryPlayer(command.SessionId, out var online)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        var player = _players[online.PlayerId];
        var bag = _inventories[InventoryModel.BackpackId(player.Id)];
        var before = player.Vitals!;
        if (command.ExpectedBackpackVersion != bag.Version) return Reject(ErrorCode.StaleInventory);
        if (command.ExpectedVitalsVersion != before.Version || command.ExpectedBuffVersion != online.BuffVersion)
            return Reject(ErrorCode.StaleEntity);
        int slot = command.SourceSlot;
        if (slot < 0 || slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        var stack = bag.Slots[slot];
        if (stack is null) return Reject(ErrorCode.InsufficientItems);
        if (_itemDefinitions[stack.DefinitionId].Food is not { } effect) return Reject(ErrorCode.NotEdible);

        string source = $"food:{stack.DefinitionId}";
        int health = Math.Min(effect.Health, before.MaxHealth - before.Health);
        decimal stamina = Math.Min(effect.Stamina, before.MaxStamina - before.Stamina);
        bool restore = health > 0 || stamina > 0;
        PlayerBuff? previous = null, changed = null;
        if (effect.Buff is { } bonus)
        {
            online.Buffs.TryGetValue(bonus.Id, out previous);
            var planned = PlanBuff(bonus.Id, bonus.Strength, bonus.DurationSteps, source, previous);
            if (planned != previous) changed = planned;
        }
        if (!restore && changed is null) return NoChange();
        if (_revision == long.MaxValue || bag.Version == long.MaxValue || (restore && before.Version == long.MaxValue)
            || (changed is not null && online.BuffVersion == long.MaxValue)) return Reject(ErrorCode.InvalidPhase);

        var change = PlanCollection(player, CollectionKind.Eaten, stack.DefinitionId, 1, stack.Quality, source);
        if (change is null) return Reject(ErrorCode.CapacityExceeded);
        var after = restore ? before with { Health = before.Health + health, Stamina = before.Stamina + stamina,
            Version = before.Version + 1 } : before;
        var consumed = stack with { Quantity = 1 };
        var remainder = stack.Quantity == 1 ? null : stack with { Quantity = stack.Quantity - 1 };
        var updated = bag.ReplaceSlot(slot, remainder);
        var flow = new ItemFlow(Guid.NewGuid(), ItemFlowKind.Consume, source, consumed,
            new(bag.Id, slot, stack, remainder), new(bag.Id, bag.Version, updated.Version), _revision + 1);

        _inventories[bag.Id] = updated;
        _players[player.Id] = player with { Vitals = after, Activity = change.State };
        _itemFlows = _itemFlows.Add(flow);
        _flowsById.Add(flow.OperationId, flow);
        _revision++;
        if (changed is not null) CommitBuff(online, previous, changed);
        Broadcast(Emit(new ItemsConsumed(flow)));
        PublishSelection(player.Id, bag, updated);
        if (health > 0) PublishHealth(player.Id, before, after, effect.Health, source);
        if (stamina > 0) PublishStamina(player.Id, before, after, effect.Stamina, source);
        Broadcast(Emit(new FoodConsumed(player.Id, flow.OperationId, consumed, health, stamina, changed)));
        PublishActivity(change);
        return Applied();
    }
}
