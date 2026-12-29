using System;
using System.Linq;
using System.Net;
using Microsoft.Xna.Framework;
using StardewValley;

internal sealed partial class Pair
{
    // Validate the expected checkpoint on both peers before walking, buying or sleeping.
    private sealed record FarmVisit(string Step, IPAddress Address, int Day, int Gold)
    {
        public void Check(Pair a, Pair b)
        {
            Require(a.host.Value.stats.DaysPlayed == Day && b.host.Value.stats.DaysPlayed == Day &&
                a.team.Value.money.Value == Gold && b.team.Value.money.Value == Gold,
                $"Step {Step} requires day {Day} and {Gold}g on the shared test farm");
        }
    }

    public static void RunFarmStep(int port, string step, IPAddress address)
    {
        var (day, gold) = step switch
        {
            "spring" or "spring-resume" or "spring-market" => (1, 0),
            "ranch-funds" => (2, 195),
            "income-0" => (4, 585),
            "income-1" => (29, 5460),
            "coop-store" or "coop-build" or "well-build" => (50, 10290),
            "well-ready" => (51, 7790),
            "well-confirm" => (52, 7790),
            "coop-ready" => (50, 1390),
            "coop-stock" => (53, 1390),
            "coop-care" => (53, 340),
            "coop-confirm" => (57, 390),
            _ => throw new ArgumentException("Unknown farm step " + step)
        };
        var visit = new FarmVisit(step, address, day, gold);
        if (step is "spring" or "spring-resume")
            Spring(port, step == "spring-resume", visit);
        else if (step is "income-0" or "income-1")
            ForageJourney(port, "income", step == "income-0" ? 25 : 21, visit);
        else
            ForageJourney(port, step, 1, visit);
    }

    // An ordinary farm. All funds come from the players' own spring and
    // summer shipments. No fixture supplies a building, tools or animals.
    private sealed partial class ForageWalk
    {
        private static int FirstEggId(Pair p) => Hen(p).type.Value switch
        {
            "White Chicken" => 176, "Brown Chicken" => 180,
            _ => throw new InvalidOperationException("unexpected breed")
        };

        private void Carpenter()
        {
            Require(a.team.Value.money.Value == 10290, "expected earnings through summer 21");
            // Wood and stone stack to 99. Store two items to free up space.
            Go("Farm");
            Stow(11);
            Go("Farm");
            Stow(7, 5);
            WaitForTime(900, 1600);
            Go("Farm");
            Go("Backwoods");
            Go("Mountain");
            Go("ScienceHouse");
            Approach(a, 8, 20, 0);
        }

        private void BuildCoop()
        {
            void BuyMaterial(string id, int count, int total, int gold)
            {
                int slot = Enumerable.Range(0, a.Actor.Items.Count).First(i =>
                    id == "390" ? a.Actor.Items[i]?.ItemId == id : a.Actor.Items[i] == null);
                Buy(a, slot, id, id == "388" ? 10 : 20, count);
                Require(Held(a, "(O)" + id) == total && a.team.Value.money.Value == gold &&
                    b.team.Value.money.Value == gold, "construction materials " + id);
            }

            BuyMaterial("388", 300, 300, 7290);
            BuyMaterial("390", 95, 100, 5390);
            ClickBlueprint(a, "Coop", 60, 40);
            a.ReceiveTeam();
            a.ReceiveFarm();
            foreach (var p in new[] { a, b })
            {
                p.ReceiveFarm();
                if (p == a) p.ReceiveBag();
                p.ReceiveTeam();
                var coop = p.Map.buildings.Single(h => h.buildingType.Value == "Coop");
                Require(coop.daysOfConstructionLeft.Value == 3 && coop.indoors.Value == null &&
                    p.team.Value.money.Value == 1390, "new shared coop or construction charge");
            }
            Require(Held(a, "(O)388") == 0 && Held(a, "(O)390") == 0, "unspent wood or stone");
            Go("Mountain");
            Go("Backwoods");
            Go("Farm");
            Go("Cabin");
        }

        private static AnimalHouse Coop(Pair viewer) =>
            (AnimalHouse)viewer.Map.buildings.Single(h => h.buildingType.Value == "Coop").indoors.Value;

        private static FarmAnimal Hen(Pair viewer) => Coop(viewer).animals.Pairs.Single().Value;

        private void FinishCoop()
        {
            for (int left = 2; left >= 0; left--)
            {
                // The construction timer replaces the building in the shared dictionary.
                Rest(changes: 2);
                foreach (var p in new[] { a, b })
                {
                    var building = p.Map.buildings.Single(h => h.buildingType.Value == "Coop");
                    Require(building.daysOfConstructionLeft.Value == left &&
                        (building.indoors.Value != null) == (left == 0), "coop ready date");
                }
            }
            Require(Coop(a).NameOrUniqueName == Coop(b).NameOrUniqueName && !Coop(a).animals.Pairs.Any(),
                "new coop must be shared and empty");
            WaitForTime(900, 1500);
            Go("Farm");
            Go("Forest");
            Go("AnimalShop");
        }

        private void StockCoop()
        {
            Buy(b, 0, "178", 50, 5);
            PurchaseAtRanch("White Chicken", 800, "春芽", false, siteFirst: false);
            foreach (var p in new[] { a, b })
                Require(p.team.Value.money.Value == 340 && Hen(p).age.Value == 0 && Hen(p).Name == "春芽" &&
                    FirstEggId(p) == FirstEggId(a) && Hen(p).ownerID.Value == 1, "chicken purchase");
            Go("Forest");
            Go("Farm");
            Go("Cabin");
        }

