namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public async Task<bool> ApplyFarmInputAsync(Guid sessionId, long epoch, Position target, long soilVersion,
        string itemId, int visibleSlots) =>
        (await ExecuteAsync(new CultivateFarm(sessionId, epoch, FarmOperation.ApplyItem,
            [new(target, soilVersion)], visibleSlots, itemId))).Kind == ResultKind.Applied;

    public async Task<bool> HarvestFarmAsync(Guid sessionId, long epoch, Position target, long soilVersion,
        int visibleSlots) =>
        (await ExecuteAsync(new CultivateFarm(sessionId, epoch, FarmOperation.Harvest,
            [new(target, soilVersion)], visibleSlots))).Kind == ResultKind.Applied;

    private CommandResult Cultivate(CultivateFarm command)
    {
        var (session, epoch, operation, targets, visible, itemId) = command;
        if (!TryPlayer(session, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (actor.LocationId is not ("Farm" or "Greenhouse")) return Reject(ErrorCode.InvalidLocation);
        if (targets.IsDefaultOrEmpty || targets.Length > FarmToolEdit.MaxTargets || visible <= 0 ||
            !Enum.IsDefined(operation) || (operation == FarmOperation.ApplyItem) != (itemId != null))
            return Reject(ErrorCode.InvalidPayload);
        ItemDefinition? input = null;
        if (itemId != null && (!_itemDefinitions.TryGetValue(itemId, out input) ||
            input.Crop == null && input.Fertilizer == null)) return Reject(ErrorCode.InvalidPayload);

        var player = _players[actor.PlayerId];
        var bag = _inventories[InventoryModel.BackpackId(player.Id)];
        int count = Math.Min(visible, bag.Slots.Length);
        if (operation == FarmOperation.Scythe && (bag.ActiveSlot is not int held || held >= count ||
            bag.Slots[held] is not { DefinitionId: "scythe", Instance.Durability: > 0 }))
            return Reject(ErrorCode.InvalidTool);
        var plans = new List<SoilPlan>(targets.Length);
        var visited = new HashSet<Position>();
        foreach (var (target, version) in targets)
        {
            if (!visited.Add(target)) return Reject(ErrorCode.InvalidPayload);
            if (!_soil.TryGetValue((actor.LocationId, target), out var tile)) return Reject(ErrorCode.InvalidSoil);
            if (tile.Giant != null) return Reject(ErrorCode.InvalidCrop);
            SoilAction request;
            if (input != null)
            {
                int slot = bag.ActiveSlot is int index && index < count && bag.Slots[index]?.DefinitionId == itemId
                    ? index : Enumerable.Range(0, count).FirstOrDefault(i => bag.Slots[i]?.DefinitionId == itemId, -1);
                if (slot < 0) return Reject(ErrorCode.InsufficientItems);
                request = input.Crop != null
                    ? new PlantCrop(session, target, slot, bag.Version, epoch, version)
                    : new ApplyFertilizer(session, target, slot, bag.Version, epoch, version);
            }
            else if (operation is FarmOperation.Harvest or FarmOperation.Scythe)
            {
                if (tile.Crop is not { } crop || operation == FarmOperation.Scythe &&
                    crop.SeedId is not ("seed-477" or "seed-483" or "seed-273" or "seed-885"))
                    return Reject(ErrorCode.InvalidCrop);
                var definition = _itemDefinitions[crop.SeedId].Crop!;
                int slot = FindReceiveSlot(bag, new(crop.CropId, definition.Yield, crop.HarvestQuality), count);
                if (slot < 0) return Reject(ErrorCode.InventoryFull);
                request = new HarvestCrop(session, target, slot, bag.Version, epoch, version);
            }
            else request = new RemoveFertilizer(session, target, epoch, version);

            var result = PlanSoil(request, actor, player, bag, _revision + plans.Count, out var plan);
            if (result.Kind == ResultKind.Rejected) return result;
            if (plan == null) continue;
            if (plan.Flow != null) bag = plan.Flow.After;
            if (plan.Collection != null) player = player with { Activity = plan.Collection.State };
            plans.Add(plan);
        }

        // Keep per-tile ledger revisions in wire order. No other command can
        // interleave and a failure above leaves no debits or partial harvest.
        foreach (var plan in plans) CommitSoil(plan);
        return plans.Count > 0 ? Applied() : NoChange();
    }

    private int FindReceiveSlot(InventoryState bag, ItemStack item, int visibleSlots)
    {
        int empty = -1;
        for (int i = 0; i < Math.Min(visibleSlots, bag.Slots.Length); i++)
        {
            var stack = bag.Slots[i];
            if (stack == null && empty < 0) empty = i;
            if (stack != null && stack.DefinitionId == item.DefinitionId && stack.Quality == item.Quality &&
                _itemDefinitions[stack.DefinitionId].MaxStack - stack.Quantity >= item.Quantity) return i;
        }
        return empty;
    }

    public Task<bool> CollectFarmOutputAsync(Guid sessionId, long epoch, string objectId, long version, Guid batchId,
        int visibleSlots) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var actor) || actor.LocationId is not ("Farm" or "Cabin") ||
            actor.MovementEpoch != epoch ||
            string.IsNullOrEmpty(objectId) || !_objects.TryGetValue(objectId, out var obj) ||
            obj.LocationId != actor.LocationId || obj.Machine?.ReadyOutput is not { } output ||
            obj.Machine.ProductionId != batchId) return false;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        int slot = FindReceiveSlot(bag, output, visibleSlots);
        return slot >= 0 && Dispatch(new CollectMachineOutput(sessionId, objectId, slot, bag.Version, version, batchId))
            .Kind == ResultKind.Applied;
    });

    // A single swing can free a tile and then till it. Serialize both operations
    // in one engine turn, returning the actual outcome of each to the adapter.
    public Task<(bool Recovered, SoilTile? Soil)> RecoverFarmObjectAsync(Guid sessionId, long epoch,
        string objectId, long version, int visibleSlots, bool till) => InvokeAsync<(bool, SoilTile?)>(() =>
    {
        if (!TryPlayer(sessionId, out var actor) || actor.LocationId is not ("Farm" or "Cabin") ||
            actor.MovementEpoch != epoch ||
            string.IsNullOrEmpty(objectId) || !_objects.TryGetValue(objectId, out var obj) ||
            obj.LocationId != actor.LocationId || till && actor.LocationId != "Farm" ||
            obj.ReturnItem.DefinitionId is not ("sign" or "gate" or "fence") &&
            !Workshop.ByItem.ContainsKey(obj.ReturnItem.DefinitionId)) return (false, null);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (till && (actor.Power != null || _players[actor.PlayerId].Vitals!.Stamina < 2 ||
            !bag.Slots.Any(CanUseHoe))) return (false, null);
        int slot = FindReceiveSlot(bag, obj.ReturnItem, visibleSlots);
        if (slot < 0 || Dispatch(new RemoveObject(sessionId, objectId, slot, version, bag.Version))
            .Kind != ResultKind.Applied) return (false, null);
        return (true, till ? ApplyFarmTool(sessionId, epoch, obj.Position, null, false) : null);
    });
}
