using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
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
        new ForageWalk(a, b, a.outside.Value).OrderBlueprint(scenario);
        return "native carpenter selection, placement, material debit and synchronized farm";
    }

    private sealed partial class ForageWalk
    {
        internal void OrderBlueprint(string scenario)
        {
            bool separate = scenario == "carpenter-separate";
            string type = scenario.Contains("barn") ? "Barn" : "Coop";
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
            if (scenario != "carpenter-menu") b.PeerEdit(1);
            foreach (var viewer in new[] { a, b })
            {
                viewer.ReceiveFarm();
                if (viewer == a) viewer.ReceiveBag();
                if (!separate || viewer == a) viewer.ReceiveTeam();
                var house = viewer.Map.buildings.Single(h => h.buildingType.Value == (level == 2 ? "Big " : "") + type);
                Require(house.tileX.Value == 60 && house.tileY.Value == 40 &&
                    (level == 0 ? house.daysOfConstructionLeft.Value == 3 && house.indoors.Value == null :
                        house.daysUntilUpgrade.Value == 2 && house.indoors.Value is AnimalHouse &&
                        ReferenceEquals(house.indoors.Value, rooms[viewer == a ? 0 : 1])),
                    "authoritative building or project");
                Require(separate ? viewer.team.Value.individualMoney[viewer.id].Value == (viewer == a ? 3100 : 0) :
                    viewer.team.Value.money.Value == 3100, "construction balance");
            }
            Require(Held(a, "(O)388") == 10 && Held(a, "(O)390") == 0, "material charge");
        }

        private static void ClickBlueprint(Pair who, string blueprint, int x, int y)
        {
            who.Activate();
            var shop = who.outside.Value;
            Game1.currentLocation = who.Actor.currentLocation = shop;
            ApplyCalendar(who);
            var previous = Game1.input;
            var locations = Game1.locations.ToArray();
            try
            {
                Contracts.PreparePlacement(who.Map, shop);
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
                if (blueprint is "Coop" or "Barn")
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
            finally
            {
                Game1.locations.Clear();
                foreach (var location in locations) Game1.locations.Add(location);
                Game1.input = previous;
                Game1.activeClickableMenu = null;
                Game1.dialogueUp = false;
                Game1.currentLocation = who.Actor.currentLocation = shop;
                who.Actor.CanMove = true;
            }
        }
    }
}
