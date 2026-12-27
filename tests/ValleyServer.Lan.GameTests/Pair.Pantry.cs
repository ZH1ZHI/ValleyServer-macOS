using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

internal sealed partial class Pair
{
    private sealed partial class ForageWalk
    {
        // The ordinary bus journey leaves both players at the stop on Spring 12,
        // year three, with an earned balance of 285g. Reuse that exact world.
        private static readonly Vector2 Cauliflower = new(60, 18);
        private static readonly Vector2 Potato = new(61, 18);
        private static readonly Stop[] SpringProduce =
        {
            new("Town", 3, 53, 24, -75, 0, 1, 0), new("Forest", 70, 3, 188, -75, 1, 2, 9),
            new("Farm", 60, 18, 190, -75, 2, 1, 9), new("Farm", 61, 18, 192, -75, 3, 2, 0)
        };

        internal void CounterFunds()
        {
            Require(a.team.Value.money.Value == 195, "first sale");
            Go("Farm");
            Stow(10);
            Earn(2);
            Require(a.team.Value.money.Value == 585 && b.team.Value.money.Value == 585, "three days of sales");
        }

        private static void Purchase(Pair who, string qualified, int price, int count, int slot)
        {
            int day = ApplyCalendar(who);
            var map = who.outside.Value;
            var (x, y) = map.Name switch
            {
                "ScienceHouse" => (8, 19), "SeedShop" => (4, 18), "FishShop" => (4, 5), "AnimalShop" => (12, 15), "Forest" => (27, 11),
                _ => throw new InvalidOperationException("no counter in " + map.Name)
            };
            Contracts.PrepareCounter(who.Map);
            who.Actor.FacingDirection = 0;
            who.owner.MarkClean();
            who.owner.TickTree();
            Game1.locations.Add(map);
            Game1.activeClickableMenu = null;
            try
            {
                string context = $"{map.Name} {x},{y} day {day} item {qualified}";
                Require(map.checkAction(new xTile.Dimensions.Location(x, y), Game1.viewport, who.Actor),
                    "no counter action " + context);
                if (map.Name is "AnimalShop" or "ScienceHouse")
                {
                    bool ranch = map.Name == "AnimalShop";
                    Require(map.lastQuestionKey == (ranch ? "Marnie" : "carpenter") &&
                        Game1.activeClickableMenu is DialogueBox, "no supplies prompt " + context);
                    var dialogue = (DialogueBox)Game1.activeClickableMenu;
                    var supplies = dialogue.responses.Single(r => r.responseKey == (ranch ? "Supplies" : "Shop"));
                    Game1.activeClickableMenu = null;
                    Require(map.answerDialogue(supplies), "supplies " + context);
                }
                var store = Game1.activeClickableMenu as ShopMenu;
                string shop = map.Name switch { "Forest" => "Traveler", "ScienceHouse" => "Carpenter", _ => map.Name };
                Require(store?.ShopId == shop, "no merchandise " + context);
                var (item, offer) = store.itemPriceAndStock.Single(s => s.Key is Item i &&
                    i.QualifiedItemId == qualified && i is not StardewValley.Object { IsRecipe: true });
                Require(offer.Price == price && offer.Stock >= count, "stock or price " + context);
                if (map.Name != "Forest") Console.WriteLine($"COUNTER {context} unit {price} buyer {who.id}");
                ClickShelf(who, store, item, price, count, slot);
            }
            finally
            {
                Game1.locations.Remove(map);
                Game1.activeClickableMenu = null;
                Game1.dialogueUp = false;
                who.Actor.CanMove = true;
            }
        }

