namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private bool IsReusableFarmTool(ItemStack item) =>
        _options.ReusableFarmTools && item.DefinitionId is "tool" or "watering-can";

    private bool CanUseHoe(ItemStack? item) =>
        item is { DefinitionId: "tool", Instance: { } instance } && (instance.Durability > 0 || IsReusableFarmTool(item));

    // Resolve slot, versions and tool costs in one engine turn. The wire supplies no inventory data.
    public Task<SoilTile?> ApplyFarmToolAsync(Guid sessionId, long epoch, Position target, long? expectedSoilVersion, bool remove = false) =>
        InvokeAsync(() => ApplyFarmTool(sessionId, epoch, target, expectedSoilVersion, remove));

    private SoilTile? ApplyFarmTool(Guid sessionId, long epoch, Position target, long? expectedSoilVersion, bool remove)
    {
        if (!TryPlayer(sessionId, out var actor) || actor.LocationId != "Farm" ||
            actor.MovementEpoch != epoch || actor.Power != null) return null;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        bool water = expectedSoilVersion.HasValue && !remove;
        var tool = water ? "watering-can" : "tool";
        bool Usable(ItemStack? item) => item?.DefinitionId == tool && item.Instance is { } instance &&
            (instance.Durability > 0 || IsReusableFarmTool(item)) && (!water || instance.Charge > 0);
        // A matching active slot is authoritative, even when that particular can is dry.
        int slot = bag.ActiveSlot is int selected && bag.Slots[selected]?.DefinitionId == tool
            ? selected : Enumerable.Range(0, bag.Slots.Length).FirstOrDefault(i => Usable(bag.Slots[i]), -1);
        if (slot < 0 || !Usable(bag.Slots[slot]) || CheckTargetTile(actor, target) != ErrorCode.None) return null;
        _soil.TryGetValue(("Farm", target), out var soil);
        if (remove && (!expectedSoilVersion.HasValue || soil?.Crop != null)) return null;
        if (water || remove)
        {
            if (soil == null || (water && soil.IsWet) || soil.Version != expectedSoilVersion) return null;
        }
        else if (soil != null) return null;
        if (Dispatch(new SelectActiveItem(sessionId, slot, bag.Version)).Kind == ResultKind.Rejected) return null;
        long vitals = _players[actor.PlayerId].Vitals!.Version;
        long version = _inventories[bag.Id].Version;
        TargetedToolCommand request = water
            ? new WaterSoil(sessionId, target, version, vitals, actor.PowerVersion, epoch, soil!.Version)
            : remove ? new RemoveSoil(sessionId, target, version, vitals, actor.PowerVersion, epoch, soil!.Version)
            : new TillSoil(sessionId, target, version, vitals, actor.PowerVersion, epoch);
        if (Dispatch(request).Kind != ResultKind.Applied) return null;
        return remove ? soil : _soil[("Farm", target)];
    }
}
