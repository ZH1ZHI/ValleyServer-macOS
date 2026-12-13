using System;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Netcode;
using StardewValley;
using StardewValley.Tools;

internal sealed partial class Pair
{
    private sealed partial class ForageWalk
    {
        internal void RodFunds()
        {
            Require(a.team.Value.money.Value == 195, "first sale");
            Go("Farm");
            Stow(10);
            Earn(2);
            Require(a.team.Value.money.Value == 585 && b.team.Value.money.Value == 585, "three days of sales");
        }

        internal void RodShop()
        {
            WaitForTime(900, 1600);
            Go("Farm");
            Go("BusStop");
            Go("Town");
            Go("Beach");
            Go("FishShop");
            var offer = DataLoader.Shops(Game1.content)["FishShop"].Items.Single(i => i.ItemId == "(T)BambooPole");
            Require(string.IsNullOrEmpty(offer.Condition) && ItemRegistry.Create(offer.ItemId).salePrice() == 500,
                "stock bamboo pole offer");
            Buy(a, 0, offer.ItemId, 500);
            Go("Beach");
            SelectTool(a, 0);
            CheckRod();
        }

        // Use the stock item's NetEvents, object wire representation and
        // client-side prediction. No renderer, input hooks or server RPCs.
        private void Catch(int bankX, int bankY, int x, int y, int species, int difficulty, int slot, int size = 18)
        {
            Approach(a, bankX, bankY, 0);
            Require(here.doesTileHaveProperty(x, y, "Water", "Back") != null, "dry fishing tile");
            a.Activate();
            Game1.currentLocation = a.Actor.currentLocation = here;
            var rod = (FishingRod)a.Actor.CurrentTool;
            void Fire(string name) => ((NetEvent0)typeof(FishingRod).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(rod)).Fire();
            a.owner.MarkClean();
            a.owner.TickTree();
            rod.bobber.Value = new Vector2(64 * x + 32, 64 * y + 32);
            a.SendBag();
            int start = a.WorldField<NetInt>("timeOfDay").Value;
            WaitForTime(start + 10, 2400);
            Fire("beginReelingEvent");
            a.SendBag();
            string id = $"(O){species}";
            int before = a.Actor.Items[slot]?.Stack ?? 0;
            int grade = before == 0 ? 1 : 0;
            rod.pullFishFromWater(id, size, grade, difficulty, false, false, false, null, false, 1);
            a.SendBag();
            rod.doneFishing(a.Actor, true);
            a.Actor.caughtFish(id, size, false, 1);
            a.Actor.experiencePoints[1] += 20;
            if (before == 0) a.Actor.Items[slot] = ItemRegistry.Create(id, 1, grade);
            else
            {
                Require(a.Actor.Items[slot].QualifiedItemId == id, "different catch stack");
                a.Actor.Items[slot].Stack++;
            }
            a.SendBag();
            a.ReceiveBag();
            Require(a.Actor.Items[slot]?.QualifiedItemId == id && a.Actor.Items[slot].Stack == before + 1 &&
                a.Actor.Items[slot].Quality == 0, "host did not confirm one ordinary fish");
            Console.WriteLine($"CATCH {here.Name} ({x},{y}) {id} at {start} slot {slot} size {size}");
        }

        internal void RodCatch()
        {
            CheckRod();
            Catch(38, 36, 38, 39, 131, 30, 9, 6);
            CheckCatch();
        }

        internal void RepeatCatch()
        {
            CheckCatch();
            Catch(38, 36, 38, 39, 131, 30, 9, 8);
            CheckCatch(2);
        }

        internal void CheckCatch(int count = 1)
        {
            Require(a.Actor.CurrentTool is FishingRod && a.Actor.experiencePoints[1] == count * 5 &&
                a.Actor.fishCaught.TryGetValue("(O)131", out var stats) && stats[0] == count &&
                stats[1] == (count == 1 ? 6 : 8) && !b.Actor.fishCaught.ContainsKey("(O)131") &&
                a.Actor.Items[9]?.QualifiedItemId == "(O)131" && a.Actor.Items[9].Quality == 0 &&
                a.Actor.Items[9].Stack == count && b.Actor.experiencePoints[1] == 0 &&
                b.Actor.Items.All(i => i?.QualifiedItemId != "(O)131") &&
                a.team.Value.money.Value == 85 && b.team.Value.money.Value == 85, "sardine, skill or wallet");
        }

        internal void Lake(bool summer)
        {
            if (summer)
            {
                CheckLake(false);
                Go("BusStop");
                Go("Farm");
                Go("Cabin");
                while (a.host.Value.stats.DaysPlayed < 29) Rest();
                Require(a.host.Value.stats.DaysPlayed == 29, "first summer morning");
                Go("Farm");
                Go("BusStop");
            }
            else CheckRod();
            Go("Town");
            Go("Mountain");
            SelectTool(a, 0);
            int first = summer ? 700 : 136, second = summer ? 698 : 142;
            Catch(50, 9, 50, 12, first, summer ? 46 : 50, 9);
            Catch(50, 9, 50, 12, second, summer ? 78 : 15, 10);
            Go("Town");
            int offset = summer ? 2 : 0;
            Donate(7, 2, new Stop[] { new("Mountain", 50, 12, first, -4, offset, 1, 9),
                new("Mountain", 50, 12, second, -4, offset + 1, 1, 10) });
            CheckLake(summer);
        }

        internal void CheckLake(bool complete)
        {
            foreach (var player in new[] { a, b })
                Require(player.world.Value.Bundles[7].Length == 12 &&
                    player.world.Value.Bundles[7].Select((bit, i) => bit == (complete || i < 2)).All(ok => ok) &&
                    player.team.Value.money.Value == 85, "lake fish bundle or balance");
            Require(a.Actor.Items[0] is FishingRod && a.Actor.Items[9] == null && a.Actor.Items[10] == null &&
                a.Actor.fishCaught.Count() == (complete ? 4 : 2) && !b.Actor.fishCaught.Any() &&
                a.Actor.fishCaught.Pairs.All(pair => pair.Value.SequenceEqual(new[] { 1, 18 })) &&
                a.Actor.experiencePoints[1] == (complete ? 20 : 10) && b.Actor.experiencePoints[1] == 0,
                "lake fish consumption or skill");
        }

        internal void CheckRod()
        {
            Require(a.Actor.CurrentTool is FishingRod rod && rod.QualifiedItemId == "(T)BambooPole" &&
                rod.UpgradeLevel == 0 && a.Actor.experiencePoints[1] == 0 && b.Actor.Items.All(i => i is not FishingRod)
                && a.team.Value.money.Value == 85 && b.team.Value.money.Value == 85, "pole, skill or wallet");
        }
    }
}
