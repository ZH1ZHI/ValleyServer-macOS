using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

internal sealed partial class Pair
{
    private sealed partial class ForageWalk
    {
        internal void SummerFunds()
        {
            VerifyPantry();
            Go("BusStop");
            Go("Farm");
            Approach(a, 60, 17, 0);
            Approach(b, 61, 17, 0);
            foreach (var tile in new[] { Cauliflower, Potato })
                Require(Plot(a, tile).crop == null && a.Map.terrainFeatures.Remove(tile), "clearing spring plot");
            a.SendFarm();
            a.ReceiveBag();
            b.ReceiveFarm();
            b.ReceiveFarm();
            Go("Cabin");
            while (a.host.Value.stats.DaysPlayed < 253) Rest();
            Earn(7);
            VerifyBusProgress(1765);
        }

        private void EnterShop()
        {
            WaitForTime(900, 1600);
            Go("Farm");
            Go("BusStop");
            Go("Town");
            Go("SeedShop");
        }

        internal void WheatShop()
        {
            int day = (int)a.host.Value.stats.DaysPlayed;
            Require((day - 1) % 112 == 56, "expected Fall 1 before wheat");
            EnterShop();
            Buy(a, 0, "483", 10, 10);
            Go("Town");
        }

        internal void Wheat()
        {
            var field = (from y in new[] { 26, 28 }
                         from x in Enumerable.Range(58, 5)
                         select new Plant(x, y, "483", 262, 4, 0, 1)).ToArray();
            SowGarden(field, fertilize: false);
            GrowGarden(field, 35);
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
        }

        internal void BuyHay()
        {
            WaitForTime(900, 1500);
            Go("Farm");
            Go("Forest");
            Go("AnimalShop");
            Buy(b, 0, "178", 50, 10);
        }

        internal void VerifyRanch()
        {
            foreach (var p in new[] { a, b })
            {
                Require(p.team.Value.money.Value == 85 && !p.host.Value.mailReceived.Contains("ccVault") &&
                    !p.Actor.mailReceived.Contains("canReadJunimoText"), "ranch balance or premature progress");
                var people = p.outside.Value.characters;
                Require(people.Count == 2 && people.Single(n => n.Name == "Marnie").Tile == new Vector2(12, 14) &&
                    people.Single(n => n.Name == "Shane").Tile == new Vector2(12, 17), "ranch residents");
            }
            Require(Held(a, "(O)178") == 0 && Held(b, "(O)178") == 10, "incorrect hay owner or quantity");
        }

        internal void HayShop()
        {
            BuyHay();
            Go("Forest");
            Go("Town");
            Donate(35, 5, new[] { new Stop("AnimalShop", 12, 15, 178, 0, 1, 2, 0, Units: 10) });
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
        }

        internal void SummerShop()
        {
            VerifyBusProgress(1765);
            EnterShop();
            Buy(a, 0, "479", 80, 6);
            Buy(a, 9, "369", 150, 5);
            Buy(b, 0, "480", 50);
            Buy(b, 9, "481", 80);
            Buy(b, 10, "482", 40);
            VerifyBusProgress(365);
            Go("Town");
        }

        private sealed record Plant(int X, int Y, string Seed, int Product, int Days, int Ingredient, int Owner,
            int Regrow = 0, int Grade = 0)
        {
            internal Vector2 Tile => new(X, Y);
        }

        private static Plant[] SummerGarden() => new[]
        {
            new Plant(58, 16, "479", 254, 12, 3, 1),
            new Plant(59, 16, "480", 256, 11, 0, 2, 4),
            new Plant(60, 16, "481", 258, 13, 2, 2, 4),
            new Plant(61, 16, "482", 260, 5, 1, 2, 3)
        }.Concat(Enumerable.Range(57, 5).Select(x => new Plant(x, 18, "479", 254, 12, 1, 1, Grade: 2))).ToArray();

        private void NearPlant(Pair who, Plant plant) => Approach(who, plant.X,
            plant.Y switch { 16 or 18 => 17, 20 or 22 => 21, 24 => 23, 26 or 28 => 27, _ => throw new ArgumentException() }, 0);

        private void SelectTool(Pair who, int index)
        {
            if (who.Actor.CurrentToolIndex == index) return;
            who.Actor.CurrentToolIndex = index;
            who.SendBag();
            who.ReceiveBag();
            (who == a ? b : a).PeerEdit(who.id);
            Require(who.Actor.CurrentToolIndex == index, "tool selection");
        }

