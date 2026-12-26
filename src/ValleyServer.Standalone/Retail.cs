using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

// A request describes one product. The actor, counter, prices, remaining stock,
// wallet and all slot contents are resolved in the engine's serialized turn.
public readonly record struct RetailSlot(int Index, int Quantity);
public sealed record RetailOrder(Guid SessionId, string ItemId, bool Selling, int Quantity, ItemQuality Quality,
    ImmutableArray<RetailSlot> Slots, long ExpectedBackpackVersion, long ExpectedMovementEpoch, string? RequestId = null)
    : TownCommand(SessionId, ExpectedBackpackVersion, ExpectedMovementEpoch)
{
    public CartSelection? Cart { get; init; }
}

public static class RetailCatalog
{
    public static bool IsShop(string location) => location is "ScienceHouse" or "SandyHouse" or "Town" or "SeedShop" or "Blacksmith" or "FishShop" or "Forest" or "AnimalShop";

    internal static bool CarpenterDay(long day) => day % 7 != 2;
    internal static bool RanchDay(long day) => day % 7 is not (1 or 2);

    private static bool SpringStallDay(long day) => day > 0 && (day - 1) % 112 == 12;

    private static (int Opens, int Closes) Hours(string location) => location switch
    {
        "SandyHouse" => (900, 2350),
        "Town" => (900, 1400),
        "Forest" => (600, 2000),
        "Blacksmith" or "AnimalShop" => (900, 1600),
        _ => (900, 1700)
    };

    internal static bool WithinHours(string location, int time)
    {
        var window = Hours(location);
        return window.Opens <= time && time < window.Closes;
    }

    // An available counter may still require a travel unlock, skill or stock.
    public static (int Opens, int Closes)? CounterHours(string location, long day)
    {
        if (day < 1 || !IsShop(location)) return null;
        bool available = location switch
        {
            "ScienceHouse" => CarpenterDay(day),
            "AnimalShop" => RanchDay(day),
            "Town" => SpringStallDay(day),
            "Forest" => TravelingCart.Visits(day),
            _ => true
        };
        return available ? Hours(location) : null;
    }

    // A zero price means this vendor does not trade in that direction.
    public static int UnitPrice(string location, string id, bool selling, ItemQuality quality, long day, Guid worldId = default)
    {
        if (!selling)
        {
            if (quality != ItemQuality.Normal) return 0;
            return (location, id) switch
            {
                ("SeedShop", _) when Orchard.Seeds.TryGetValue(id, out var tree) => tree.Price,
                ("ScienceHouse", "wood") when CarpenterDay(day) => day > 112 ? 50 : 10,
                ("ScienceHouse", "stone") when CarpenterDay(day) => day > 112 ? 100 : 20,
                ("SandyHouse", "seed-478") => 100, ("SandyHouse", "seed-486") => 400,
                ("SandyHouse", "seed-494") => 20, ("SandyHouse", "seed-802") => 150,
                ("Town", "seed-745") when SpringStallDay(day) => 100,
                ("Forest", "seed-347") when TravelingCart.Visits(day) && (day - 1) % 112 < 56 => 1000,
                ("SeedShop", "grass-starter") => 100,
                ("SeedShop", "turnip-seed") => 20,
                ("SeedShop", "bean-seed") => 60,
                ("SeedShop", _) when MarketCrop.Seeds.TryGetValue(id, out var crop) && crop.SoldOn(day) => crop.Cost,
                ("SeedShop", "fertilizer" or "retaining-soil") when day >= 15 => 100,
                ("SeedShop", "quality-fertilizer") when day > 112 => 150,
                ("Blacksmith", "ore") => day > 112 ? 150 : 75,
                ("FishShop", "bait") => 5,
                ("FishShop", "fishing-rod") => 500,
                ("AnimalShop", "milk-pail" or "shears") when RanchDay(day) => 1000,
                ("AnimalShop", "cc-178") when RanchDay(day) => 50,
                ("Forest", _) when worldId != Guid.Empty && TravelingCart.ByItem.ContainsKey(id) =>
                    TravelingCart.Offers(worldId, day).FirstOrDefault(p => p.ItemId == id)?.UnitPrice ?? 0,
                _ => 0
            };
        }

        int price = (location, id) switch
        {
            ("SeedShop", _) when Orchard.Products.TryGetValue(id, out var fruit) => fruit.SalePrice,
            ("SeedShop", _) when Orchard.Seeds.TryGetValue(id, out var tree) => tree.Price / 4,
            ("SeedShop", "grass-starter") => 50,
            ("SeedShop", "turnip") => 35, ("SeedShop", "bean") => 40,
            ("SeedShop", _) when MarketCrop.Seeds.TryGetValue(id, out var seed) => seed.SeedNumber == 431 ? 20 : seed.Cost / 2,
            ("SeedShop", _) when MarketCrop.Products.TryGetValue(id, out var product) => product.SalePrice,
            ("SeedShop", "turnip-seed") => 10, ("SeedShop", "bean-seed") => 30,
            ("SeedShop", "fertilizer") => 2, ("Blacksmith", "ore") => 5,
            ("SeedShop", "quality-fertilizer") => 10, ("SeedShop", "retaining-soil") => 4,
            ("FishShop", "bait") => 1, _ => 0
        };
        return quality switch
        {
            ItemQuality.Normal => price, ItemQuality.Silver => price * 5 / 4,
            ItemQuality.Gold => price * 3 / 2, ItemQuality.Iridium => price * 2, _ => 0
        };
    }
}

