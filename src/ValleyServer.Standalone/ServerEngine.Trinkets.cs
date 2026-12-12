namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommandResult ModifyRing(long playerId, InventoryState bag, int index, int material, bool forge)
    {
        if (index < 0 || index >= bag.Slots.Length || index == material) return Reject(ErrorCode.InvalidSlot);
        if (bag.Slots[index] is not { Instance: { } ring } item || _itemDefinitions[item.DefinitionId].Equipment != EquipmentKind.Ring)
            return Reject(ErrorCode.InvalidObject);
        if (ring.Rune.HasValue == forge) return Reject(ErrorCode.InvalidPhase);
        if (!_itemDefinitions.TryGetValue("ore", out var ore) || !InventoryModel.SupportsResource(ore, 2))
            return Reject(ErrorCode.InvalidPayload);
        var flow = Guid.NewGuid();
        var result = ApplyItemFlow(forge ? ItemFlowKind.Consume : ItemFlowKind.Grant, flow, bag.Id, material,
            new("ore", forge ? 2 : 1), bag.Version, forge ? "ring:forge" : "ring:unforge");
        if (result.Kind != ResultKind.Applied) return result;
        var next = item with { Instance = ring with { Rune = forge ? RuneKind.Spark : null } };
        var updated = _inventories[bag.Id];
        _inventories[bag.Id] = updated with { Slots = updated.Slots.SetItem(index, next) };
        var change = new SlotChange(bag.Id, index, item, next);
        var version = new InventoryVersion(bag.Id, bag.Version, updated.Version);
        Broadcast(Emit(new ItemAttributesChanged(change, version)));
        Broadcast(Emit(forge ? new ItemForged(playerId, change, version, flow)
            : new ItemUnforged(playerId, change, version, flow)));
        return Applied();
    }

    // One recoverable unit at a time, sharing the health-depletion revision.
    private void RecordMineLoss(long id, Guid incident)
    {
        var player = _players[id];
        if (player.Lost != null) return;
        var bag = _inventories[InventoryModel.BackpackId(id)];
        if (bag.Version == long.MaxValue) return;
        for (int slot = 0; slot < bag.Slots.Length; slot++)
        {
            if (bag.Slots[slot] is not { Instance: null } item || ShippingState.Quote(item) <= 0
                || !InventoryModel.SupportsResource(_itemDefinitions[item.DefinitionId], 1)) continue;
            var lost = new LostItem(incident, Guid.NewGuid(), item with { Quantity = 1 }, _calendar.DayId);
            var next = bag.ReplaceSlot(slot, item.Quantity == 1 ? null : item with { Quantity = item.Quantity - 1 });
            var cost = new ItemFlow(lost.CostId, ItemFlowKind.Consume, $"lost:{incident:N}", lost.Item,
                new(bag.Id, slot, item, next.Slots[slot]), new(bag.Id, bag.Version, next.Version), _revision);
            _inventories[bag.Id] = next;
            _players[id] = player with { Lost = lost };
            _itemFlows = _itemFlows.Add(cost);
            _flowsById.Add(cost.OperationId, cost);
            Broadcast(Emit(new ItemsConsumed(cost)));
            PublishSelection(id, bag, next);
            Broadcast(Emit(new PlayerLossesApplied(new(id, incident, _wallet.GoldOwner(id), 0), false, lost)));
            return;
        }
    }

    private CommandResult RecoverItem(RecoverLostItems c, long id, InventoryState bag)
    {
        var p = _players[id];
        if (p.Lost is not { } lost || lost.CostId != c.CostId) return Reject(ErrorCode.StaleEntity);
        var grant = Guid.NewGuid();
        var result = ApplyItemFlow(ItemFlowKind.Grant, grant, bag.Id, c.TargetSlot, lost.Item, bag.Version,
            $"recovered:{lost.CostId:N}", lost.CostId);
        if (result.Kind != ResultKind.Applied) return result;
        _players[id] = p with { Lost = null };
        Broadcast(Emit(new ItemRecoveryCompleted(id, lost, grant)));
        return Applied();
    }
}
