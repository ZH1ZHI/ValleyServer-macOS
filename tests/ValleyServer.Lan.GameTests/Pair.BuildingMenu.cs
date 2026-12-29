using System;
using System.Linq;
using StardewValley;
using StardewValley.Menus;

internal sealed partial class Pair
{
    private static string BuildMenu(int port, Pair a, Pair b, string scenario)
    {
        a.Join(port, 1, "ScienceHouse");
        b.Join(port, 2, "ScienceHouse");
        b.Peer(1);
        a.Peer(2);
        var walk = new ForageWalk(a, b, a.outside.Value);
        walk.OrderBlueprint(scenario);
        if (scenario == "well-menu")
        {
            walk.FinishWell();
            return "carpenter well, two shared mornings and a native watering can refill";
        }
        return "native carpenter selection, placement, material debit and synchronized farm";
    }

    private static string WellResume(int port, Pair a, Pair b)
    {
        b.Join(port, 2);
        a.Join(port, 1);
        b.Peer(1);
        a.Peer(2);
        foreach (var viewer in new[] { a, b })
            Require(viewer.Map.buildings.Single(h => h.buildingType.Value == "Well").daysOfConstructionLeft.Value == 0 &&
                viewer.Map.CanRefillWateringCanOnTile(61, 42) && viewer.team.Value.money.Value == 3100, "saved well");
        Require(((StardewValley.Tools.WateringCan)b.Actor.Items[3]).WaterLeft == 40, "lost water on rejoin");
        return "reverse rejoin with a working well, paid materials and full can";
    }

    private static string WellLayout(int port, Pair a, Pair b, bool resume)
    {
        (resume ? b : a).Join(port, resume ? 2 : 1);
        (resume ? a : b).Join(port, resume ? 1 : 2);
        a.Peer(2);
        b.Peer(1);
        if (!resume)
        {
            a.Board("!ranch move 60 40 64 40", "Moved");
            foreach (var viewer in new[] { a, b })
            {
                viewer.ReceiveFarm();
                viewer.ReceiveFarm();
                Require(!viewer.Map.CanRefillWateringCanOnTile(61, 42) &&
                    viewer.Map.CanRefillWateringCanOnTile(65, 42), "well did not move for both clients");
            }
            // Simulate a refill predicted just before the other player's edit.
            RejectStaleRefill(a);
            b.ConfirmDemolition(64, 40);
            a.ReceiveFarm();
            b.ReceiveFarm();
            RejectStaleRefill(b);
        }
        foreach (var viewer in new[] { a, b })
            Require(!viewer.Map.buildings.Any(h => h.buildingType.Value == "Well") &&
                !viewer.Map.CanRefillWateringCanOnTile(61, 42) && !viewer.Map.CanRefillWateringCanOnTile(65, 42) &&
                ((StardewValley.Tools.WateringCan)viewer.Actor.Items[3]).WaterLeft == 0, "removed well still usable");
        return "shared well move, confirmed removal and stale refill rejection" + (resume ? " on rejoin" : "");

        static void RejectStaleRefill(Pair who)
        {
            who.Activate();
            who.owner.MarkClean();
            who.owner.TickTree();
            var can = (StardewValley.Tools.WateringCan)who.Actor.CurrentTool;
            Require(can.WaterLeft == 0, "expected empty can");
            can.WaterLeft = can.waterCanMax;
            who.SendBag();
            who.ReceiveBag();
            Require(((StardewValley.Tools.WateringCan)who.Actor.Items[3]).WaterLeft == 0, "accepted a stale refill");
        }
    }

    private sealed partial class ForageWalk
    {
        internal void OrderBlueprint(string scenario)
        {
            bool separate = scenario == "carpenter-separate";
            string type = scenario == "well-menu" ? "Well" : scenario.Contains("barn") ? "Barn" : "Coop";
            int level = scenario.StartsWith("upgrade-") ? 1 : scenario.StartsWith("deluxe-") ? 2 : 0;
            string blueprint = (level == 1 ? "Big " : level == 2 ? "Deluxe " : "") + type;
            if (scenario == "carpenter-menu")
            {
                Buy(a, 0, "388", 10, 300);
                Buy(a, 1, "390", 20, 95);
            }
            Approach(a, 8, 20, 0);
            var rooms = new[] { a, b }.Select(p => level == 0 ? null :
                p.Map.buildings.Single(h => h.tileX.Value == 60).indoors.Value).ToArray();
            ClickBlueprint(a, blueprint, 60, 40);
            a.ReceiveTeam();
            a.ReceiveFarm();
            // Only consuming a held stack changes what the other player sees.
            if (scenario is not ("carpenter-menu" or "well-menu")) b.PeerEdit(1);
            foreach (var viewer in new[] { a, b })
            {
                viewer.ReceiveFarm();
                if (viewer == a) viewer.ReceiveBag();
                if (!separate || viewer == a) viewer.ReceiveTeam();
                var house = viewer.Map.buildings.Single(h => h.buildingType.Value == (level == 2 ? "Big " : "") + type);
                Require(house.tileX.Value == 60 && house.tileY.Value == 40 &&
                    (level == 0 ? house.daysOfConstructionLeft.Value == (type == "Well" ? 2 : 3) && house.indoors.Value == null :
                        house.daysUntilUpgrade.Value == 2 && house.indoors.Value is AnimalHouse &&
                        ReferenceEquals(house.indoors.Value, rooms[viewer == a ? 0 : 1])),
                    "authoritative building or project");
                Require(separate ? viewer.team.Value.individualMoney[viewer.id].Value == (viewer == a ? 3100 : 0) :
                    viewer.team.Value.money.Value == 3100, "construction balance");
            }
            Require(Held(a, "(O)388") == 10 && Held(a, "(O)390") == 0, "material charge");
        }

