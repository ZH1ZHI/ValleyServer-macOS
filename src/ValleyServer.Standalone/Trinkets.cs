namespace ValleyServer.Standalone;

public enum RuneKind { Spark }
public sealed record LostItem(Guid IncidentId, Guid CostId, ItemStack Item, long DayId)
{
    internal static void Validate(WorldSnapshot w, Dictionary<string, ItemDefinition> definitions)
    {
        var pending = new Dictionary<Guid, (long Owner, LostItem Lost)>();
        foreach (var player in w.Players)
        {
            if (player.Lost is not { } lost) continue;
            if (w.SchemaVersion < 45 || lost.IncidentId == Guid.Empty || !pending.TryAdd(lost.CostId, (player.Id, lost))
                || lost.DayId < 1 || lost.DayId > w.Calendar.DayId || lost.Item is not { Quantity: 1, Instance: null, DefinitionId: not null }
                || !definitions.TryGetValue(lost.Item.DefinitionId, out var d) || !InventoryModel.SupportsResource(d, 1)
                || ShippingState.Quote(lost.Item) <= 0) throw new InvalidDataException("Invalid mine item loss.");
        }
        if (pending.Count == 0) return;
        if (w.ItemFlows!.Any(f => f.ClosedOperationId is Guid id && pending.ContainsKey(id)))
            throw new InvalidDataException("Already recovered item.");
        foreach (var flow in w.ItemFlows!)
            if (pending.Remove(flow.OperationId, out var row) && (flow.Kind != ItemFlowKind.Consume
                || flow.Change.InventoryId != InventoryModel.BackpackId(row.Owner) || flow.Item != row.Lost.Item
                || flow.RuleReference != $"lost:{row.Lost.IncidentId:N}"))
                throw new InvalidDataException("Missing lost item.");
        if (pending.Count != 0) throw new InvalidDataException("Unknown lost item.");
    }
}

public sealed record RecoverLostItems(Guid SessionId, Guid CostId, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch) : TownCommand(SessionId, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record ForgeItem(Guid SessionId, int GearSlot, int MaterialSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch) : TownCommand(SessionId, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record UnforgeItem(Guid SessionId, int GearSlot, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch) : TownCommand(SessionId, ExpectedBackpackVersion, ExpectedMovementEpoch);

public sealed record ItemRecoveryCompleted(long PlayerId, LostItem Item, Guid GrantId) : ServerEvent;
public sealed record ItemForged(long PlayerId, SlotChange Change, InventoryVersion Version, Guid CostId) : ServerEvent;
public sealed record ItemUnforged(long PlayerId, SlotChange Change, InventoryVersion Version, Guid GrantId) : ServerEvent;
public sealed record TrinketEffectChanged(long PlayerId, int PreviousPower, int Power) : ServerEvent;
