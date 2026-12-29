using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Tools;

internal sealed partial class Pair
{
    private static string RanchSupplies(int port, Pair a, Pair b)
    {
        a.Join(port, 1, "ScienceHouse");
        b.Join(port, 2, "ScienceHouse");
        b.Peer(1);
        a.Peer(2);
        new ForageWalk(a, b, a.outside.Value).BuyRanchSupplies();
        CheckSupplies(a, b);
        return "Robin and Marnie, two buyers sharing gold across five menu orders";
    }

    private static string RanchSuppliesResume(int port, Pair a, Pair b)
    {
        b.Join(port, 2, "AnimalShop");
        a.Join(port, 1, "AnimalShop");
        b.Peer(1);
        a.Peer(2);
        CheckSupplies(a, b);
        return "reverse rejoin with the same tools, materials and shared balance";
    }

    private static string RanchSuppliesDawn(int port, Pair a, Pair b)
    {
        RanchSuppliesResume(port, a, b);
        var walk = new ForageWalk(a, b, a.outside.Value);
        walk.Go("Forest");
        walk.Go("Farm");
        walk.Go("Cabin");
        walk.Rest();
        Require(!StockRows(a).Any() && !StockRows(b).Any() && b.Actor.Items[9] is MilkPail &&
            b.Actor.Items[10] is Shears && a.team.Value.money.Value == 4850 && b.team.Value.money.Value == 4850,
            "personal stock did not reset at dawn");
        return "personal stock cleared at dawn without changing tools or money";
    }

    private static void CheckSupplies(Pair a, Pair b)
    {
        var shelf = StockRows(b);
        Require(!StockRows(a).Any() && shelf.Count() == 2 &&
            shelf["AnimalShop/2/(T)MilkPail"] == 0 && shelf["AnimalShop/2/(T)Shears"] == 0,
            "per-buyer tool stock");
        Require(a.team.Value.money.Value == 4850 && b.team.Value.money.Value == 4850 &&
            a.Actor.Items.Where(i => i?.ItemId == "388").Select(i => i.Stack).SequenceEqual(new[] { 99, 99, 99, 13 }) &&
            a.Actor.Items.Where(i => i?.ItemId == "390").Select(i => i.Stack).SequenceEqual(new[] { 99, 1 }) &&
            b.Actor.Items[9] is MilkPail && b.Actor.Items[10] is Shears && b.Actor.Items[11].ItemId == "178" &&
            b.Actor.Items[11].Stack == 5, "settled ranch purchases");
    }

    private sealed partial class ForageWalk
    {
        internal void BuyRanchSupplies()
        {
            Buy(a, 0, "388", 10, 300);
            Buy(a, 1, "390", 20, 95);
            Go("Mountain");
            Go("Backwoods");
            Go("Farm");
            Go("Forest");
            Go("AnimalShop");
            Buy(b, 9, "(T)MilkPail", 1000);
            Buy(b, 10, "(T)Shears", 1000);
            Buy(b, 11, "178", 50, 5);
        }
    }