        private void Water(Plant[] row)
        {
            foreach (var crop in row)
            {
                var tile = crop.Tile;
                Require(Plot(a, tile).state.Value == Plot(b, tile).state.Value, "different soil moisture");
                if (Plot(b, tile).state.Value == 1) continue;
                SelectTool(b, 3);
                var can = (WateringCan)b.Actor.Items[3];
                if (can.WaterLeft == 0)
                {
                    Approach(b, 71, 27, 0);
                    can.WaterLeft = 40;
                    b.SendBag();
                    b.ReceiveBag();
                    Require(((WateringCan)b.Actor.Items[3]).WaterLeft == 6, "refill");
                }
                NearPlant(b, crop);
                int before = ((WateringCan)b.Actor.Items[3]).WaterLeft;
                Plot(b, tile).state.Value = 1;
                b.SendFarm();
                b.ReceiveBag();
                a.ReceiveFarm();
                Require(((WateringCan)b.Actor.Items[3]).WaterLeft == before - 1 &&
                    Plot(a, tile).state.Value == 1, "water charge or moisture");
            }
        }

        private void SowGarden(Plant[] row, bool fertilize = true)
        {
            Go("BusStop");
            Go("Farm");
            SelectTool(a, 2);
            bool wet = false;
            foreach (var plant in row)
            {
                NearPlant(a, plant);
                var soil = new HoeDirt();
                soil.state.Value = wet ? 1 : 0;
                a.Map.terrainFeatures.Add(plant.Tile, soil);
                a.SendFarm();
                b.ReceiveFarm();
                if (Plot(b, plant.Tile).state.Value != soil.state.Value)
                {
                    a.scene = a.ReceiveMap(false);
                    here = a.Map;
                }
                a.ReceiveBag();
                wet = Plot(b, plant.Tile).state.Value == 1;
                Require(Plot(a, plant.Tile).state.Value == Plot(b, plant.Tile).state.Value, "wet till");
            }
            Water(row);
            int plain = 0;
            foreach (var plant in row)
            {
                var fertilizer = plant.Grade == 2 ? a : plain++ < 2 ? a : b;
                string input = plant.Grade == 2 ? "(O)369" : "(O)370";
                if (fertilize)
                {
                    NearPlant(fertilizer, plant);
                    Tend(fertilizer, plant.Tile, p => p.fertilizer.Value = input);
                }
                else input = null;
                var who = plant.Owner == 1 ? a : b;
                NearPlant(who, plant);
                Tend(who, plant.Tile, p => p.crop = new Crop(plant.Seed, plant.X, plant.Y, who.Map));
                foreach (var viewer in new[] { a, b })
                    Require(Plot(viewer, plant.Tile).crop.indexOfHarvest.Value == plant.Product.ToString() &&
                        (fertilize ? Plot(viewer, plant.Tile).fertilizer.Value == input :
                            string.IsNullOrEmpty(Plot(viewer, plant.Tile).fertilizer.Value)), "crop or fertilizer mismatch");
                Console.WriteLine($"PLANT {who.id} {plant.Seed} at {plant.Tile} with {input}");
            }
            Go("Cabin");
        }

        internal void SowSummer() => SowGarden(SummerGarden());

        private void CheckGrowth(Plant plant, int day)
        {
            int phase = 0, current = day;
            var lengths = Game1.cropData[plant.Seed].DaysInPhase.ToArray();
            while (phase < lengths.Length && current >= lengths[phase])
                current -= lengths[phase++];
            // The starter parsnip has a shorter server growth cycle.
            if (day >= plant.Days)
            {
                phase = lengths.Length;
                current = 0;
            }
            foreach (var p in new[] { a, b })
            {
                var crop = Plot(p, plant.Tile).crop;
                Require(crop.indexOfHarvest.Value == plant.Product.ToString() &&
                    crop.currentPhase.Value == phase && crop.dayOfCurrentPhase.Value == current &&
                    !crop.dead.Value && !crop.fullyGrown.Value,
                    $"growth day {day} seed {plant.Seed} tile {plant.Tile} peer {p.id}");
            }
        }