        private static void ClickShelf(Pair who, ShopMenu store, ISalable item, int price, int count, int slot)
        {
            // Let the menu finish opening. All clicks and scrolling stay
            // inside the managed menu, without mouse or keyboard events.
            Game1.dialogueUp = false;
            store.update(new GameTime(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(350)));
            int index = store.forSale.IndexOf(item);
            for (int i = 0; i < index && index >= store.currentItemIndex + store.forSaleButtons.Count; i++)
                store.receiveScrollWheelAction(-1);
            int visible = index - store.currentItemIndex;
            Require(visible >= 0 && visible < store.forSaleButtons.Count, "missing shelf " + item.QualifiedItemId);
            var button = store.forSaleButtons[visible].bounds.Center;
            int initial = who.Actor.Money;
            who.team.MarkClean();
            who.team.TickTree();
            for (int i = 1; i <= count; i++)
            {
                store.receiveLeftClick(button.X, button.Y);
                Require(store.heldItem?.QualifiedItemId == item.QualifiedItemId && store.heldItem.Stack == i &&
                    who.Actor.Money == initial - i * price, "wrong cursor stack or price " + item.QualifiedItemId);
            }
            // The menu itself predicted the money and any shared stock edits.
            who.SendTeam();
            who.ReceiveTeam();
            Require(who.Actor.Money == initial, "unpaired shop debit");
            var dest = store.inventory.inventory[slot].bounds.Center;
            store.receiveLeftClick(dest.X, dest.Y);
            Require(store.heldItem == null && who.Actor.Items[slot]?.QualifiedItemId == item.QualifiedItemId,
                "purchase did not reach slot " + slot);
            Console.WriteLine($"CHECKOUT {who.id} {store.ShopId} {item.QualifiedItemId} x{count} slot {slot}");
        }

        private void Buy(Pair who, int slot, string product, int cost, int count = 1)
        {
            if (here.Name == "Forest") Approach(who, 27, 12, 0);
            else if (here.Name == "ScienceHouse") Approach(who, 8, 20, 0);
            else if (here.Name == "AnimalShop") Approach(who, 12, 16, 0);
            else Approach(who, 4, here.Name == "FishShop" ? 6 : 19, 0);
            who.Activate();
            Game1.currentLocation = who.outside.Value;
            who.Actor.currentLocation = Game1.currentLocation;
            var prior = who.Actor.Items[slot];
            int owned = prior?.Stack ?? 0;
            int before = who.team.Value.money.Value;
            string qualified = product.StartsWith("(") ? product : "(O)" + product;
            Require(prior == null || prior.QualifiedItemId == qualified && prior.Quality == 0, "no space for " + product);
            int total = cost * count;
            Purchase(who, qualified, cost, count, slot);
            who.SendBag();
            who.ReceiveBag();
            int stack = here.Name == "ScienceHouse" ? Math.Min(99, owned + count) : owned + count;
            Require(who.Actor.Items[slot]?.QualifiedItemId == qualified && who.Actor.Items[slot].Stack == stack,
                "missing purchase " + product);
            foreach (var viewer in new[] { a, b })
            {
                viewer.ReceiveTeam();
                Require(viewer.team.Value.money.Value == before - total, "unsettled purchase " + product);
            }
            Console.WriteLine($"PURCHASE {who.id} item {product} x{count} paid {total} balance {before - total}");
        }

        private static HoeDirt Plot(Pair p, Vector2 tile) => (HoeDirt)p.Map.terrainFeatures[tile];

        private void Garden()
        {
            var row = new[] { Cauliflower, Potato };
            Approach(a, 60, 17, 0);
            Approach(b, 61, 17, 0);
            a.Activate();
            Game1.currentLocation = a.Map;
            a.Actor.currentLocation = a.Map;
            foreach (var tile in row) a.Map.terrainFeatures.Add(tile, new HoeDirt());
            a.SendFarm();
            foreach (var tile in row) b.ReceiveFarm();
            // The server can correct a dry till prediction during rain.
            if (Plot(b, row[0]).state.Value != 0)
            {
                a.scene = a.ReceiveMap(false);
                here = a.Map;
            }
            a.ReceiveBag();
            Require(row.All(t => Plot(a, t).state.Value == Plot(b, t).state.Value), "till correction");
            if (Plot(a, row[0]).state.Value == 0)
            {
                b.Actor.CurrentToolIndex = 3;
                b.SendBag();
                b.ReceiveBag();
                a.PeerEdit(2);
                foreach (var tile in row) Plot(b, tile).state.Value = 1;
                b.SendFarm();
                b.ReceiveBag();
                foreach (var tile in row) a.ReceiveFarm();
                Require(((WateringCan)b.Actor.Items[3]).WaterLeft == 38, "two water charges");
            }
            Require(row.All(t => Plot(a, t).state.Value == 1 && Plot(b, t).state.Value == 1), "soil still dry");
        }