        private void CoopVisit(bool collect)
        {
            Go("Farm");
            foreach (var p in new[] { a, b }) Approach(p, 61, 43, 0);
            void Warp(Pair p, short x, short y, string name, byte flags) =>
                p.Send(5, w => { w.Write(x); w.Write(y); w.Write(name); w.Write(flags); });
            void Together(short x, short y, string name, byte flags)
            {
                Warp(a, x, y, name, flags);
                b.PeerEdit(1);
                Warp(b, x, y, name, flags);
                b.PeerEdit(1);
                a.PeerEdit(2);
            }
            Together(3, 8, Coop(a).NameOrUniqueName, 33);
            here = Coop(a);
            var who = collect ? a : b;
            var other = who == a ? b : a;
            who.Activate();
            var room = Coop(who);
            Game1.currentLocation = who.Actor.currentLocation = room;
            Game1.timeOfDay = 900;
            int x = collect ? 4 : 6, y = collect ? 7 : 3;
            Approach(who, x, y, 1);
            string item = collect ? "(O)" + FirstEggId(who) : "(O)178";
            int before = Held(who, item);
            if (!collect)
                who.Actor.CurrentToolIndex = Enumerable.Range(0, who.Actor.Items.Count)
                    .First(i => who.Actor.Items[i]?.QualifiedItemId == item);
            who.owner.MarkClean();
            who.owner.TickTree();
            Require(room.checkAction(new xTile.Dimensions.Location(x, y), Game1.viewport, who.Actor) &&
                Held(who, item) == before + (collect ? 1 : -1), "native coop prediction " + item);
            who.SendBag();
            who.ReceiveBag();
            Require(Held(who, item) == before, "inventory alone changed a coop");
            who.SendFarm();
            who.ReceiveFarm();
            other.ReceiveFarm();
            other.ReceiveFarm();
            who.ReceiveBag();
            if (collect)
            {
                Require(Held(a, item) == 1 && Held(b, item) == 0 &&
                    Hen(a).currentProduce.Value == null && Hen(b).currentProduce.Value == null &&
                    !Coop(a).objects.ContainsKey(new Vector2(x, y)) && !Coop(b).objects.ContainsKey(new Vector2(x, y)),
                    "shared egg collection");
            }
            else
            {
                Require(Held(who, item) == before - 1 &&
                    Coop(a).objects[new Vector2(x, y)].ItemId == "178" && Coop(b).objects[new Vector2(x, y)].ItemId == "178",
                    "both peers must see hay");
                Approach(who, 3, 7, 1);
                Pet(who, room, Hen(who));
                who.SendFarm();
                who.ReceiveFarm();
                other.ReceiveFarm();
                who.ReceiveBag();
                Require(Hen(a).wasPet.Value && Hen(b).fullness.Value == 255, "non-owner care");
            }
            Console.WriteLine(collect ? "CHECK native egg collected" : "CHECK native hay and pet");
            foreach (var p in new[] { a, b }) Approach(p, 2, 9, 1);
            Together(61, 43, "Farm", 32);
            here = a.Map;
            Require(Tile(who).X == 61 && Tile(who).Y == 43.25f, "coop exit");
        }

        private void FirstEgg()
        {
            for (int age = 1; age <= 3; age++)
            {
                CoopVisit(false);
                Go("Cabin");
                // Age and reset care, remove the consumed hay, and on day
                // three project the hen's first unclaimed egg.
                Rest(changes: age == 3 ? 3 : 2);
                foreach (var p in new[] { a, b })
                    Require(!Coop(p).objects.ContainsKey(new Vector2(6, 3)) &&
                        Coop(p).objects.ContainsKey(new Vector2(4, 7)) == (age == 3) &&
                        Hen(p).age.Value == age && Hen(p).currentProduce.Value == (age == 3 ? FirstEggId(p).ToString() : null),
                        "first egg at maturity");
            }
            CoopVisit(true);
            ShipStacks(new[] { WithSlot(new Stop("Farm", 61, 43, FirstEggId(a), -5, 0, 1, 0)) }, 1, changes: 1);
        }

        private void VerifyCoop()
        {
            foreach (var p in new[] { a, b })
                Require(p.host.Value.stats.DaysPlayed == 57 && Hen(p).age.Value == 4 &&
                    p.team.Value.money.Value == 390 && Held(p, "(O)" + FirstEggId(p)) == 0 && Hen(p).Name == "春芽" &&
                    Hen(p).currentProduce.Value == null, "sold egg or hen state after restart");
            Require(Held(a, "(O)178") == 0 && Held(b, "(O)178") == 2, "remaining hay");
        }

        internal void CoopJourney(string phase)
        {
            switch (phase)
            {
                case "coop-store": Carpenter(); break;
                case "coop-build": BuildCoop(); break;
                case "coop-ready": FinishCoop(); break;
                case "coop-stock": StockCoop(); break;
                case "coop-care": FirstEgg(); VerifyCoop(); break;
                case "coop-confirm": VerifyCoop(); break;
                default: throw new ArgumentOutOfRangeException(nameof(phase));
            }
        }
    }
}
