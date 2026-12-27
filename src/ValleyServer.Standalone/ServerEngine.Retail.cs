using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommandResult Trade(RetailOrder order, OnlinePlayer actor, InventoryState bag)
    {
        bool atCounter = actor.LocationId switch
        {
            "ScienceHouse" => CanReachPosition(actor, new(8, 19)),
            "SandyHouse" => CanReachPosition(actor, new(2, 6)),
            "Town" => CanReachPosition(actor, new(43, 57)),
            "SeedShop" => CanReachPosition(actor, new(4, 18)) || CanReachPosition(actor, new(5, 18)),
            "Blacksmith" => CanReachPosition(actor, SmithCounter),
            "FishShop" => CanReachPosition(actor, new(4, 5)) || CanReachPosition(actor, new(6, 5)),
            "Forest" => CanReachPosition(actor, TravelingCart.Counter),
            "AnimalShop" => CanReachPosition(actor, new(12, 15)) || CanReachPosition(actor, new(13, 15)),
            _ => false
        };
        if (!atCounter) return Reject(ErrorCode.OutOfReach);
        Guid? requestKey = null;
        if (order.RequestId is { } request)
        {
            if (!RetailReceipt.ValidRequestId(request) || order.Slots.IsDefault || !order.Slots.IsEmpty)
                return Reject(ErrorCode.InvalidPayload);
            requestKey = RetailReceipt.Key(_worldId, actor.PlayerId, request);
            // Check before stock, funds and hours. An identical order can already
            // have consumed the last unit or the customer's remaining balance.
            if (_flowsById.TryGetValue(requestKey.Value, out var prior))
                return prior.Retail is { } receiptFound && receiptFound.RequestId == request &&
                    receiptFound.PlayerId == actor.PlayerId && receiptFound.Shop == actor.LocationId &&
                    receiptFound.Quantity == order.Quantity && prior.Item.DefinitionId == order.ItemId &&
                    prior.Item.Quality == order.Quality && order.Selling == (prior.Kind == ItemFlowKind.Consume)
                    ? NoChange() : Reject(ErrorCode.InvalidPayload);
        }
        if (!RetailCatalog.WithinHours(actor.LocationId, _calendar.TimeOfDay))
            return Reject(ErrorCode.InvalidPhase);
        if (order.Cart != null && actor.LocationId != "Forest") return Reject(ErrorCode.InvalidPayload);
        if (order.Quantity <= 0 || order.Slots.IsDefault || order.Slots.Length > 36 ||
            string.IsNullOrEmpty(order.ItemId) || !_itemDefinitions.TryGetValue(order.ItemId, out var def) ||
            def.IsInstance && order.ItemId is not ("fishing-rod" or "milk-pail" or "shears") || def.ChestCapacity != null || def.PlaceableObject)
            return Reject(ErrorCode.InvalidPayload);
        var price = RetailCatalog.UnitPrice(actor.LocationId, order.ItemId, order.Selling, order.Quality, _calendar.DayId, _worldId);
        if (price <= 0) return Reject(ErrorCode.InvalidPayload);
        if (actor.LocationId == "FishShop" && order.ItemId == "bait" && !order.Selling &&
            _players[actor.PlayerId].Skills[SkillKind.Fishing].Level < 2)
            return Reject(ErrorCode.SkillLevelTooLow);
        var offer = ShopOffer.Find(order.ItemId);
        if (!order.Selling)
        {
            if (offer == null || !offer.Available(_itemDefinitions)) return Reject(ErrorCode.InvalidPayload);
            if (actor.LocationId == "Forest" && order.ItemId != "seed-347")
            {
                var selected = TravelingCart.Offers(_worldId, _shop.DayId).Single(o => o.ItemId == order.ItemId);
                int taken = _shop.Purchases.Where(p => p.ItemId == order.ItemId).Sum(p => p.Quantity);
                int after = selected.Stock - taken - order.Quantity;
                if (after < 0) return Reject(ErrorCode.OutOfStock);
                if (order.Cart != null && order.Cart != new CartSelection(selected.Shelf, after))
                    return Reject(ErrorCode.StaleInventory);
            }
            if (order.Quantity > _shop.Remaining(offer)) return Reject(ErrorCode.OutOfStock);
            if (order.Quantity > _shop.Allowance(offer, actor.PlayerId)) return Reject(ErrorCode.PurchaseLimit);
        }

        long total = (long)price * order.Quantity;
        if (order.Selling && total > AvailableGoldCapacity) return Reject(ErrorCode.CapacityExceeded);
        var error = _wallet.Plan(actor.PlayerId, CurrencyKind.Gold, order.Selling ? total : -total, out var wallet);
        if (error != ErrorCode.None) return Reject(error);
        int limit = Math.Min(bag.Slots.Length, 36);
        var slots = order.Slots;
        bool Matches(ItemStack? stack) => stack != null && stack.DefinitionId == order.ItemId &&
            stack.Quality == order.Quality && stack.Instance == null;
        // The carpenter's client can put up to 999 materials in one
        // slot. Only split a valid one-slot purchase that would overflow
        // our stack limit. A bad slot, sale or mixed edit stays invalid.
        int preferred = -1;
        if (actor.LocationId == "ScienceHouse" && !order.Selling && order.ItemId is "wood" or "stone" &&
            slots is [var target] && target.Quantity == order.Quantity && target.Index >= 0 && target.Index < limit &&
            (bag.Slots[target.Index] is not { } previous || Matches(previous)) &&
            target.Quantity > def.MaxStack - (bag.Slots[target.Index]?.Quantity ?? 0))
            preferred = target.Index;
        if (slots.IsEmpty || preferred >= 0)
        {
            // Honor the clicked slot, then top up matching stacks before
            // opening new ones. Chat orders have no preferred slot.
            var plan = ImmutableArray.CreateBuilder<RetailSlot>();
            int remaining = order.Quantity;
            foreach (int i in Enumerable.Range(0, limit).OrderBy(i => i != preferred).ThenBy(i => bag.Slots[i] == null))
            {
                var stack = bag.Slots[i];
                if (stack != null && !Matches(stack)) continue;
                int quantity = Math.Min(remaining, order.Selling ? stack?.Quantity ?? 0 : def.MaxStack - (stack?.Quantity ?? 0));
                if (quantity == 0) continue;
                plan.Add(new(i, quantity));
                remaining -= quantity;
                if (remaining == 0) break;
            }
            if (remaining != 0) return Reject(order.Selling ? ErrorCode.InsufficientItems : ErrorCode.InventoryFull);
            slots = plan.ToImmutable();
        }
        if (slots.Any(s => s.Index < 0 || s.Index >= limit || s.Quantity <= 0) ||
            slots.DistinctBy(s => s.Index).Count() != slots.Length || slots.Sum(s => (long)s.Quantity) != order.Quantity)
            return Reject(ErrorCode.InvalidPayload);

        string source = order.Selling ? "shop:sale" : ShopState.Source(offer!, _shop.DayId);
        var receipt = new RetailReceipt(requestKey ?? Guid.NewGuid(), actor.PlayerId, actor.LocationId, _shop.DayId,
            price, order.Quantity, wallet.Version) { RequestId = order.RequestId };
        var version = new InventoryVersion(bag.Id, bag.Version, bag.Version + 1);
        var updated = bag with { Version = version.After };
        var flows = new List<ItemFlow>();
        var product = new ItemStack(order.ItemId, order.Quantity, order.Quality);
        foreach (var slot in slots)
        {
            var before = bag.Slots[slot.Index];
            if (before != null && !Matches(before)) return Reject(ErrorCode.IncompatibleStack);
            int count = before?.Quantity ?? 0;
            if (order.Selling && count < slot.Quantity) return Reject(ErrorCode.InsufficientItems);
            if (!order.Selling && def.MaxStack - count < slot.Quantity) return Reject(ErrorCode.InventoryFull);
            count += order.Selling ? -slot.Quantity : slot.Quantity;
            var after = count == 0 ? null : product with
            {
                Quantity = count, Instance = def.IsInstance ? ItemInstance.Create(def) : null
            };
            updated = updated with { Slots = updated.Slots.SetItem(slot.Index, after),
                ActiveSlot = after == null && updated.ActiveSlot == slot.Index ? null : updated.ActiveSlot };
            flows.Add(new ItemFlow(flows.Count == 0 ? receipt.Id : Guid.NewGuid(),
                order.Selling ? ItemFlowKind.Consume : ItemFlowKind.Grant, source, product with { Quantity = slot.Quantity },
                new(bag.Id, slot.Index, before, after), version, _revision + 1,
                ShopDayId: order.Selling ? null : _shop.DayId) { Retail = receipt });
        }

        // No observable mutation until every slot, the whole stock and the wallet are valid.
        _revision++;
        _inventories[bag.Id] = updated;
        _itemFlows = _itemFlows.AddRange(flows);
        foreach (var flow in flows) _flowsById.Add(flow.OperationId, flow);
        var purchase = new ShopPurchase(receipt.Id, actor.PlayerId, order.ItemId, order.Quantity);
        if (!order.Selling)
            _shop = _shop with { Version = _shop.Version + 1, Purchases = _shop.Purchases.Add(purchase) };
        CommitWallet(wallet, source);
        foreach (var flow in flows) Broadcast(Emit(order.Selling ? new ItemsConsumed(flow) : new ItemsGranted(flow)));
        PublishSelection(actor.PlayerId, bag, updated);
        Broadcast(Emit(order.Selling
            ? new ShopSaleCompleted(actor.PlayerId, product, receipt.Id, total, wallet.Version)
            : new ShopPurchaseCompleted(purchase, _shop.Version, CurrencyKind.Gold, total, wallet.Version)));
        return Applied();
    }
}
