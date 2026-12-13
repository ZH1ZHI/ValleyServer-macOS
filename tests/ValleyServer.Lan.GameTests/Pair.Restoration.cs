using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;

internal sealed partial class Pair
{
    private sealed partial class ForageWalk
    {
        private sealed record Need(int Bundle, int Room, int Slot, int Number, int Quantity, int Required)
        {
            internal string Id => "(O)" + Number;
        }

        // Read the same standard bundle definitions as the installed game.
        // The destination is always a slot that is empty in the shared world.
        private static Need[] MarketList()
        {
            var result = new List<Need>();
            foreach (var entry in DataLoader.Bundles(Game1.content))
            {
                int bundle = int.Parse(entry.Key.Split('/')[1]);
                int room = bundle switch
                {
                    4 or 5 => 0, >= 6 and <= 11 => 2, 20 or 22 => 3, >= 31 and <= 35 => 5,
                    _ => -1
                };
                if (room == -1) continue;
                var fields = entry.Value.Split('/');
                var ingredients = fields[2].Split(' ');
                int required = int.TryParse(fields[4], out var count) ? count : ingredients.Length / 3;
                for (int i = 0; i < ingredients.Length; i += 3)
                {
                    int number = int.Parse(ingredients[i]);
                    // Reserve apples and pomegranates for the Bulletin Board.
                    if (bundle == 5 && number is 613 or 637) continue;
                    if (ingredients[i + 2] != "0" || !StockItems.Contains("(O)" + number)) continue;
                    result.Add(new(bundle, room, i / 3, number, int.Parse(ingredients[i + 1]), required));
                }
            }
            return result.ToArray();
        }

        private static int Held(Pair player, string id) =>
            player.Actor.Items.Where(i => i?.QualifiedItemId == id && i.Quality == 0).Sum(i => i.Stack);

        private static bool Done(Pair player, int bundle)
        {
            var progress = player.world.Value.Bundles[bundle];
            return bundle is >= 23 and <= 26 ? progress[0] : progress.All(bit => bit);
        }

        private bool CompleteCenter() =>
            Enumerable.Range(0, 36).Except(new[] { 12, 18, 27, 28, 29, 30 }).All(i => Done(a, i) && Done(b, i));

        private static void CheckCenterStatus(Pair p, bool restored)
        {
            Require(p.host.Value.hasCompletedCommunityCenter() == restored &&
                p.Actor.hasCompletedCommunityCenter() == restored, "native Community Center status for " + p.id);
        }

        internal void VerifyCenter()
        {
            Require(CompleteCenter(), "missing completed room");
            foreach (var viewer in new[] { a, b })
            {
                CheckCenterStatus(viewer, true);
                Require(viewer.Actor.mailReceived.Contains("willyBackRoomInvitation") &&
                    viewer.host.Value.mailReceived.Contains("willyBackRoomInvitation") &&
                    !viewer.host.Value.mailReceived.Contains("willyBoatFixed"), "boat invitation or early opening");
            }
        }

        private static readonly Need[] ShipParts =
        {
            new(-1, -1, 0, 337, 5, 0), new(-1, -1, 1, 787, 5, 0), new(-1, -1, 2, 709, 200, 0)
        };

        private static bool HaveParts(Pair player) =>
            ShipParts.All(part => Held(player, part.Id) == part.Quantity);