        private void Tend(Pair who, Vector2 tile, Action<HoeDirt> action)
        {
            who.Activate();
            Game1.currentLocation = who.Map;
            who.Actor.currentLocation = who.Map;
            who.owner.MarkClean();
            who.owner.TickTree();
            action(Plot(who, tile));
            who.SendFarm();
            a.ReceiveFarm();
            b.ReceiveFarm();
            who.ReceiveBag();
        }

        private void Sow(Pair who, Vector2 tile, int slot, string seed, string product)
        {
            Tend(who, tile, soil => soil.fertilizer.Value = "(O)370");
            Tend(who, tile, soil => soil.crop = new Crop(seed, (int)tile.X, (int)tile.Y, who.Map));
            Require(who.Actor.Items[slot] == null && who.Actor.Items[8]?.Stack == 2, "seed or soil debit");
            foreach (var p in new[] { a, b })
                Require(Plot(p, tile).fertilizer.Value == "(O)370" && Plot(p, tile).crop.indexOfHarvest.Value == product,
                    "wrong plot " + tile);
            Console.WriteLine($"PLANT {who.id} {seed} at {tile}");
        }

        internal void SowSpring()
        {
            VerifyBusProgress(285);
            Go("Town");
            Gather(a, SpringProduce[0]);
            Go("SeedShop");
            Buy(a, 9, "474", 80);
            Buy(b, 0, "475", 50);
            Go("Town");
            Go("BusStop");
            Go("Farm");
            Go("Forest");
            Gather(b, SpringProduce[1]);
            Go("Farm");
            Garden();
            Sow(a, Cauliflower, 9, "474", "190");
            Sow(b, Potato, 0, "475", "192");
            Go("Cabin");
        }

        internal void HarvestSpring()
        {
            VerifyBusProgress(155);
            // Hold both plants until after the spring 24 festival. Check both
            // serialized phase counters every morning, including mature days.
            for (int day = 1; day <= 13; day++)
            {
                Rest(changes: (day <= 12 ? 1 : 0) + (day <= 6 ? 1 : 0));
                foreach (var p in new[] { a, b })
                {
                    void CheckStage(Vector2 tile, int[] days)
                    {
                        var crop = Plot(p, tile).crop;
                        int progress = day, phase = 0;
                        while (phase < days.Length && progress >= days[phase]) progress -= days[phase++];
                        Require(crop.currentPhase.Value == phase &&
                            crop.dayOfCurrentPhase.Value == (phase == days.Length ? 0 : progress) &&
                            Plot(p, tile).state.Value == 1, $"day {day} crop {tile} on peer {p.id}");
                    }
                    CheckStage(Cauliflower, new[] { 1, 2, 4, 4, 1 });
                    CheckStage(Potato, new[] { 1, 1, 1, 2, 1 });
                }
            }
            Go("Farm");
            Approach(a, 60, 17, 0);
            Approach(b, 61, 17, 0);
            Tend(a, Cauliflower, soil => soil.crop = null);
            Tend(b, Potato, soil => soil.crop = null);
            foreach (var p in new[] { a, b })
                Require(Plot(p, Cauliflower).crop == null && Plot(p, Potato).crop == null &&
                    p.Actor.experiencePoints[0] == 8, "harvest or farming XP");
            Go("BusStop");
            Go("Town");
            Donate(0, 0, SpringProduce);
            VerifyPantry();
        }

        internal void VerifyPantry()
        {
            VerifyBusProgress(155);
            foreach (var p in new[] { a, b })
                Require(p.world.Value.Bundles[0].All(bit => bit) && p.Actor.Items[0] == null &&
                    p.Actor.Items[9] == null && p.Actor.experiencePoints[0] == 8, "pantry progress");
        }
    }
}
