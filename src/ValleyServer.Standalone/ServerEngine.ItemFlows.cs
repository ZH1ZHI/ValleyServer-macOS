using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private ImmutableList<ItemFlow> _itemFlows;
    private readonly Dictionary<Guid, ItemFlow> _flowsById;

    public Task<CommandResult> GrantItemsAsync(GrantItems c) => InvokeAsync(() =>
        ApplyItemFlow(ItemFlowKind.Grant, c.OperationId, c.InventoryId, c.Slot, c.Item, c.ExpectedVersion, c.Source));

    public Task<CommandResult> ConsumeItemsAsync(ConsumeItems c) => InvokeAsync(() =>
        ApplyItemFlow(ItemFlowKind.Consume, c.OperationId, c.InventoryId, c.Slot, c.Item, c.ExpectedVersion, c.Destination));

    private CommandResult ApplyItemFlow(ItemFlowKind kind, Guid id, string inventoryId, int slot,
        ItemStack item, long expectedVersion, string ruleReference, Guid? closedOperationId = null, long? shopDayId = null)
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (id == Guid.Empty || !ItemFlowModel.ValidReference(ruleReference) || string.IsNullOrWhiteSpace(inventoryId)
            || item is null || string.IsNullOrWhiteSpace(item.DefinitionId) || !Enum.IsDefined(item.Quality)
            || item.Instance is not null || item.Quantity < 1 || !_itemDefinitions.TryGetValue(item.DefinitionId, out var definition))
            return Reject(ErrorCode.InvalidPayload);
        if (_flowsById.TryGetValue(id, out var previous))
        {
            bool same = previous.Kind == kind && previous.RuleReference == ruleReference && previous.Item == item
                && previous.Change.InventoryId == inventoryId && previous.Change.Slot == slot && previous.InventoryVersion.Before == expectedVersion;
            return same ? NoChange() : Reject(ErrorCode.InvalidPayload, "Operation ID already used for a different request.");
        }
        if (!_inventories.TryGetValue(inventoryId, out var inventory)) return Reject(ErrorCode.InvalidContainer);
        if (inventory.Version != expectedVersion) return Reject(ErrorCode.StaleInventory);
        if (slot < 0 || slot >= inventory.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (ChestLocks.Any(l => _chests[l.Resource.Id].InventoryId == inventoryId)) return Reject(ErrorCode.ContainerBusy);
        if (_revision == long.MaxValue || inventory.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);

        var before = inventory.Slots[slot];
        if (before is not null && (before.DefinitionId != item.DefinitionId || before.Quality != item.Quality))
            return Reject(ErrorCode.IncompatibleStack);
        int count = before?.Quantity ?? 0;
        if (kind == ItemFlowKind.Grant && item.Quantity > definition.MaxStack - count) return Reject(ErrorCode.InventoryFull);
        if (kind == ItemFlowKind.Consume && item.Quantity > count) return Reject(ErrorCode.InsufficientItems);
        int remaining = kind == ItemFlowKind.Grant ? count + item.Quantity : count - item.Quantity;
        var after = remaining == 0 ? null : item with { Quantity = remaining,
            Instance = definition.IsInstance ? ItemInstance.Create(definition) : null };
        var updated = inventory.ReplaceSlot(slot, after);
        var flow = new ItemFlow(id, kind, ruleReference, item, new(inventoryId, slot, before, after),
            new(inventoryId, inventory.Version, updated.Version), _revision + 1,
            ClosedOperationId: closedOperationId, ShopDayId: shopDayId);

        _itemFlows = _itemFlows.Add(flow);
        _flowsById.Add(id, flow);
        _inventories[inventoryId] = updated;
        _revision++;
        Broadcast(Emit(kind == ItemFlowKind.Grant ? new ItemsGranted(flow) : new ItemsConsumed(flow)));
        if (inventory.ActiveSlot != updated.ActiveSlot)
            PublishSelection(_players.Keys.Single(id => InventoryModel.BackpackId(id) == inventoryId), inventory, updated);
        PublishFridge(inventory, updated, "rule");
        return Applied();
    }
}