        private void MarketDay(Need[] possible, bool boat)
        {
            Go("Farm");
            Go("Forest");
            Approach(a, 27, 12, 0);
            var today = Stock(a, open: true);
            var deliveries = new List<(Need Need, Stop Item)>();
            foreach (var (sale, info) in today.Take(10).ToArray())
            {
                var id = Identity(sale).QualifiedItemId;
                var need = possible.FirstOrDefault(n => n.Id == id);
                if (need == null || need.Number == 709) continue; // hardwood comes from the Woods
                if (!boat)
                {
                    var slots = a.world.Value.Bundles[need.Bundle];
                    if (slots[need.Slot] || slots.Count(s => s) + deliveries.Count(d => d.Need.Bundle == need.Bundle)
                        >= need.Required) continue;
                }
                int owned = Held(a, id) + Held(b, id);
                if (owned >= need.Quantity) continue;
                var buyer = boat || Held(a, id) > 0 ? a : Held(b, id) > 0 ? b :
                    a.Actor.Items.Count(i => i == null) >= b.Actor.Items.Count(i => i == null) ? a : b;
                var stop = WithSlot(new Stop("Forest", 27, 11, need.Number, 0, need.Slot, (int)buyer.id, 0,
                    Units: need.Quantity));
                if (buyer == b) Approach(b, 27, 12, 0);
                var stock = buyer == a ? today : Stock(b, open: true);
                var (article, offer) = stock.Single(s => s.Key is Item row && row.QualifiedItemId == id);
                int take = Math.Min(need.Quantity - owned, offer.Stock);
                int left = offer.Stock - take;
                Require(take > 0 && offer.Price == info.Price && buyer.team.Value.money.Value >= offer.Price * take,
                    $"unaffordable {id} on day {a.host.Value.stats.DaysPlayed} at Forest 27,11");
                VerifyStock(buyer == a ? b : a, id, offer.Stock);
                Buy(buyer, stop.Slot, id, offer.Price, take,
                    () => buyer.Actor.team.synchronizedShopStock.OnItemPurchased("Traveler", article, stock, take),
                    Identity(article));
                foreach (var player in new[] { a, b }) VerifyStock(player, id, left);
                Require(Held(buyer, id) == owned + take, "stack after shopping " + id);
                Console.WriteLine($"CART day {a.host.Value.stats.DaysPlayed} buyer {buyer.id} {id} x{take} left {left}");
                if (!boat && owned + take == need.Quantity) deliveries.Add((need, stop));
            }
            if (deliveries.Count != 0)
            {
                Go("Town");
                foreach (var group in deliveries.GroupBy(d => d.Need.Bundle))
                {
                    var order = group.First().Need;
                    bool last = possible.Where(n => n.Room == order.Room && n.Bundle != order.Bundle)
                        .All(n => Done(a, n.Bundle));
                    Donate(order.Bundle, order.Room, group.Select(d => d.Item).ToArray(), last);
                }
                Go("BusStop");
            }
            Go("Farm");
            Go("Cabin");
        }

        internal void Markets(int days, bool boat = false)
        {
            var possible = boat ? ShipParts : MarketList();
            if (boat) VerifyCenter();
            for (int i = 0; i < days; i++)
            {
                if (a.host.Value.stats.DaysPlayed % 7 is 0 or 5) MarketDay(possible, boat);
                if (boat && Held(a, "(O)709") < 200)
                {
                    Go("Farm");
                    Go("Forest");
                    Go("Woods");
                    Pick(Hardwood with { Player = 1 }, 2);
                    Go("Forest");
                    Go("Farm");
                    Go("Cabin");
                }
                bool complete = CompleteCenter();
                if (!boat)
                    foreach (var p in new[] { a, b }) CheckCenterStatus(p, false);
                Rest();
                foreach (var p in new[] { a, b }) CheckCenterStatus(p, complete);
                Require(CartRows(a) == 0 && CartRows(b) == 0, "expired cart shelf");
                if (boat ? HaveParts(a) : complete) break;
            }
            foreach (var n in possible)
            {
                if (!boat && a.world.Value.Bundles[n.Bundle][n.Slot]) continue;
                int left = n.Quantity - Held(a, n.Id) - Held(b, n.Id);
                if (left <= 0) continue;
                string source = n.Number == 709 ? "Woods 54,14 gather" : "Forest 27,11 shop";
                string purpose = boat ? "repair" : $"bundle {n.Bundle}/{n.Slot}";
                Console.WriteLine($"PENDING day {a.host.Value.stats.DaysPlayed} {source} {n.Id} x{left} for {purpose}");
            }
        }
    }
}
