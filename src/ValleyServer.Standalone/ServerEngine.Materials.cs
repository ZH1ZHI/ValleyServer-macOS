namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    // Build a chain of immutable bag changes first. Neither the wallet nor any
    // one stack can be debited until the whole order fits. Each slot retains
    // the existing inventory and world revision trail for replay validation.
    private ErrorCode PlanMaterials(long owner, long? expected, int visible, string source,
        IReadOnlyList<ItemStack> materials, out List<ItemFlowPlan> plans)
    {
        plans = [];
        var bag = _inventories[InventoryModel.BackpackId(owner)];
        if (expected != bag.Version) return ErrorCode.StaleInventory;
        if (visible < 1) return ErrorCode.InvalidPayload;
        int limit = Math.Min(visible, bag.Slots.Length);
        foreach (var cost in materials)
        {
            int left = cost.Quantity;
            for (int i = 0; left > 0 && i < limit; i++)
            {
                if (bag.Slots[i] is not { Instance: null } stack || stack.DefinitionId != cost.DefinitionId ||
                    stack.Quality != cost.Quality) continue;
                if (long.MaxValue - _revision <= plans.Count + 1) return ErrorCode.InvalidPhase;
                int amount = Math.Min(left, stack.Quantity);
                var result = PlanItemFlow(ItemFlowKind.Consume, Guid.NewGuid(), bag.Id, i, stack with { Quantity = amount },
                    bag.Version, source, bag, _revision + plans.Count, out var plan);
                if (plan == null) return result.Error == ErrorCode.None ? ErrorCode.InvalidPayload : result.Error;
                plans.Add(plan);
                bag = plan.After;
                left -= amount;
            }
            if (left > 0) return ErrorCode.InsufficientItems;
        }
        return ErrorCode.None;
    }

    public static ErrorCode CheckCarpenter(OnlinePlayer actor, Calendar date)
    {
        if (actor.LocationId != "ScienceHouse" || !CanReachPosition(actor, new(8, 19))) return ErrorCode.OutOfReach;
        if (!RetailCatalog.CarpenterDay(date.DayId) || !RetailCatalog.WithinHours(actor.LocationId, date.TimeOfDay))
            return ErrorCode.InvalidPhase;
        return ErrorCode.None;
    }

    private ErrorCode PrepareRanch(OnlinePlayer actor, BuildingState building, RanchCost cost, long? expected, int visible)
    {
        var check = CheckCarpenter(actor, _calendar);
        if (check != ErrorCode.None) return check;
        var error = PlanMaterials(actor.PlayerId, expected, visible, $"build:{building.Id:N}:{building.Level + 1}",
            [new("wood", cost.Wood), new("stone", cost.Stone)], out var plans);
        if (error != ErrorCode.None) return error;
        foreach (var plan in plans) CommitItemFlow(plan);
        return ErrorCode.None;
    }
}