    private static string NameCalf(int port, Pair a, Pair b, bool resume)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        (resume ? b : a).Join(port, resume ? 2 : 1);
        (resume ? a : b).Join(port, resume ? 1 : 2);
        b.Peer(1);
        a.Peer(2);
        AnimalHouse Barn(Pair p) => (AnimalHouse)p.Map.buildings.Single(h => h.buildingType.Value == "Big Barn").indoors.Value;
        if (!resume)
        {
            foreach (var visitor in new[] { b, a })
            {
                var observer = visitor == a ? b : a;
                visitor.Send(5, w => { w.Write((short)7); w.Write((short)13); w.Write(Barn(visitor).NameOrUniqueName); w.Write((byte)33); });
                observer.PeerEdit(visitor.id);
                if (visitor == b) b.Board("!name abbadada NotMine", "AccessDenied");
                else
                {
                    a.Board("!name abbadada daisy", "InvalidPayload");
                    a.Board("!name abbadada [74]", "InvalidPayload");
                    a.Board("!name abbadada Blue 小牛", "Blue 小牛");
                    a.ReceiveFarm();
                    b.ReceiveFarm();
                    a.Board("!name abbadada Blue 小牛", "Already done");
                    a.Board("!name abbadada Other", "InvalidPhase");
                }
                visitor.Send(5, w => { w.Write((short)51); w.Write((short)44); w.Write("Farm"); w.Write((byte)32); });
                observer.PeerEdit(visitor.id);
                visitor.PeerEdit(observer.id);
            }
        }
        foreach (var viewer in new[] { a, b })
        {
            var animals = Barn(viewer).animals.Pairs.Select(pair => pair.Value).ToArray();
            var mother = animals.Single(animal => animal.Name == "Daisy");
            var baby = animals.Single(animal => animal.Name == "Blue 小牛");
            Require(baby.ownerID.Value == 1 && baby.parentId.Value == mother.myID.Value && baby.age.Value == 0,
                "named calf changed household or age");
        }
        return "owner-only newborn naming, both viewers and parent ID" + (resume ? " on rejoin" : "");
    }

    private static string Birth(int port, Pair a, Pair b, bool resume)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        (resume ? b : a).Join(port, resume ? 2 : 1);
        (resume ? a : b).Join(port, resume ? 1 : 2);
        b.Peer(1);
        a.Peer(2);
        AnimalHouse Barn(Pair viewer) => (AnimalHouse)viewer.Map.buildings.Single(h => h.buildingType.Value == "Big Barn").indoors.Value;
        FarmAnimal Mother(Pair viewer) => Barn(viewer).animals.Pairs.Single(kv => kv.Value.Name == "Daisy").Value;
        if (!resume)
        {
            var room = Barn(a);
            a.Send(5, w => { w.Write((short)7); w.Write((short)13); w.Write(room.NameOrUniqueName); w.Write((byte)33); });
            b.PeerEdit(1);
            a.Activate();
            Game1.currentLocation = a.Actor.currentLocation = room;
            ForageWalk.ApplyCalendar(a);
            a.Actor.Position = new Vector2(7, 13.25f) * 64;
            using (var preview = Contracts.Preview(a.Map, room, a.Actor))
            {
                var cow = Mother(a);
                cow.currentLocation = room;
                Require(!cow.allowReproduction.Value && !Mother(b).allowReproduction.Value, "old save should not opt in");
                var menu = new StardewValley.Menus.AnimalQueryMenu(cow);
                var button = menu.allowReproductionButton.bounds.Center;
                a.scene.MarkClean();
                a.scene.TickTree();
                menu.receiveLeftClick(button.X, button.Y, false);
                Require(cow.allowReproduction.Value, "reproduction checkbox did not toggle");
                a.SendFarm();
                a.ReceiveFarm();
                b.ReceiveFarm();
            }
            Require(Mother(a).allowReproduction.Value && Mother(b).allowReproduction.Value, "owner reproduction replication");
            a.Send(5, w => { w.Write((short)51); w.Write((short)44); w.Write("Farm"); w.Write((byte)32); });
            b.PeerEdit(1);
            a.PeerEdit(2);
            var walk = new ForageWalk(a, b, a.Map);
            walk.Go("Cabin");
            walk.Rest(changes: 2);
        }
        foreach (var viewer in new[] { a, b })
        {
            var room = Barn(viewer);
            var mother = Mother(viewer);
            var baby = room.animals.Pairs.Single(kv => kv.Key != mother.myID.Value);
            Require(mother.allowReproduction.Value && mother.currentProduce.Value == "184" &&
                baby.Value.ownerID.Value == 1 && baby.Value.age.Value == 0 && !baby.Value.allowReproduction.Value &&
                baby.Value.parentId.Value == mother.myID.Value && room.animalsThatLiveHere.Count == 2 &&
                room.animalsThatLiveHere.Contains(baby.Key), "parent, calf, owner, milk or home roster");
        }
        return "original reproduction checkbox, one calf and parent link" + (resume ? " on rejoin" : " at dawn");
    }

    private static string BarnTools(int port, Pair a, Pair b)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        AnimalHouse Barn(Pair p) => (AnimalHouse)p.Map.buildings.Single(h => h.buildingType.Value == "Deluxe Barn").indoors.Value;
        FarmAnimal Stock(Pair p, string type) => Barn(p).animals.Pairs.Single(kv => kv.Value.type.Value == type).Value;
        a.Activate();
        var room = Barn(a);
        Require(room.animals.Pairs.Count() == 3 && !room.objects.Pairs.Any(), "tool products on the floor");
        Game1.locations.Clear();
        Game1.locations.Add(a.Map);
        Game1.timeOfDay = 900;
        a.Send(5, w => { w.Write((short)7); w.Write((short)13); w.Write(room.NameOrUniqueName); w.Write((byte)33); });
        b.PeerEdit(1);
        Game1.currentLocation = a.Actor.currentLocation = room;
        a.Actor.Position = new Vector2(7, 13.25f) * 64;
        a.Actor.faceDirection(0);
        a.owner.MarkClean();
        a.owner.TickTree();
        void Gather(int slot, int x, string type, string id, int quality)
        {
            a.Actor.CurrentToolIndex = slot;
            a.Actor.Position = new Vector2(x, 13.25f) * 64;
            a.SendBag();
            a.ReceiveBag();
            var animal = Stock(a, type);
            animal.currentLocation = room;
            var tool = a.Actor.CurrentTool;
            Require(animal.currentProduce.Value == id && animal.CanGetProduceWithTool(tool), "wrong tool for " + type);
            var at = animal.GetHarvestBoundingBox().Center;
            Require(tool.beginUsing(room, at.X, at.Y, a.Actor) &&
                ((tool as MilkPail)?.animal ?? (tool as Shears)?.animal) == animal, "wrong harvest target");
            tool.DoFunction(room, at.X, at.Y, 0, a.Actor);
            Require(animal.currentProduce.Value == null && a.Actor.Items.Any(i => i?.ItemId == id), "local harvest " + type);
            a.SendBag();
            a.ReceiveBag();
            Require(!a.Actor.Items.Any(i => i?.ItemId == id), "predicted item accepted without harvest");
            a.SendFarm();
            a.ReceiveFarm();
            b.ReceiveFarm();
            a.ReceiveBag();
            Require(Stock(b, type).currentProduce.Value == null && a.Actor.Items.Single(i => i?.ItemId == id).Quality == quality,
                "missing synchronized " + id);
        }
        Gather(8, 7, "White Cow", "186", 2);
        Gather(9, 9, "Sheep", "440", 1);
        Gather(8, 11, "Goat", "436", 4);
        a.Send(5, w => { w.Write((short)51); w.Write((short)44); w.Write("Farm"); w.Write((byte)32); });
        b.PeerEdit(1);
        return "milk pail and shears on three animals owned by the other player";
    }

    private static string BarnToolsResume(int port, Pair a, Pair b)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        b.Join(port, 2);
        a.Join(port, 1);
        b.Peer(1);
        a.Peer(2);
        foreach (var p in new[] { a, b })
        {
            var room = (AnimalHouse)p.Map.buildings.Single(h => h.buildingType.Value == "Deluxe Barn").indoors.Value;
            Require(room.animals.Pairs.Count() == 3 && !room.objects.Pairs.Any() &&
                room.animals.Pairs.All(kv => kv.Value.currentProduce.Value == null), "claimed produce returned");
            Require(p.Actor.experiencePoints[0] == (p == a ? 30 : 0), "duplicate farming experience");
        }
        Require(a.Actor.Items.Single(i => i?.ItemId == "186").Quality == 2 &&
            a.Actor.Items.Single(i => i?.ItemId == "440").Quality == 1 &&
            a.Actor.Items.Single(i => i?.ItemId == "436").Quality == 4 &&
            a.Actor.Items[8] is MilkPail && a.Actor.Items[9] is Shears, "produce or tools after restart");
        return "reverse rejoin with tools, three qualities and no duplicate rewards";
    }

    private static string RanchShop(int port, Pair a, Pair b)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        a.Join(port, 1, "AnimalShop");
        b.Join(port, 2, "AnimalShop");
        b.Peer(1);
        a.Peer(2);
        a.Send(10, w => { w.Write(0L); w.Write((short)0); w.Write("!animal brown-chicken 60 40"); });
        a.Expect(10, -2, r => Require(r.ReadInt64() == 1 && r.ReadInt16() == 0 &&
            r.ReadString().StartsWith("Purchased"), "purchase notice"));
        foreach (var p in new[] { a, b })
        {
            p.ReceiveFarm();
            p.ReceiveTeam();
            var room = (AnimalHouse)p.Map.buildings.Single(h => h.buildingType.Value == "Coop").indoors.Value;
            var chick = room.animals.Pairs.Single(kv => kv.Value.type.Value == "Brown Chicken");
            Require(room.animalsThatLiveHere.Count == 2 && room.animalsThatLiveHere[1] == chick.Key &&
                chick.Value.ownerID.Value == 1 && chick.Value.age.Value == 0 && p.team.Value.money.Value == 1900,
                "purchase ledger or room residents");
        }
        return "purchase into an existing coop and synchronize resident IDs and shared gold";
    }

    private static string RanchResume(int port, Pair a, Pair b)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        b.Join(port, 2);
        a.Join(port, 1);
        b.Peer(1);
        a.Peer(2);
        foreach (var p in new[] { a, b })
        {
            var house = p.Map.buildings.Single(h => h.buildingType.Value == "Coop");
            var room = (AnimalHouse)house.indoors.Value;
            var hen = room.animals.Pairs.Single().Value;
            Require(!house.magical.Value && house.animalDoorOpen.Value && house.animalDoorOpenAmount.Value == 1f &&
                hen.wasPet.Value && hen.fullness.Value == 255 && hen.friendshipTowardFarmer.Value == 50 &&
                hen.currentProduce.Value == null && room.objects.Pairs.Single().Key == new Vector2(6, 3) &&
                room.objects[new Vector2(6, 3)].ItemId == "178", "reloaded door, animal or trough");
        }
        CheckEgg(a, b);
        return "reverse rejoin with the same occupied trough, door, friendship and egg";
    }

    private static void CheckEgg(Pair a, Pair b)
    {
        int total = 0;
        foreach (var p in new[] { a, b })
        {
            int units = p.Actor.Items.Where(i => i?.ItemId == "176").Sum(i => i.Stack);
            Require(p.Actor.Items.All(i => i?.ItemId != "178") && p.Actor.experiencePoints[0] ==
                (p == a ? 5 : 0) + 10 * units, "egg owner, farming experience or hay mismatch");
            total += units;
        }
        Require(total == 1, "duplicate or missing egg");
    }

    private static void Pet(Pair who, GameLocation room, FarmAnimal animal)
    {
        animal.currentLocation = room;
        var point = animal.GetCursorPetBoundingBox().Center;
        Require(room.CheckPetAnimal(new Vector2(point.X, point.Y), who.Actor) &&
            animal.wasPet.Value, "pet at animal cursor position");
    }

    private void ConfirmDemolition(int x, int y)
    {
        string command = $"!ranch demolish {x} {y}";
        Send(10, w => { w.Write(0L); w.Write((short)0); w.Write(command); });
        string confirm = null;
        Expect(10, -2, r =>
        {
            Require(r.ReadInt64() == id && r.ReadInt16() == 0, "private demolition confirmation");
            string text = r.ReadString();
            confirm = text.Substring(text.IndexOf(command + " ", StringComparison.Ordinal));
        });
        Board(confirm, "Demolished");
    }

    private static string RanchLayout(int port, Pair a, Pair b, bool resume)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        (resume ? b : a).Join(port, resume ? 2 : 1);
        (resume ? a : b).Join(port, resume ? 1 : 2);
        a.Peer(2);
        b.Peer(1);
        const string name = "room-00000000000000000000000000000171";
        if (!resume)
        {
            a.Board("!ranch demolish 60 40", "ResourceBusy");
            a.Send(5, w => { w.Write((short)3); w.Write((short)8); w.Write(name); w.Write((byte)33); });
            b.PeerEdit(1);
            b.Board("!ranch move 60 40 59 40", "LocationBusy");
            a.Send(5, w => { w.Write((short)61); w.Write((short)43); w.Write("Farm"); w.Write((byte)32); });
            b.PeerEdit(1);
            a.PeerEdit(2);
            a.Board("!ranch move 60 40 59 40", "Moved");
            foreach (var client in new[] { a, b })
            {
                client.ReceiveFarm();
                client.ReceiveFarm();
            }
            b.ConfirmDemolition(60, 44);
            a.ReceiveFarm();
            b.ReceiveFarm();
            a.Send(5, w => { w.Write((short)3); w.Write((short)8); w.Write(name); w.Write((byte)33); });
            b.PeerEdit(1);
            a.Send(5, w => { w.Write((short)60); w.Write((short)43); w.Write("Farm"); w.Write((byte)32); });
            b.PeerEdit(1);
            a.PeerEdit(2);
        }
        foreach (var client in new[] { a, b })
        {
            Require(!client.Map.buildings.Any(x => x.buildingType.Value == "Barn"), "barn not removed");
            var house = client.Map.buildings.Single(x => x.buildingType.Value == "Coop");
            var room = (AnimalHouse)house.indoors.Value;
            Require(house.tileX.Value == 59 && house.tileY.Value == 40 && room.NameOrUniqueName == name &&
                room.warps.Single().TargetX == 60 && room.animals.Pairs.Single().Value.ownerID.Value == 1 &&
                room.objects[new Vector2(4, 7)].ItemId == "176", "moved coop, exit, hen or uncollected egg");
        }
        return "shared move with hen, room lock, new landing and confirmed empty barn removal" + (resume ? " on rejoin" : "");
    }

    private static string Ranch(int port, Pair a, Pair b)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        const string name = "room-00000000000000000000000000000171";
        foreach (var p in new[] { a, b })
        {
            var coop = p.Map.buildings.Single(h => h.buildingType.Value == "Coop");
            var barn = p.Map.buildings.Single(h => h.buildingType.Value == "Barn");
            Require(barn.daysOfConstructionLeft.Value == 3 && barn.indoors.Value == null, "unfinished barn");
            Require(coop.indoors.Value is AnimalHouse room && room.NameOrUniqueName == name &&
                room.animalLimit.Value == 4 && room.warps.Single().TargetX == 61, "coop interior link");
        }
        Building Coop(Pair p) => p.Map.buildings.Single(h => h.buildingType.Value == "Coop");
        var homes = new[] { Coop(a).indoors.Value, Coop(b).indoors.Value };
        void Toggle(Pair p, bool open)
        {
            p.Activate();
            Game1.currentLocation = p.Actor.currentLocation = p.Map;
            Game1.locations.Clear();
            Game1.locations.Add(p.Map);
            p.Actor.Position = new Vector2(60 + p.id, 43.25f) * 64;
            var house = Coop(p);
            Require(!house.magical.Value && house.animalDoorOpen.Value != open, "door before click");
            var previous = Game1.input;
            try
            {
                Contracts.PrepareMenu();
                house.resetLocalState();
                house.Update(Game1.currentGameTime);
                Require(house.isActionableTile(62, 42, p.Actor), "animal door tile");
                Game1.input = new RightClickInput();
                Require(house.doAction(new Vector2(62, 42), p.Actor),
                    "animal door click");
            }
            finally { Game1.input = previous; }
            Require(house.animalDoorOpen.Value == open, "client predicted door");
            p.SendFarm();
            a.ReceiveFarm();
            b.ReceiveFarm();
            Require(Coop(a).indoors.Value == homes[0] && Coop(b).indoors.Value == homes[1], "live room replaced");
            foreach (var client in new[] { a, b })
                Require(Coop(client).animalDoorOpen.Value == open &&
                    Coop(client).animalDoorOpenAmount.Value == (open ? 1f : 0f), "door synchronization");
        }
        Toggle(a, false);
        Toggle(b, true);
        FarmAnimal Hen(Pair p)
        {
            var room = (AnimalHouse)p.Map.buildings.Single(h => h.buildingType.Value == "Coop").indoors.Value;
            var bird = room.animals.Pairs.Single();
            Require(bird.Key == room.animalsThatLiveHere.Single() && bird.Value.myID.Value == bird.Key &&
                bird.Value.ownerID.Value == 1 && bird.Value.type.Value == "White Chicken" &&
                bird.Value.age.Value == 3 && bird.Value.Position.X == 3 * 64, "resident animal or stall mismatch");
            return bird.Value;
        }
        Require(Hen(a).currentProduce.Value == "176" && Hen(b).currentProduce.Value == "176" &&
            a.Actor.Items[8] is MilkPail && a.Actor.Items[9] is Shears && a.Actor.Items[10].ItemId == "178",
            "tools, hay or pending egg");
        a.Send(5, w => { w.Write((short)3); w.Write((short)8); w.Write(name); w.Write((byte)33); });
        b.PeerEdit(1);
        {
            a.Activate();
            var room = (AnimalHouse)Coop(a).indoors.Value;
            Game1.currentLocation = a.Actor.currentLocation = room;
            a.Actor.Position = new Vector2(3, 8.25f) * 64;
            Game1.timeOfDay = 900;
            a.Actor.CurrentToolIndex = 10;
            a.owner.MarkClean();
            a.owner.TickTree();
            a.Actor.Position = new Vector2(6, 4.25f) * 64;
            a.SendBag();
            var tile = new Vector2(6, 3);
            Require(room.checkAction(new xTile.Dimensions.Location(6, 3), Game1.viewport, a.Actor) &&
                room.objects.ContainsKey(tile) && a.Actor.Items[10] == null, "native hay placement");
            // Force a host tick between roots. A predicted withdrawal by itself must be reversed.
            a.SendBag();
            a.ReceiveBag();
            Require(a.Actor.Items[10]?.ItemId == "178", "a backpack edit alone fed the hen");
            a.SendFarm();
            a.ReceiveFarm();
            b.ReceiveFarm();
            b.ReceiveFarm();
            a.ReceiveBag();
            Require(((AnimalHouse)Coop(b).indoors.Value).objects[tile].ItemId == "178" &&
                room.objects[tile].ItemId == "178", "shared trough");
            a.Actor.Position = new Vector2(3, 8.25f) * 64;
            a.SendBag();
        }
        Require(Hen(b).fullness.Value == 255 && a.Actor.Items[10] == null, "feed synchronization");
        {
            a.Activate();
            var room = (AnimalHouse)Coop(a).indoors.Value;
            Game1.currentLocation = a.Actor.currentLocation = room;
            a.Actor.Position = new Vector2(3, 8.25f) * 64;
            Game1.timeOfDay = 900;
            Pet(a, room, Hen(a));
            a.SendFarm();
            a.ReceiveFarm();
            b.ReceiveFarm();
            a.ReceiveBag();
        }
        foreach (var p in new[] { a, b })
            Require(Hen(p).wasPet.Value && Hen(p).friendshipTowardFarmer.Value == 50, "pet synchronization");
        b.Send(5, w => { w.Write((short)4); w.Write((short)8); w.Write(name); w.Write((byte)33); });
        b.PeerEdit(1);
        a.PeerEdit(2);
        var egg = new Vector2(4, 7);
        var both = new[] { a, b };
        foreach (var p in both)
        {
            p.Activate();
            var room = (AnimalHouse)Coop(p).indoors.Value;
            Game1.currentLocation = p.Actor.currentLocation = room;
            p.Actor.Position = new Vector2(2 + p.id, 8.25f) * 64;
            p.owner.MarkClean();
            p.owner.TickTree();
            Require(room.objects.ContainsKey(egg) && room.objects[egg].IsSpawnedObject &&
                room.objects[egg].ItemId == "176", "missing egg beside the hen");
            Require(room.checkAction(new xTile.Dimensions.Location(4, 7), Game1.viewport, p.Actor) &&
                !room.objects.ContainsKey(egg) && p.Actor.Items.Any(i => i?.ItemId == "176"), "native egg pickup");
            p.SendBag();
            p.ReceiveBag();
            Require(!p.Actor.Items.Any(i => i?.ItemId == "176"), "predicted gain before pickup");
        }
        foreach (var p in both) p.SendFarm();
        foreach (var p in both)
        {
            // Depending on timing, the other player's confirmed removal
            // can precede the rejection of our own predicted pickup.
            bool bag = false;
            for (int i = 0; i < 3 && !bag; i++)
                p.Expect(0, -2, r => { p.ReadBag(r); bag = true; },
                    alternative: (6, r => ReadLocation(p.scene, r)));
            var room = (AnimalHouse)Coop(p).indoors.Value;
            Require(bag && Hen(p).currentProduce.Value == null && !room.objects.ContainsKey(egg) &&
                room.objects.ContainsKey(new Vector2(6, 3)), "egg or hay after pickup");
        }
        CheckEgg(a, b);
        a.Send(5, w => { w.Write((short)61); w.Write((short)43); w.Write("Farm"); w.Write((byte)32); });
        b.PeerEdit(1);
        b.Send(5, w => { w.Write((short)61); w.Write((short)43); w.Write("Farm"); w.Write((byte)32); });
        a.PeerEdit(2);
        b.PeerEdit(1);
        return "native animal door, trough, pet, contested egg and one farming reward";
    }
}
