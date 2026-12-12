namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommandResult ManagePond(long id, BuildingState building, PondCommand c)
    {
        if (building.Kind != BuildingKind.Pond) return Reject(ErrorCode.InvalidObject);
        var bag = _inventories[InventoryModel.BackpackId(id)];
        if (bag.Version != c.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        if (c.Slot < 0 || c.Slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        var pond = building.Pond;
        var flowId = Guid.NewGuid();
        CommandResult result;
        string reason;
        switch (c)
        {
            case StockFishPond:
                if (bag.Slots[c.Slot] is not { Quality: ItemQuality.Normal } fish || !FishPondState.Available(fish.DefinitionId, _itemDefinitions))
                    return Reject(ErrorCode.InvalidPayload);
                if (pond != null && pond.Species != fish.DefinitionId) return Reject(ErrorCode.IncompatibleStack);
                if (pond != null && pond.Count >= pond.Capacity(building.Level)) return Reject(ErrorCode.CapacityExceeded);
                pond = pond == null ? new(fish.DefinitionId, 1) : pond with { Count = pond.Count + 1 };
                if (!pond.Expanded && pond.Count == 2) pond = pond with { Request = FishPondState.Goal };
                result = ConsumeResource(id, c.Slot, bag.Version, fish.DefinitionId, 1, "pond:stock", out flowId);
                reason = "stock";
                break;
            case SubmitFishPondItem submit:
                if (pond?.Request is not { } goal) return Reject(ErrorCode.InvalidPhase);
                if (submit.Quantity < 1 || submit.Quantity > goal.Required - goal.Supplied) return Reject(ErrorCode.InvalidPayload);
                int amount = goal.Supplied + submit.Quantity;
                pond = amount == goal.Required ? pond with { Expanded = true, Request = null }
                    : pond with { Request = goal with { Supplied = amount } };
                result = ConsumeResource(id, c.Slot, bag.Version, goal.ItemId, submit.Quantity, "pond:request", out flowId);
                reason = "request";
                break;
            case CollectPondProduce:
                if (pond?.Produce is not { } product) return Reject(ErrorCode.InvalidPhase);
                result = ApplyItemFlow(ItemFlowKind.Grant, flowId, bag.Id, c.Slot, product.Item, bag.Version, "pond:produce");
                pond = pond with { Produce = null };
                reason = "collected";
                break;
            case RemovePondFish:
                if (pond == null) return Reject(ErrorCode.InvalidPhase);
                if (pond.Count == 1 && pond.Produce != null) return Reject(ErrorCode.ContainerNotEmpty);
                if (pond.Request?.Supplied > 0) return Reject(ErrorCode.ResourceBusy);
                result = ApplyItemFlow(ItemFlowKind.Grant, flowId, bag.Id, c.Slot, new(pond.Species, 1), bag.Version, "pond:fish");
                pond = pond.Count == 1 ? null : pond with { Count = pond.Count - 1, Request = null };
                reason = "removed";
                break;
            default: return Reject(ErrorCode.InvalidPayload);
        }
        if (result.Kind != ResultKind.Applied) return result;
        var next = building with { Version = building.Version + 1, Pond = pond };
        _buildings[building.Id] = next;
        var change = new BuildingChange(building, next);
        if (reason != "request") Broadcast(Emit(new FishPondStockChanged(change, reason, id, flowId)));
        if (building.Pond?.Request != pond?.Request) Broadcast(Emit(new FishPondRequestChanged(change, id, flowId)));
        return result;
    }
}
