using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private ShippingState _shipping;
    internal static readonly Position ShippingBin = new(3, 2);

    private long AvailableGoldCapacity => WalletState.Limit - _wallet.Gold.Values.Sum() - _shipping.PendingRevenue;

    public Task<bool> WithdrawLastShipmentAsync(Guid sessionId, Guid entryId, long bagVersion, long shippingVersion,
        long epoch, long day, int visibleSlots) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var actor) || _shipping.Pending.IsEmpty ||
            _shipping.Pending[^1] is not { } last || last.Id != entryId || last.PlayerId != actor.PlayerId) return false;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        int slot = FindReceiveSlot(bag, last.Item, visibleSlots);
        return slot >= 0 && Dispatch(new WithdrawShippingItem(sessionId, entryId, slot, bagVersion, shippingVersion,
            epoch, day)).Kind == ResultKind.Applied;
    });

    // A private bin may have an older global revision after someone else ships.
    // Compare its exact ordered entries inside the engine, then use the current
    // global revision for the transaction. A shared bin must match both.
    public Task<bool> EditShippingBinAsync(Guid sessionId, long epoch, long day, long bagVersion,
        WalletMode mode, ShippingState expected, int visibleSlots, int? sourceSlot, int quantity) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var actor) || mode != _wallet.Mode || expected is null ||
            expected.Pending.IsDefault || expected.Version < 0 || expected.Version > _shipping.Version ||
            mode == WalletMode.Shared && expected.Version != _shipping.Version) return false;
        var current = mode == WalletMode.Shared ? _shipping : _shipping.ForOwner(actor.PlayerId);
        if (!current.Pending.SequenceEqual(expected.Pending)) return false;
        if (sourceSlot is int source)
            return source >= 0 && source < visibleSlots && Dispatch(new DepositShippingItem(sessionId, source, quantity,
                bagVersion, _shipping.Version, epoch, day)).Kind == ResultKind.Applied;
        if (quantity != 0 || current.Pending.IsEmpty || current.Pending[^1] is not { } last ||
            last.PlayerId != actor.PlayerId) return false;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        int slot = FindReceiveSlot(bag, last.Item, visibleSlots);
        return slot >= 0 && Dispatch(new WithdrawShippingItem(sessionId, last.Id, slot, bagVersion, _shipping.Version,
            epoch, day)).Kind == ResultKind.Applied;
    });

    private CommandResult Ship(ShippingCommand command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running || _revision == long.MaxValue || actor.Power != null) return Reject(ErrorCode.InvalidPhase);
        if (actor.MovementEpoch != command.ExpectedMovementEpoch) return Reject(ErrorCode.StaleUpdate);
        if (actor.LocationId != "Farm" || !_locations.TryGetValue("Farm", out var farm) ||
            !(farm.ShippingBin.HasValue ? farm.BinTiles().Any(p => CanReachPosition(actor, p)) : CanReachPosition(actor, ShippingBin)))
            return Reject(ErrorCode.OutOfReach);
        if (_calendar.DayId != command.ExpectedDayId || _shipping.Version != command.ExpectedShippingVersion)
            return Reject(ErrorCode.StaleEntity);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        var id = Guid.NewGuid();
        if (command is DepositShippingItem deposit)
        {
            if (deposit.SourceSlot < 0 || deposit.SourceSlot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
            if (deposit.Quantity <= 0) return Reject(ErrorCode.InvalidPayload);
            if (bag.Slots[deposit.SourceSlot] is not { } item || item.Quantity < deposit.Quantity)
                return Reject(ErrorCode.InsufficientItems);
            int price = ShippingState.Quote(item);
            if (price <= 0 || !InventoryModel.SupportsResource(_itemDefinitions[item.DefinitionId], deposit.Quantity))
                return Reject(ErrorCode.InvalidPayload);
            var entry = new ShippingEntry(id, _calendar.DayId, actor.PlayerId, item with { Quantity = deposit.Quantity }, price);
            long pending = _shipping.Pending.Where(x => x.PlayerId == actor.PlayerId).Sum(x => (long)x.Item.Quantity);
            if (entry.Value > AvailableGoldCapacity || pending + deposit.Quantity >
                long.MaxValue - _players[actor.PlayerId].Activity.Counter(PlayerStat.ItemsShipped).Value)
                return Reject(ErrorCode.CapacityExceeded);
            var consumed = ApplyItemFlow(ItemFlowKind.Consume, id, bag.Id, deposit.SourceSlot, entry.Item, bag.Version,
                ShippingState.Source(entry.DayId));
            if (consumed.Kind != ResultKind.Applied) return consumed;
            _shipping = new(_shipping.Version + 1, _shipping.Pending.Add(entry));
            Broadcast(Emit(new ShippingItemDeposited(entry, _shipping.Version)));
            return consumed;
        }
        if (command is not WithdrawShippingItem withdraw) return Reject(ErrorCode.InvalidPayload);
        var previous = _shipping.Pending.FirstOrDefault(x => x.Id == withdraw.EntryId);
        if (previous == null) return Reject(ErrorCode.StaleEntity);
        if (previous.PlayerId != actor.PlayerId) return Reject(ErrorCode.AccessDenied);
        var refunded = ApplyItemFlow(ItemFlowKind.Grant, id, bag.Id, withdraw.TargetSlot, previous.Item, bag.Version,
            $"unship:{previous.Id:N}", previous.Id);
        if (refunded.Kind != ResultKind.Applied) return refunded;
        _shipping = new(_shipping.Version + 1, _shipping.Pending.Remove(previous));
        Broadcast(Emit(new ShippingItemWithdrawn(previous, id, _shipping.Version)));
        return refunded;
    }

    private static PassoutLoss? RescueCost(PlayerRecord player, WalletState wallet)
    {
        if (player.Passout is not { } incident ||
            (incident.Reason == PassoutReason.DayBoundary && incident.LocationId == player.HomeLocationId)) return null;
        long fee = Math.Min(100, wallet.Balance(player.Id) / 10);
        return fee == 0 ? null : new(player.Id, incident.Id, wallet.GoldOwner(player.Id), fee);
    }

    private void ChargeRescue(PlayerRecord player)
    {
        var loss = RescueCost(player, _wallet);
        if (loss == null) return;
        var gold = WalletState.Put(_wallet.Gold, loss.WalletOwner, _wallet.Balance(player.Id) - loss.Amount);
        CommitWallet(_wallet with { Gold = gold, Version = _wallet.Version + 1 }, "rescue");
        Broadcast(Emit(new PlayerLossesApplied(loss, false)));
    }

    private static WorldSnapshot SettleEconomy(WorldSnapshot world, Guid transitionId)
    {
        // Rescue fees are assessed in player order before crediting any shipping revenue.
        var wallet = world.Wallet;
        var shipping = world.Shipping;
        var losses = ImmutableArray.CreateBuilder<PassoutLoss>();
        foreach (var player in world.Players.OrderBy(p => p.Id))
        {
            var loss = RescueCost(player, wallet);
            if (loss == null) continue;
            wallet = wallet with { Gold = WalletState.Put(wallet.Gold, loss.WalletOwner, wallet.Balance(player.Id) - loss.Amount) };
            losses.Add(loss);
        }
        var players = world.Players.ToBuilder();
        var byPlayer = shipping.Pending.ToLookup(x => x.PlayerId);
        for (int i = 0; i < players.Count; i++)
        {
            var player = players[i];
            if (!byPlayer.Contains(player.Id)) continue;
            var entries = byPlayer[player.Id];
            long gold = checked(wallet.Balance(player.Id) + entries.Sum(x => x.Value));
            wallet = wallet with { Gold = WalletState.Put(wallet.Gold, wallet.GoldOwner(player.Id), gold) };
            foreach (var group in entries.GroupBy(x => x.Item.DefinitionId, StringComparer.Ordinal))
            {
                var change = PlanCollectionAt(player, CollectionKind.Shipped, group.Key, group.Sum(x => (long)x.Item.Quantity),
                    group.Max(x => x.Item.Quality), "shipping", checked(world.Revision + 1))
                    ?? throw new InvalidDataException("Shipping would overflow statistics.");
                player = player with { Activity = change.State };
            }
            players[i] = player;
        }
        var report = new FarmClose(wallet.Mode, shipping.Pending, losses.ToImmutable());
        if (!report.Losses.IsEmpty || !report.Shipments.IsEmpty) wallet = wallet with { Version = wallet.Version + 1 };
        return world with
        {
            LastSettlement = new(transitionId, world.Calendar.DayId, world.Revision, world.Conditions) { Economy = report },
            Wallet = wallet, Players = players.ToImmutable(),
            Shipping = shipping.Pending.IsEmpty ? shipping : new(shipping.Version + 1, [])
        };
    }

    private void PublishEconomy(WorldSnapshot draft)
    {
        var settlement = draft.LastSettlement!;
        var report = settlement.Economy!;
        _shipping = draft.Shipping;
        CommitWallet(draft.Wallet, "overnight");
        foreach (var loss in report.Losses) Broadcast(Emit(new PlayerLossesApplied(loss, true)));
        if (report.Shipments.IsEmpty) return;
        foreach (var group in report.Shipments.GroupBy(x => x.PlayerId))
        {
            var before = _players[group.Key].Activity;
            var after = draft.Players.Single(p => p.Id == group.Key).Activity;
            Broadcast(Emit(new StatChanged(group.Key, PlayerStat.ItemsShipped, before.Counter(PlayerStat.ItemsShipped),
                after.Counter(PlayerStat.ItemsShipped), "shipping")));
            foreach (var items in group.GroupBy(x => x.Item.DefinitionId))
                Broadcast(Emit(new CollectionEntryRecorded(group.Key, CollectionKind.Shipped, items.Key,
                    items.Max(x => x.Item.Quality), before.Entry(CollectionKind.Shipped, items.Key),
                    after.Entry(CollectionKind.Shipped, items.Key)!, "shipping")));
        }
        Broadcast(Emit(new ShippingSettled(settlement.TransitionId, settlement.DayId, _shipping.Version, report)));
    }
}
