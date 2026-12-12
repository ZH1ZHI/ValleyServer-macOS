namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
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
        var stack = bag.Slots.FirstOrDefault(i => i?.DefinitionId == tool && i.Instance is { Durability: > 0 });
        if (stack == null || CheckTargetTile(actor, target) != ErrorCode.None) return null;
        int slot = bag.Slots.IndexOf(stack);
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
