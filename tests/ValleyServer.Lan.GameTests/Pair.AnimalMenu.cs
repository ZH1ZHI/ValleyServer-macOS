using System;
using System.Linq;
using StardewValley;
using StardewValley.Menus;

internal sealed partial class Pair
{
    private static string LivestockMenu(int port, Pair a, Pair b, string scenario)
    {
        bool resume = scenario == "menu-chicken-resume";
        bool separate = scenario == "animal-separate";
        (string button, int cost) = scenario switch
        {
            "menu-duck" => ("Duck", 1200),
            "menu-rabbit" => ("Rabbit", 8000),
            "menu-cow" => ("White Cow", 1500),
            "menu-goat" => ("Goat", 4000),
            "menu-sheep" => ("Sheep", 8000),
            "menu-pig" => ("Pig", 16000),
            _ => ("White Chicken", 800)
        };
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        a.Join(port, resume ? 2 : 1, "AnimalShop");
        b.Join(port, resume ? 1 : 2, "AnimalShop");
        b.Peer(a.id);
        a.Peer(b.id);
        if (!resume)
            new ForageWalk(a, b, a.outside.Value).PurchaseAtRanch(button, cost, "春芽", separate,
                siteFirst: scenario is "menu-duck" or "menu-cow" or "menu-pig");
        long? identity = null;
        foreach (var p in new[] { a, b })
        {
            var room = (AnimalHouse)p.Map.buildings.Single(h => h.tileX.Value == 60).indoors.Value;
            var member = room.animals.Pairs.Single(kv => kv.Value.Name == "春芽");
            Require((identity == null || identity == member.Key) && member.Value.myID.Value == member.Key &&
                member.Value.ownerID.Value == 1 && member.Value.age.Value == 0 &&
                room.animalsThatLiveHere.Count == (cost == 800 ? 2 : 1) &&
                room.animalsThatLiveHere.Count(id => id == member.Key) == 1,
                "animal owner, identity, name or capacity");
            Require(separate ? p.team.Value.individualMoney[p.id].Value == (p.id == 1 ? 1900 : 0) :
                p.team.Value.money.Value == 1900, "livestock wallet");
            identity = member.Key;
        }
        return "native livestock order, synchronized name, identity, home and wallet";
    }

    private static string LastStall(int port, Pair a, Pair b)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        a.Join(port, 1, "AnimalShop");
        b.Join(port, 2, "AnimalShop");
        b.Peer(1);
        a.Peer(2);
        new ForageWalk(a, b, a.outside.Value).Compete();
        return "two farmhands see a free stall, one order, no phantom resident or double debit";
    }

    private sealed partial class ForageWalk
    {
        internal void Compete()
        {
            Approach(a, 12, 16, 0);
            Approach(b, 13, 16, 0);
            ChooseAnimal(a, "White Chicken", 800, "甲", true);
            a.ReceiveFarm();
            a.ReceiveTeam();
            a.ReceiveFarm();
            a.ReceiveTeam();
            // Player 2 still has the old house and balance. Delay reading the
            // winner's updates until after the second purchase is predicted.
            ChooseAnimal(b, "White Chicken", 800, "乙", false);
            b.ReceiveFarm();
            b.ReceiveTeam();
            b.ReceiveTeam();
            b.ReceiveFarm();
            foreach (var p in new[] { a, b })
            {
                var room = (AnimalHouse)p.Map.buildings.Single(h => h.tileX.Value == 60).indoors.Value;
                Require(room.animals.Pairs.Count() == 4 && room.animalsThatLiveHere.Distinct().Count() == 4 &&
                    room.animals.Pairs.All(kv => kv.Value.Name != "乙" && room.animalsThatLiveHere.Contains(kv.Key)) &&
                    room.animals.Pairs.Single(kv => kv.Value.Name == "甲").Value.ownerID.Value == 1 &&
                    p.team.Value.money.Value == 1900, "stale stall purchase diverged");
            }
        }

        internal void PurchaseAtRanch(string item, int cost, string name, bool separate, bool siteFirst)
        {
            Approach(a, 12, 16, 0);
            string breed = ChooseAnimal(a, item, cost, name, siteFirst);
            if (siteFirst) a.ReceiveFarm();
            a.ReceiveTeam();
            if (!siteFirst) a.ReceiveFarm();
            foreach (var viewer in new[] { a, b })
            {
                viewer.ReceiveFarm();
                if (!separate || viewer == a) viewer.ReceiveTeam();
                var room = (AnimalHouse)viewer.Map.buildings.Single(h => h.tileX.Value == 60).indoors.Value;
                Require(room.animals.Pairs.Single(kv => kv.Value.Name == name).Value.type.Value == breed,
                    "breed changed after settlement");
            }
        }

        private static string ChooseAnimal(Pair who, string item, int price, string name, bool siteFirst)
        {
            using var preview = AtCounter(who);
            var shop = who.outside.Value;
            who.Actor.FacingDirection = 0;
            Require(shop.checkAction(new xTile.Dimensions.Location(12, 15), Game1.viewport, who.Actor)
                && shop.lastQuestionKey == "Marnie", "ranch counter");
            var question = (DialogueBox)Game1.activeClickableMenu;
            var purchase = question.responses.Single(r => r.responseKey == "Purchase");
            Game1.activeClickableMenu = null;
            Require(shop.answerDialogue(purchase), "animal purchase reply");
            var menu = (PurchaseAnimalsMenu)Game1.activeClickableMenu;
            var button = menu.animalsToPurchase.Single(x => x.item.Name == item);
            int before = who.Actor.Money;
            var click = button.bounds.Center;
            menu.receiveLeftClick(click.X, click.Y, false);
            Contracts.FinishFade();
            Require(menu.onFarm && menu.priceOfAnimal == price && menu.TargetLocation == who.Map, "breed or price");
            Contracts.PlacePointer(61, 41);
            who.scene.MarkClean(); who.scene.TickTree();
            who.owner.MarkClean(); who.owner.TickTree();
            who.team.MarkClean(); who.team.TickTree();
            menu.receiveLeftClick(Game1.getMouseX(), Game1.getMouseY(), false);
            Require(menu.namingAnimal && menu.newAnimalHome.tileX.Value == 60, "no animal naming prompt");
            string breed = menu.animalBeingPurchased.type.Value;
            foreach (var value in menu.newAnimalHome.indoors.Value.objects.Values)
                _ = value.isPassable();
            menu.textBox.Text = name;
            menu.textBoxEnter(menu.textBox);
            Require(who.Actor.Money == before - price, "predicted livestock debit");
            if (siteFirst) who.SendFarm();
            who.SendTeam();
            if (!siteFirst) who.SendFarm();
            who.SendBag();
            Console.WriteLine($"ORDER {breed} {name} {price}");
            return breed;
        }
    }
}
