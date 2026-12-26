using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private ShopState _shop;
    private static readonly Position TownCounter = new(2, 1);

    private CommandResult AtTownCounter(TownCommand command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running || _revision == long.MaxValue || actor.Power != null) return Reject(ErrorCode.InvalidPhase);
        if (actor.MovementEpoch != command.ExpectedMovementEpoch) return Reject(ErrorCode.StaleUpdate);
        if (command is RetailOrder order)
        {
            var backpack = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
            if (backpack.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
            if (backpack.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
            return Trade(order, actor, backpack);
        }
        // The LAN shop uses a physical counter with its own opening hours and retail
        // prices. Town retains its independent demonstration catalog and services.
        int? retailPrice = null;
        if (command is StartToolUpgrade { SmithTier: not null } ||
            command is CollectToolUpgrade && (actor.LocationId == "Blacksmith" || _players[actor.PlayerId].Upgrade?.AtBlacksmith == true))
        {
            if (actor.LocationId != "Blacksmith" || !CanReachPosition(actor, SmithCounter))
                return Reject(ErrorCode.OutOfReach);
            if (!RetailCatalog.WithinHours(actor.LocationId, _calendar.TimeOfDay)) return Reject(ErrorCode.InvalidPhase);
        }
        else if (actor.LocationId == "SeedShop" && command is BuyItem seed)
        {
            if (!CanReachPosition(actor, new(4, 18)) && !CanReachPosition(actor, new(5, 18)))
                return Reject(ErrorCode.OutOfReach);
            if (_calendar.TimeOfDay is < 900 or >= 1700) return Reject(ErrorCode.InvalidPhase);
            retailPrice = RetailCatalog.UnitPrice(actor.LocationId, seed.ItemId, false, ItemQuality.Normal, _calendar.DayId);
            if (retailPrice == 0) return Reject(ErrorCode.InvalidPayload);
        }
        else if (actor.LocationId != "Town" || !CanReachPosition(actor, TownCounter)) return Reject(ErrorCode.OutOfReach);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        if (bag.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        return command switch
        {
            CommunityCommand community => CommunityProject(community, actor.PlayerId, bag),
            RecoverLostItems recovery => RecoverItem(recovery, actor.PlayerId, bag),
            ForgeItem forge => ModifyRing(actor.PlayerId, bag, forge.GearSlot, forge.MaterialSlot, true),
            UnforgeItem unforge => ModifyRing(actor.PlayerId, bag, unforge.GearSlot, unforge.TargetSlot, false),
            StartToolUpgrade start => StartUpgrade(start, actor.PlayerId, bag),
            CollectToolUpgrade collect => CollectUpgrade(collect, actor.PlayerId, bag),
            ShopCommand purchase => Purchase(purchase, actor.PlayerId, bag, retailPrice),
            SellItem sell => Sell(sell, actor.PlayerId, bag),
            PurchaseService service => BuyService(service, actor.PlayerId, bag),
            _ => Reject(ErrorCode.InvalidPayload)
        };
    }

    private CommandResult Purchase(ShopCommand command, long playerId, InventoryState bag, int? retailPrice)
    {
        if (_shop.DayId != command.ExpectedDayId || _shop.Version != command.ExpectedShopVersion) return Reject(ErrorCode.StaleEntity);
        if (command.Quantity <= 0 || ShopOffer.Find(command.ItemId) is not { } offer ||
            (retailPrice == null && ShopOffer.RetailOnly.Contains(offer)) || !offer.Available(_itemDefinitions))
            return Reject(ErrorCode.InvalidPayload);
        if (command.Quantity > _shop.Remaining(offer)) return Reject(ErrorCode.OutOfStock);
        if (command.Quantity > _shop.Allowance(offer, playerId)) return Reject(ErrorCode.PurchaseLimit);
        var purchase = new ShopPurchase(Guid.NewGuid(), playerId, offer.ItemId, command.Quantity);
        var nextStock = _shop with { Version = _shop.Version + 1, Purchases = _shop.Purchases.Add(purchase) };
        var product = new ItemStack(offer.ItemId, command.Quantity);
        string source = ShopState.Source(offer, _shop.DayId);
        if (command is BarterItems barter && offer.BarterItem != null)
            return Barter(barter, offer, bag, purchase, product, source, nextStock);
        if (command is not BuyItem buy || offer.BarterItem != null) return Reject(ErrorCode.InvalidPayload);
        if (_wallet.Version != buy.ExpectedWalletVersion) return Reject(ErrorCode.StaleEntity);
        long total = (long)(retailPrice ?? offer.UnitCost) * command.Quantity;
        var currency = retailPrice.HasValue ? CurrencyKind.Gold : offer.Currency;
        var error = _wallet.Plan(playerId, currency, -total, out var next);
        if (error != ErrorCode.None) return Reject(error);
        var result = ApplyItemFlow(ItemFlowKind.Grant, purchase.GrantId, bag.Id, command.TargetSlot, product, bag.Version, source, shopDayId: _shop.DayId);
        if (result.Kind != ResultKind.Applied) return result;
        _shop = nextStock;
        CommitWallet(next, source);
        Broadcast(Emit(new ShopPurchaseCompleted(purchase, _shop.Version, currency, total, next.Version)));
        return result;
    }

    private CommandResult Barter(BarterItems command, ShopOffer offer, InventoryState bag, ShopPurchase purchase,
        ItemStack product, string source, ShopState nextStock)
    {
        int from = command.PaymentSlot, to = command.TargetSlot;
        if (from < 0 || to < 0 || from >= bag.Slots.Length || to >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        int cost = command.Quantity * offer.UnitCost;
        if (bag.Slots[from] is not { } stack || stack.DefinitionId != offer.BarterItem || stack.Quantity < cost)
            return Reject(ErrorCode.InsufficientItems);
        var paid = stack with { Quantity = cost };
        var remaining = stack.Quantity == cost ? null : stack with { Quantity = stack.Quantity - cost };
        var target = from == to ? remaining : bag.Slots[to];
        if (target != null && (target.DefinitionId != product.DefinitionId || target.Quality != product.Quality))
            return Reject(ErrorCode.IncompatibleStack);
        if (product.Quantity > _itemDefinitions[product.DefinitionId].MaxStack - (target?.Quantity ?? 0))
            return Reject(ErrorCode.InventoryFull);
        var received = product with { Quantity = product.Quantity + (target?.Quantity ?? 0) };
        var next = bag.ReplaceSlot(from, remaining);
        next = next with { Slots = next.Slots.SetItem(to, received) };
        var version = new InventoryVersion(bag.Id, bag.Version, next.Version);
        var payment = new ItemFlow(Guid.NewGuid(), ItemFlowKind.Consume, source, paid, new(bag.Id, from, stack, remaining),
            version, _revision + 1, BarterOfferId: offer.ItemId);
        var grant = new ItemFlow(purchase.GrantId, ItemFlowKind.Grant, source, product, new(bag.Id, to, target, received),
            version, _revision + 1, BarterOfferId: offer.ItemId, ShopDayId: _shop.DayId);

        _inventories[bag.Id] = next;
        _shop = nextStock;
        _itemFlows = _itemFlows.Add(payment).Add(grant);
        _flowsById.Add(payment.OperationId, payment);
        _flowsById.Add(grant.OperationId, grant);
        _revision++;
        Broadcast(Emit(new ItemsConsumed(payment)));
        Broadcast(Emit(new ItemsGranted(grant)));
        PublishSelection(purchase.PlayerId, bag, next);
        Broadcast(Emit(new ShopBarterCompleted(purchase, _shop.Version, paid, payment.OperationId)));
        return Applied();
    }

    private CommandResult Sell(SellItem sell, long playerId, InventoryState bag)
    {
        if (_wallet.Version != sell.ExpectedWalletVersion) return Reject(ErrorCode.StaleEntity);
        if (sell.SourceSlot < 0 || sell.SourceSlot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (sell.Quantity <= 0) return Reject(ErrorCode.InvalidPayload);
        if (bag.Slots[sell.SourceSlot] is not { } stack || stack.Quantity < sell.Quantity) return Reject(ErrorCode.InsufficientItems);
        var item = stack with { Quantity = sell.Quantity };
        long total = (long)ShippingState.Quote(item) * sell.Quantity;
        if (total <= 0 || !InventoryModel.SupportsResource(_itemDefinitions[item.DefinitionId], sell.Quantity))
            return Reject(ErrorCode.InvalidPayload);
        if (total > AvailableGoldCapacity) return Reject(ErrorCode.CapacityExceeded);
        var error = _wallet.Plan(playerId, CurrencyKind.Gold, total, out var next);
        if (error != ErrorCode.None) return Reject(error);
        var id = Guid.NewGuid();
        var result = ApplyItemFlow(ItemFlowKind.Consume, id, bag.Id, sell.SourceSlot, item, bag.Version, "shop:sale");
        if (result.Kind != ResultKind.Applied) return result;
        CommitWallet(next, "shop:sale");
        Broadcast(Emit(new ShopSaleCompleted(playerId, item, id, total, next.Version)));
        return result;
    }

    private CommandResult BuyService(PurchaseService service, long playerId, InventoryState bag)
    {
        if (service.Service != ServiceKind.BackpackExpansion) return Reject(ErrorCode.InvalidPayload);
        if (service.ExpectedWalletVersion != _wallet.Version) return Reject(ErrorCode.StaleEntity);
        if (bag.Slots.Length > 32) return Reject(ErrorCode.CapacityExceeded);
        const int price = 60;
        var error = _wallet.Plan(playerId, CurrencyKind.Gold, -price, out var next);
        if (error != ErrorCode.None) return Reject(error);
        var result = Resize(bag, bag.Slots.Length + 4, bag.Version);
        if (result.Kind != ResultKind.Applied) return result;
        CommitWallet(next, "service:backpack");
        Broadcast(Emit(new ServicePurchased(playerId, service.Service, price, next.Version)));
        return result;
    }
}