// Every touched slot retains its own flow, with a shared receipt and revision.
// The first flow ID is the receipt ID and (for purchases) the daily stock key.
public sealed record RetailReceipt(Guid Id, long PlayerId, string Shop, long Day, int UnitPrice, int Quantity,
    long WalletVersion)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestId { get; init; }

    internal static bool ValidRequestId(string value) => value.Length is >= 1 and <= 32 &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    // Keep the retry index in the existing operation ledger. Reopening a world
    // rebuilds it from validated flows without a separate deduplication file.
    internal static Guid Key(Guid world, long player, string request)
    {
        var name = FormattableString.Invariant($"retail/v1:{world:N}:{player}:{request}");
        return new Guid(SHA256.HashData(Encoding.ASCII.GetBytes(name)).AsSpan(0, 16));
    }

    internal static void Validate(WorldSnapshot world)
    {
        long lastWallet = 0;
        var bought = new Dictionary<(long Day, int Shelf), long>();
        foreach (var group in world.ItemFlows!.Where(f => f.Retail != null).GroupBy(f => f.WorldRevision))
        {
            var first = group.First();
            var receipt = first.Retail!;
            var item = first.Item;
            bool selling = first.Kind == ItemFlowKind.Consume;
            if (receipt.Shop == "Forest" && item.DefinitionId != "seed-347")
            {
                var offer = TravelingCart.Offers(world.WorldId, receipt.Day).FirstOrDefault(p => p.ItemId == item.DefinitionId);
                if (offer == null || selling) throw new InvalidDataException("Cart not offering item.");
                var key = (receipt.Day, offer.Shelf);
                long total = bought.GetValueOrDefault(key) + receipt.Quantity;
                if (total > offer.Stock) throw new InvalidDataException("Excess traveling cart stock.");
                bought[key] = total;
            }
            if (item.DefinitionId is ("fishing-rod" or "milk-pail" or "shears") && (selling || receipt.Quantity != 1 ||
                first.Change.Before != null || first.Change.After?.Instance is not { UpgradeLevel: 0, Charge: null } rod ||
                rod.Id == Guid.Empty || rod != new ItemInstance(rod.Id)))
                throw new InvalidDataException("Invalid tool receipt.");
            if (receipt.Id != first.OperationId || !world.WasPlayer(receipt.PlayerId) ||
                (receipt.RequestId is { } request && (!ValidRequestId(request) ||
                    receipt.Id != Key(world.WorldId, receipt.PlayerId, request))) ||
                receipt.Day < 1 || receipt.Day > world.Calendar.DayId || receipt.UnitPrice <= 0 ||
                receipt.UnitPrice != RetailCatalog.UnitPrice(receipt.Shop, item.DefinitionId, selling, item.Quality, receipt.Day, world.WorldId) ||
                receipt.Quantity != group.Sum(f => (long)f.Item.Quantity) ||
                receipt.WalletVersion <= lastWallet || receipt.WalletVersion > world.Wallet.Version ||
                group.Select(f => f.Change.Slot).Distinct().Count() != group.Count() ||
                group.Any(f => f.Retail != receipt || f.Kind != first.Kind || f.InventoryVersion != first.InventoryVersion ||
                    f.Change.InventoryId != InventoryModel.BackpackId(receipt.PlayerId) || f.Change.Slot >= 36 ||
                    f.Item.DefinitionId != item.DefinitionId || f.Item.Quality != item.Quality || f.Item.Instance != null ||
                    f.BarterOfferId != null || f.RecipeId != null || f.ClosedOperationId != null ||
                    (selling ? f.ShopDayId != null || f.RuleReference != "shop:sale" : f.ShopDayId != receipt.Day)))
                throw new InvalidDataException("Invalid retail receipt.");
            lastWallet = receipt.WalletVersion;
        }
    }
}