        internal void FinishWell()
        {
            Go("Mountain");
            Go("Backwoods");
            Go("Farm");
            Go("Cabin");
            for (int left = 2; left >= 0; left--)
            {
                if (left < 2) Rest(changes: 2);
                foreach (var viewer in new[] { a, b })
                {
                    var well = viewer.Map.buildings.Single(h => h.buildingType.Value == "Well");
                    Require(well.daysOfConstructionLeft.Value == left && well.indoors.Value == null &&
                        well.humanDoor.Value.X == -1 && well.animalDoor.Value.X == -1, "well timer or phantom door");
                    for (int x = 60; x < 63; x++)
                        for (int y = 40; y < 43; y++)
                            Require(viewer.Map.CanRefillWateringCanOnTile(x, y) == (left == 0), "well readiness");
                }
            }
            Go("Farm");
            Approach(b, 61, 43, 0);
            b.Activate();
            Game1.currentLocation = b.Actor.currentLocation = b.Map;
            using var preview = Contracts.Preview(b.Map, b.Map, b.Actor);
            b.Actor.CurrentToolIndex = 3;
            var can = (StardewValley.Tools.WateringCan)b.Actor.CurrentTool;
            Require(can.WaterLeft == 0, "expected an empty can");
            b.owner.MarkClean();
            b.owner.TickTree();
            can.DoFunction(b.Map, 61 * 64 + 32, 42 * 64 + 32, 0, b.Actor);
            Require(can.WaterLeft == 40, "client did not refill");
            b.SendBag();
            b.ReceiveBag();
            Require(((StardewValley.Tools.WateringCan)b.Actor.Items[3]).WaterLeft == 40, "server rejected refill");
        }

        private static IDisposable AtCounter(Pair who)
        {
            who.Activate();
            var shop = who.outside.Value;
            Game1.currentLocation = who.Actor.currentLocation = shop;
            ApplyCalendar(who);
            return Contracts.Preview(who.Map, shop, who.Actor);
        }

        private static void ClickBlueprint(Pair who, string blueprint, int x, int y)
        {
            using var preview = AtCounter(who);
            var shop = who.outside.Value;
            who.Actor.FacingDirection = 0;
            Require(shop.checkAction(new xTile.Dimensions.Location(8, 19), Game1.viewport, who.Actor)
                && shop.lastQuestionKey == "carpenter", "no carpenter counter");
            var question = (DialogueBox)Game1.activeClickableMenu;
            var construct = question.responses.Single(r => r.responseKey == "Construct");
            Game1.activeClickableMenu = null;
            Require(shop.answerDialogue(construct), "construct reply");
            var menu = (CarpenterMenu)Game1.activeClickableMenu;
            menu.SetNewActiveBlueprint(menu.Blueprints.Single(b => b.Id == blueprint));
            Require(!menu.readOnly && menu.CanBuildCurrentBlueprint() && menu.TargetLocation == who.Map,
                "unavailable blueprint");
            int before = who.Actor.Money;
            var button = menu.okButton.bounds.Center;
            menu.receiveLeftClick(button.X, button.Y, false);
            Contracts.FinishFade();
            Require(menu.onFarm && Game1.currentLocation == who.Map, "map preview");
            Contracts.PlacePointer(x, y);
            // Drop local visual changes from map loading. The client stays at the
            // counter on the host while the screen previews a different location.
            who.scene.MarkClean(); who.scene.TickTree();
            who.owner.MarkClean(); who.owner.TickTree();
            who.team.MarkClean(); who.team.TickTree();
            menu.receiveLeftClick(Game1.getMouseX(), Game1.getMouseY(), false);
            if (blueprint is "Coop" or "Barn" or "Well")
            {
                who.SendTeam();
                who.ReceiveTeam();
                Require(who.team.Value.buildLock.IsLockHeld(), "no construction lock");
                who.team.Value.buildLock.Update(who.Map);
            }
            Require(!who.team.Value.buildLock.IsLockHeld() && who.Actor.Money == before - menu.Blueprint.BuildCost,
                "native construction callback did not finish");
            who.SendTeam();
            who.SendFarm();
            who.SendBag();
            Console.WriteLine($"CARPENTER {blueprint} {x} {y} {before - who.Actor.Money}");
        }
    }
}
