namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommandResult StartUpgrade(StartToolUpgrade command, long id, InventoryState bag)
    {
        var player = _players[id];
        if (player.Upgrade != null) return Reject(ErrorCode.ResourceBusy);
        if (command.ExpectedWalletVersion != _wallet.Version) return Reject(ErrorCode.StaleEntity);
        int slot = command.SourceSlot;
        if (slot < 0 || slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (bag.Slots[slot] is not { Instance: { UpgradeLevel: < 10 } instance } tool
            || !ToolUpgradeOrder.Supports(_itemDefinitions[tool.DefinitionId])) return Reject(ErrorCode.InvalidTool);
        var order = new ToolUpgradeOrder(Guid.NewGuid(), tool, _calendar.DayId, instance.UpgradeLevel + 1, false);
        var error = _wallet.Plan(id, CurrencyKind.Gold, -order.Price, out var wallet);
        if (error != ErrorCode.None) return Reject(error);

        var after = bag.ReplaceSlot(slot, null);
        _inventories[bag.Id] = after;
        _players[id] = player with { Upgrade = order };
        _revision++;
        CommitWallet(wallet, $"upgrade:{order.Id:N}");
        PublishSelection(id, bag, after);
        Broadcast(Emit(new ToolUpgradeStarted(id, order, new(bag.Id, slot, tool, null),
            new(bag.Id, bag.Version, after.Version), wallet.Version)));
        return Applied();
    }

    private CommandResult CollectUpgrade(CollectToolUpgrade command, long id, InventoryState bag)
    {
        var player = _players[id];
        if (player.Upgrade is not { } order || order.Id != command.OrderId) return Reject(ErrorCode.StaleEntity);
        if (!order.Ready) return Reject(ErrorCode.InvalidPhase);
        int slot = command.TargetSlot;
        if (slot < 0 || slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (bag.Slots[slot] != null) return Reject(ErrorCode.InventoryFull);
        var after = bag.ReplaceSlot(slot, order.Tool);
        _inventories[bag.Id] = after;
        _players[id] = player with { Upgrade = null };
        _revision++;
        Broadcast(Emit(new ToolUpgradeCollected(id, order.Id, new(bag.Id, slot, null, order.Tool),
            new(bag.Id, bag.Version, after.Version))));
        return Applied();
    }
}
