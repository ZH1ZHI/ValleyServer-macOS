using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public sealed record ShopOffer(string ItemId, int DailyStock, int PerPlayer, int UnitCost,
    CurrencyKind Currency = CurrencyKind.Gold, string? BarterItem = null)
{
    public static readonly ImmutableArray<ShopOffer> Catalog =
    [
        new("turnip-seed", 20, 12, 10), new("bean-seed", 12, 8, 24), new("fertilizer", 10, 6, 8),
        new("apple-sapling", 3, 2, 80), new("preserver", 1, 1, 150),
        new("retaining-soil", 6, 3, 1, CurrencyKind.Voucher),
        new("acorn", 8, 4, 3, BarterItem: "wood")
    ];

    internal static readonly ImmutableArray<ShopOffer> RetailOnly =
        [new("wood", 9999, 999, 10), new("stone", 9999, 999, 20), new("ore", 20, 12, 75), new("bait", 20, 12, 5), new("fishing-rod", 4, 1, 500),
            new("quality-fertilizer", 10, 6, 150), new("cc-178", 999, 999, 50),
            new("grass-starter", 999, 999, 100),
            new("milk-pail", 8, 1, 1000), new("shears", 8, 1, 1000),
            .. TravelingCart.Products.Select(p => new ShopOffer(p.ItemId, 5, 5, p.BasePrice)),
            new("seed-745", 999, 999, 100), new("seed-347", 1, 1, 1000),
            new("seed-478", 999, 999, 100), new("seed-486", 999, 999, 400),
            new("seed-494", 999, 999, 20), new("seed-802", 999, 999, 150),
            .. Orchard.All.Where(t => t.Price > 0).Select(t => new ShopOffer(t.SeedId, 20, 12, t.Price)),
            .. MarketCrop.All.Select(c => new ShopOffer(c.SeedId, 20, 12, c.Cost))];
    public static ShopOffer? Find(string id) => Catalog.FirstOrDefault(o => o.ItemId == id)
        ?? RetailOnly.FirstOrDefault(o => o.ItemId == id);
    public bool Available(IReadOnlyDictionary<string, ItemDefinition> definitions)
    {
        if (!definitions.TryGetValue(ItemId, out var product)) return false;
        if (ItemId is "wood" or "stone") return InventoryModel.SupportsResource(product, 1);
        if (ItemId is "fishing-rod" or "milk-pail" or "shears") return product.IsInstance && product.WaterCapacity == null && product.Equipment == null;
        if (product.IsInstance || product.ChestCapacity.HasValue
            || product.MaxStack < PerPlayer) return false;
        if (ItemId is "cc-178" or "grass-starter" || TravelingCart.ByItem.ContainsKey(ItemId))
            return InventoryModel.SupportsResource(product, PerPlayer);
        return ItemId switch
        {
            "ore" or "bait" => InventoryModel.SupportsResource(product, PerPlayer),
            "preserver" => product.Machine == MachineKind.Preserver,
            "fertilizer" => product.Fertilizer == FertilizerKind.Basic,
            "quality-fertilizer" => product.Fertilizer == FertilizerKind.Quality,
            "retaining-soil" => product.Fertilizer == FertilizerKind.Retaining,
            _ when Orchard.Seeds.ContainsKey(ItemId) => product.Tree == TreeKind.Orchard,
            "apple-sapling" => product.Tree == TreeKind.Apple,
            "acorn" => product.Tree == TreeKind.Oak && definitions.TryGetValue("wood", out var wood)
                && InventoryModel.SupportsResource(wood, UnitCost),
            _ => product.Crop != null
        };
    }
}

public sealed record ShopPurchase(Guid GrantId, long PlayerId, string ItemId, int Quantity);

public sealed record ShopState(long DayId, [property: JsonRequired] long Version, ImmutableArray<ShopPurchase> Purchases)
{
    public static ShopState Fresh(long day) => new(day, 0, []);
    public int Remaining(ShopOffer offer) => offer.DailyStock - Purchases.Where(p => p.ItemId == offer.ItemId).Sum(p => p.Quantity);
    public int Allowance(ShopOffer offer, long playerId) => offer.PerPlayer -
        Purchases.Where(p => p.PlayerId == playerId && p.ItemId == offer.ItemId).Sum(p => p.Quantity);

    // The purchase ledger resets at dawn. Moving a tool out of a player's
    // backpack must not restore that player's stock for the same day.
    internal ImmutableArray<string> RanchToolsFor(long playerId)
    {
        if (Purchases.IsEmpty) return [];
        return Purchases.Where(p => p.PlayerId == playerId && p.ItemId is "milk-pail" or "shears")
            .Select(p => p.ItemId).ToImmutableArray();
    }

