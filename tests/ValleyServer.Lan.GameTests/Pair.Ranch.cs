using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Tools;

internal sealed partial class Pair
{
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
        Require(a.Actor.Items.Count(i => i?.ItemId == "176") == 1 &&
            a.Actor.Items.All(i => i?.ItemId != "178"), "collection or hay replayed on rejoin");
        return "reverse rejoin with the same occupied trough, door, friendship and egg";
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
            house.ToggleAnimalDoor(p.Actor);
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
        void Tend(string verb, string reply)
        {
            a.Send(10, w => { w.Write(0L); w.Write((short)0); w.Write(verb + " 01234567"); });
            a.Expect(10, -2, r => Require(r.ReadInt64() == 1 && r.ReadInt16() == 0 &&
                r.ReadString().StartsWith(reply), "ranch notice " + verb));
            a.ReceiveFarm();
            b.ReceiveFarm();
            a.ReceiveBag();
        }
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
            Hen(a).currentLocation = room;
            Hen(a).pet(a.Actor);
            Require(Hen(a).wasPet.Value, "native pet flag");
            a.SendFarm();
            a.ReceiveFarm();
            b.ReceiveFarm();
            a.ReceiveBag();
        }
        foreach (var p in new[] { a, b })
            Require(Hen(p).wasPet.Value && Hen(p).friendshipTowardFarmer.Value == 50, "pet synchronization");
        Tend("!collect", "Collected");
        Require(Hen(b).currentProduce.Value == null && a.Actor.Items.Any(i => i?.ItemId == "176"), "egg synchronization");
        a.Send(5, w => { w.Write((short)61); w.Write((short)43); w.Write("Farm"); w.Write((byte)32); });
        b.PeerEdit(1);
        return "shared coop, tool types, feed, pet, collect and door round trip";
    }
}
