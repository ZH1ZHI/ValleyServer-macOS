using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Netcode;
using StardewValley;
using StardewValley.Internal;

internal sealed partial class Pair
{
    private static int CartRows(Pair who)
    {
        var stock = who.team.Value.synchronizedShopStock;
        var entries = (StardewValley.Network.NetStringDictionary<int, NetInt>)stock.GetType()
            .GetField("stockDictionary", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(stock);
        return entries.Count();
    }

    private sealed partial class ForageWalk
    {
        // Independent list of relevant Community Center and hull ingredients.
        private static readonly HashSet<string> StockItems = new(
            ("186 182 174 438 440 442 432 428 426 424 340 344 613 634 635 636 637 638 " +
            "156 715 716 717 718 719 720 721 722 723 372 334 335 336 337 787 768 769 " +
            "724 259 430 228 194 422 392 725 348 446 397 421 444 709 145 143 706 699 " +
            "136 142 700 698 131 130 150 701 140 132 148 128 164 734 376 262 266 420 702").Split(' ').Select(s => "(O)" + s));

        internal static void CheckCartCatalog()
        {
            // Independently ask the installed shop builder for the same
            // calendar sample as CartTests. No save or server is involved.
            const string expected = "F87BB6CA4E32C3CAB72F5C723A28B02AB739095A37144EEB452F471CFB475743";
            var trace = new StringBuilder();
            var previous = (Game1.uniqueIDForThisGame, Game1.stats.DaysPlayed, Game1.dayOfMonth);
            try
            {
                foreach (ulong game in new ulong[] { 1, 123456789, 3093651782668433501, long.MaxValue,
                    5736296036823493, 922337203685488538, 43965006731342, 97162964382 })
                {
                    Game1.uniqueIDForThisGame = game;
                    for (uint day = 5; day <= 112 * 4; day += day % 7 == 5 ? 2u : 5u)
                    {
                        Game1.stats.DaysPlayed = day;
                        Game1.dayOfMonth = (int)((day - 1) % 28 + 1);
                        var entries = ShopBuilder.GetShopStock("Traveler").Take(10)
                            .Select((row, i) => (Item: Identity(row.Key), Shelf: i + 1, Offer: row.Value))
                            .Where(x => StockItems.Contains(x.Item.QualifiedItemId))
                            .Select(x => FormattableString.Invariant($"{x.Shelf}:{x.Item.ItemId}:{x.Offer.Price}:{x.Offer.Stock}"));
                        trace.Append(FormattableString.Invariant($"VISIT {game} {day} {string.Join(",", entries)}\n"));
                    }
                }
                Require(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trace.ToString()))) == expected,
                    "stock client differs from the 1024-visit catalog");
                Console.WriteLine("PASS ShopBuilder 1024 visits, 2246 offers, 73 materials");
            }
            finally
            {
                (Game1.uniqueIDForThisGame, Game1.stats.DaysPlayed, Game1.dayOfMonth) = previous;
            }
        }

        internal void CartFunds()
        {
            Go("Farm");
            Stow(10);
            Earn(3);
            Require(a.team.Value.money.Value == 780 && b.team.Value.money.Value == 780, "cart funds");
        }

        private static int ShopClock(Pair who)
        {
            // In the headless pair, the renderer does not run the usual
            // world-to-local clock update. Use only the received farm state.
            int day = (int)who.host.Value.stats.DaysPlayed;
            Game1.uniqueIDForThisGame = (ulong)who.WorldField<NetLong>("uniqueIDForThisGame").Value;
            Game1.stats.DaysPlayed = (uint)day;
            Game1.dayOfMonth = (day - 1) % 28 + 1;
            Game1.season = (Season)((day - 1) / 28 % 4);
            Game1.year = (day - 1) / 112 + 1;
            Game1.timeOfDay = who.WorldField<NetInt>("timeOfDay").Value;
            return day;
        }

        private static Dictionary<ISalable, ItemStockInformation> Stock(Pair who, bool open = false)
        {
            who.Activate();
            Game1.currentLocation = who.Actor.currentLocation = who.outside.Value;
            var forest = (StardewValley.Locations.Forest)who.outside.Value;
            int day = ShopClock(who);
            Require(forest.ShouldTravelingMerchantVisitToday() && forest.travelingMerchantDay,
                "missing scheduled cart on " + day);
            if (open)
            {
                var anchor = forest.GetTravelingMerchantCartTile();
                var tile = new xTile.Dimensions.Location(anchor.X + 4, anchor.Y + 1);
                Game1.activeClickableMenu = null;
                Require(forest.checkAction(tile, Game1.viewport, who.Actor) &&
                    Game1.activeClickableMenu is StardewValley.Menus.ShopMenu { ShopId: "Traveler" },
                    "could not open the stock Traveler menu");
                var menu = (StardewValley.Menus.ShopMenu)Game1.activeClickableMenu;
                Game1.activeClickableMenu = null;
                return menu.itemPriceAndStock;
            }
            var stock = ShopBuilder.GetShopStock("Traveler");
            who.Actor.team.synchronizedShopStock.UpdateLocalStockWithSyncedQuanitities("Traveler", stock);
            return stock;
        }

        private static Item Identity(ISalable sale) => sale as Item ?? throw new Exception("unexpected inventory type");

        private static void VerifyStock(Pair who, string id, int amount)
        {
            var stock = Stock(who);
            int count = stock.Where(s => s.Key is Item i && i.QualifiedItemId == id).Sum(s => s.Value.Stock);
            Require(count == amount, $"remaining shared stock {id} was {count}, expected {amount}");
        }

        internal void CartBuy()
        {
            while (true)
            {
                Go("Farm");
                Go("Forest");
                Approach(a, 27, 12, 0);
                var stock = Stock(a, open: true);
                var deals = stock.Take(10).Where(s => s.Key is Item item && StockItems.Contains(item.QualifiedItemId)
                    && s.Value.Price <= 780 && s.Value.Stock > 0).OrderBy(o => o.Value.Price).ToArray();
                if (deals.Length > 0)
                {
                    var (article, offer) = deals[0];
                    var item = Identity(article);
                    string id = item.QualifiedItemId;
                    int left = offer.Stock - 1;
                    VerifyStock(b, id, offer.Stock);
                    Buy(a, 0, id, offer.Price, reserve: () =>
                        a.Actor.team.synchronizedShopStock.OnItemPurchased("Traveler", article, stock, 1), article: item);
                    foreach (var player in new[] { a, b }) VerifyStock(player, id, left);
                    Console.WriteLine($"CART {id} stock {left + 1} price {offer.Price} left {left}");
                    CheckCart();
                    return;
                }
                Go("Farm");
                Go("Cabin");
                do
                {
                    Rest();
                    Require(a.host.Value.stats.DaysPlayed <= 112, "no affordable relevant stock in first year");
                }
                while (a.host.Value.stats.DaysPlayed % 7 is not (0 or 5));
            }
        }

        internal void ResetCart()
        {
            CheckCart();
            int gold = a.team.Value.money.Value;
            string item = a.Actor.Items[0].QualifiedItemId;
            Require(CartRows(a) == 1 && CartRows(b) == 1, "missing stock before settlement");
            Go("Farm");
            Go("Cabin");
            Rest();
            foreach (var player in new[] { a, b })
                Require(CartRows(player) == 0 && player.team.Value.money.Value == gold, "stale cart after settlement");
            Require(a.Actor.Items[0]?.QualifiedItemId == item && b.Actor.Items[0] == null, "overnight cart item");
        }

        internal void CheckCart()
        {
            string id = a.Actor.Items[0]?.QualifiedItemId;
            Require(StockItems.Contains(id) && a.Actor.Items[0].Stack == 1 && b.Actor.Items[0] == null,
                "cart owner or purchased quantity");
            // The stock builder can already have removed a sold-out row
            // before the explicit synchronized-stock pass.
            int left = Stock(a).Where(s => s.Key is Item i && i.QualifiedItemId == id).Sum(s => s.Value.Stock);
            Require(left is 0 or 4, "stock was not reduced by exactly one");
            int amount = 780 - a.team.Value.money.Value;
            foreach (var player in new[] { a, b })
            {
                VerifyStock(player, id, left);
                Require(player.team.Value.money.Value == 780 - amount, "inconsistent wallets on rejoin");
            }
            Console.WriteLine($"REMAINING {id} price {amount} left {left}");
        }
    }
}