    internal static string Source(ShopOffer offer, long dayId) =>
        FormattableString.Invariant($"shop:{dayId}:{offer.ItemId}");

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        var shop = world.Shop;
        if (world.SchemaVersion < 34)
        {
            if (shop != null && (shop.Version != 0 || !shop.Purchases.IsDefaultOrEmpty))
                throw new InvalidDataException("Unexpected shop state.");
            return;
        }
        if (shop == null || shop.DayId != world.Calendar.DayId || shop.Purchases.IsDefault
            || shop.Version != shop.Purchases.Length || shop.Version > world.Revision
            || shop.Version > ShopOffer.Catalog.Concat(ShopOffer.RetailOnly).Sum(o => o.DailyStock))
            throw new InvalidDataException("Invalid shop day or version.");
        RetailReceipt.Validate(world);
        if (world.ItemFlows!.Any(f => f.ShopDayId == shop.DayId && !shop.Purchases.Any(p => p.GrantId == (f.Retail?.Id ?? f.OperationId))))
            throw new InvalidDataException("Unaccounted shop grant.");
        if (shop.Purchases.IsEmpty) return;
        var pending = new Dictionary<Guid, ShopPurchase>();
        foreach (var p in shop.Purchases)
            if (p == null || !pending.TryAdd(p.GrantId, p) || !world.WasPlayer(p.PlayerId)
                || ShopOffer.Find(p.ItemId) is not { } offer || !offer.Available(definitions)
                || p.Quantity < 1 || p.Quantity > offer.PerPlayer)
                throw new InvalidDataException("Invalid shop purchase.");
        foreach (var p in shop.Purchases)
        {
            var offer = ShopOffer.Find(p.ItemId)!;
            if (shop.Remaining(offer) < 0 || shop.Allowance(offer, p.PlayerId) < 0)
                throw new InvalidDataException("Exceeded shop limit.");
        }
        foreach (var flow in world.ItemFlows!)
        {
            if (!pending.Remove(flow.OperationId, out var p)) continue;
            var offer = ShopOffer.Find(p.ItemId)!;
            if (TravelingCart.ByItem.ContainsKey(p.ItemId) && flow.Retail?.Shop != "Forest" ||
                p.ItemId is ("cc-178" or "milk-pail" or "shears") && flow.Retail?.Shop != "AnimalShop")
                throw new InvalidDataException("Missing limited shop receipt.");
            if (flow.Kind != ItemFlowKind.Grant || flow.Retail != null && flow.Retail.Id != p.GrantId
                || (flow.Item with { Quantity = flow.Retail?.Quantity ?? flow.Item.Quantity }) != new ItemStack(p.ItemId, p.Quantity)
                || flow.RuleReference != Source(offer, shop.DayId) || flow.Change.InventoryId != InventoryModel.BackpackId(p.PlayerId)
                || flow.BarterOfferId != (offer.BarterItem != null ? offer.ItemId : null))
                throw new InvalidDataException("Shop grant mismatch.");
        }
        if (pending.Count > 0) throw new InvalidDataException("Missing shop grant.");
    }
}

public abstract record TownCommand(Guid SessionId, long ExpectedBackpackVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public abstract record ShopCommand(Guid SessionId, string ItemId, int Quantity, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedDayId, long ExpectedShopVersion)
    : TownCommand(SessionId, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record BuyItem(Guid SessionId, string ItemId, int Quantity, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedDayId, long ExpectedShopVersion, long ExpectedWalletVersion)
    : ShopCommand(SessionId, ItemId, Quantity, TargetSlot, ExpectedBackpackVersion, ExpectedMovementEpoch, ExpectedDayId, ExpectedShopVersion);
public sealed record BarterItems(Guid SessionId, string ItemId, int Quantity, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedDayId, long ExpectedShopVersion, int PaymentSlot)
    : ShopCommand(SessionId, ItemId, Quantity, TargetSlot, ExpectedBackpackVersion, ExpectedMovementEpoch, ExpectedDayId, ExpectedShopVersion);
public sealed record SellItem(Guid SessionId, int SourceSlot, int Quantity, long ExpectedBackpackVersion, long ExpectedMovementEpoch,
    long ExpectedWalletVersion) : TownCommand(SessionId, ExpectedBackpackVersion, ExpectedMovementEpoch);
public enum ServiceKind { BackpackExpansion }
public sealed record PurchaseService(Guid SessionId, ServiceKind Service, long ExpectedBackpackVersion, long ExpectedMovementEpoch,
    long ExpectedWalletVersion) : TownCommand(SessionId, ExpectedBackpackVersion, ExpectedMovementEpoch);

public sealed record ShopStockRefreshed(ShopState Stock) : ServerEvent;
public sealed record ShopPurchaseCompleted(ShopPurchase Purchase, long ShopVersion, CurrencyKind Currency, long Paid,
    long WalletVersion) : ServerEvent;
public sealed record ShopSaleCompleted(long PlayerId, ItemStack Item, Guid ConsumptionId, long Received, long WalletVersion) : ServerEvent;
public sealed record ShopBarterCompleted(ShopPurchase Purchase, long ShopVersion, ItemStack Payment, Guid ConsumptionId) : ServerEvent;
public sealed record ServicePurchased(long PlayerId, ServiceKind Service, long Paid, long WalletVersion) : ServerEvent;