        private void GrowGarden(Plant[] row, int bundle)
        {
            for (int day = 1; day <= row.Max(plant => plant.Days); day++)
            {
                Rest();
                foreach (var plant in row) CheckGrowth(plant, day);
                var dry = row.Where(p => p.Days > day && Plot(a, p.Tile).state.Value == 0).ToArray();
                if (dry.Length == 0) continue;
                Go("Farm");
                Water(dry);
                Go("Cabin");
            }
            Go("Farm");
            foreach (var plant in row)
            {
                var who = plant.Owner == 1 ? a : b;
                NearPlant(who, plant);
                Tend(who, plant.Tile, soil =>
                {
                    if (plant.Regrow == 0) soil.crop = null;
                    else
                    {
                        soil.crop.dayOfCurrentPhase.Value = plant.Regrow;
                        soil.crop.fullyGrown.Value = true;
                    }
                });
                foreach (var p in new[] { a, b })
                {
                    var crop = Plot(p, plant.Tile).crop;
                    Require(plant.Regrow == 0 ? crop == null :
                        crop.fullyGrown.Value && crop.dayOfCurrentPhase.Value == plant.Regrow, "harvest projection");
                }
            }
            Stop Produce(Plant p)
            {
                var who = p.Owner == 1 ? a : b;
                int slot = Enumerable.Range(0, who.Actor.Items.Count).Single(i =>
                    who.Actor.Items[i]?.QualifiedItemId == "(O)" + p.Product && who.Actor.Items[i].Quality == p.Grade);
                int amount = p.Grade == 2 ? 5 : p.Product switch { 258 => 3, 262 => 10, _ => 1 };
                Require(who.Actor.Items[slot].Stack == amount, "harvest count");
                Console.WriteLine($"HARVEST {who.id} item {p.Product} x{amount} grade {p.Grade}");
                return new Stop("Farm", p.X, p.Y, p.Product, 0, p.Ingredient, p.Owner, slot,
                    p.Grade, p.Product == 258 ? 1 : amount);
            }
            var produce = row.GroupBy(p => (p.Product, p.Grade)).Select(g => Produce(g.First())).ToArray();
            Go("BusStop");
            Go("Town");
            if (bundle != 3) Donate(bundle, bundle == 35 ? 5 : 0, produce.Where(s => s.Quality == 0).ToArray());
            if (produce.Any(s => s.Quality == 2)) Donate(3, 0, produce.Where(s => s.Quality == 2).ToArray());
        }

        internal void HarvestSummer()
        {
            VerifyBusProgress(365);
            GrowGarden(SummerGarden(), 1);
            Require(b.Actor.Items.Single(item => item?.QualifiedItemId == "(O)258").Stack == 2, "surplus blueberries");
        }

        internal void FallFunds()
        {
            VerifyBusProgress(365);
            Go("BusStop");
            Go("Farm");
            int slot = Enumerable.Range(0, b.Actor.Items.Count).Single(i => b.Actor.Items[i]?.QualifiedItemId == "(O)258");
            ShipStacks(new[] { new Stop("Farm", 60, 16, 258, -79, 2, 2, slot) }, 2);
            VerifyBusProgress(465);
            Earn(7);
            VerifyBusProgress(2075);
        }

        internal void FallShop()
        {
            VerifyBusProgress(2075);
            EnterShop();
            Buy(a, 0, "490", 100, 6);
            Buy(a, 8, "370", 100, 2);
            Buy(a, 9, "369", 150, 5);
            Buy(b, 0, "487", 150);
            Buy(b, 8, "370", 100, 2);
            Buy(b, 9, "488", 20);
            Buy(b, 10, "492", 60);
            VerifyBusProgress(95);
            Go("Town");
        }

        private static Plant[] FallGarden() => new[]
        {
            new Plant(58, 20, "490", 276, 13, 2, 1),
            new Plant(59, 20, "487", 270, 14, 0, 2, 4),
            new Plant(60, 20, "488", 272, 5, 1, 2, 5),
            new Plant(61, 20, "492", 280, 10, 3, 2)
        }.Concat(Enumerable.Range(58, 5).Select(x => new Plant(x, 22, "490", 276, 13, 2, 1, Grade: 2))).ToArray();

        internal void SowFall() => SowGarden(FallGarden());
        internal void HarvestFall() => GrowGarden(FallGarden(), 2);

        internal void GoldFunds()
        {
            VerifyBusProgress(95);
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
            while (a.host.Value.stats.DaysPlayed < 309) Rest();
            Earn(2);
            VerifyBusProgress(929);
        }

        internal void GoldShop()
        {
            VerifyBusProgress(929);
            while (a.host.Value.stats.DaysPlayed < 337) Rest();
            EnterShop();
            Buy(a, 9, "369", 150, 5);
            VerifyBusProgress(179);
            Go("Town");
        }

        private static Plant[] Parsnips() => Enumerable.Range(58, 5)
            .Select(x => new Plant(x, 24, "472", 24, 3, 0, 1, Grade: 2)).ToArray();

        internal void SowGold() => SowGarden(Parsnips());
        internal void HarvestGold()
        {
            GrowGarden(Parsnips(), 3);
            VerifyProduce();
        }

        internal void VerifyProduce()
        {
            VerifyBusProgress(179);
            foreach (var p in new[] { a, b })
            {
                Require(p.host.Value.stats.DaysPlayed == 340 && p.Actor.Items[5]?.Stack == (p == a ? 5 : 10),
                    "unexpected day or parsnip seeds");
                foreach (int id in new[] { 0, 1, 2, 3, 13, 14, 15, 16 })
                    Require(p.world.Value.Bundles[id].All(bit => bit), $"player {p.id} missing bundle {id}");
                Require(p.world.Value.Bundles[4].All(bit => !bit) && p.world.Value.Bundles[5].All(bit => !bit),
                    "unearned pantry progress");
            }
        }
    }
}
