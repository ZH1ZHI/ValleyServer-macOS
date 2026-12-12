namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<bool> ApplyFarmInputAsync(Guid sessionId, long epoch, Position target, long soilVersion,
        string itemId, int visibleSlots) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var actor) || actor.LocationId != "Farm" ||
            string.IsNullOrEmpty(itemId) || !_itemDefinitions.TryGetValue(itemId, out var item)) return false;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        int count = Math.Min(visibleSlots, bag.Slots.Length);
        int slot = bag.ActiveSlot is int index && index < count && bag.Slots[index]?.DefinitionId == itemId
            ? index : Enumerable.Range(0, Math.Max(count, 0)).FirstOrDefault(i => bag.Slots[i]?.DefinitionId == itemId, -1);
        if (slot < 0) return false;
        SoilAction? request = item.Crop != null
            ? new PlantCrop(sessionId, target, slot, bag.Version, epoch, soilVersion)
            : item.Fertilizer != null ? new ApplyFertilizer(sessionId, target, slot, bag.Version, epoch, soilVersion) : null;
        return request != null && Dispatch(request).Kind == ResultKind.Applied;
    });

    public Task<bool> HarvestFarmAsync(Guid sessionId, long epoch, Position target, long soilVersion,
        int visibleSlots) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var actor) || actor.LocationId != "Farm" ||
            !_soil.TryGetValue(("Farm", target), out var tile) || tile.Crop is not { IsMature: true } crop ||
            tile.Giant != null || tile.Version != soilVersion) return false;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        var definition = _itemDefinitions[crop.SeedId].Crop!;
        var quality = crop.FertilizedDays == crop.GrowthDays ? ItemQuality.Silver : ItemQuality.Normal;
        int slot = FindReceiveSlot(bag, new(definition.Id, definition.Yield, quality), visibleSlots);
        return slot >= 0 && Dispatch(new HarvestCrop(sessionId, target, slot, bag.Version, epoch, soilVersion))
            .Kind == ResultKind.Applied;
    });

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
            obj.LocationId != actor.LocationId || obj.Machine?.Batch is not { Ready: true } batch || batch.Id != batchId) return false;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        int slot = FindReceiveSlot(bag, batch.Output, visibleSlots);
        return slot >= 0 && Dispatch(new CollectMachineOutput(sessionId, objectId, slot, bag.Version, version, batch.Id))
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
            obj.ReturnItem.DefinitionId is not ("preserver" or "sign" or "gate" or "fence")) return (false, null);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (till && (actor.Power != null || _players[actor.PlayerId].Vitals!.Stamina < 2 ||
            !bag.Slots.Any(s => s is { DefinitionId: "tool", Instance.Durability: > 0 }))) return (false, null);
        int slot = FindReceiveSlot(bag, obj.ReturnItem, visibleSlots);
        if (slot < 0 || Dispatch(new RemoveObject(sessionId, objectId, slot, version, bag.Version))
            .Kind != ResultKind.Applied) return (false, null);
        return (true, till ? ApplyFarmTool(sessionId, epoch, obj.Position, null, false) : null);
    });
}
