using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;

internal sealed partial class Pair
{
    private static AnimalHouse PoultryRoom(Pair viewer) => (AnimalHouse)viewer.Map.buildings
        .Single(h => h.buildingType.Value == "Big Coop").indoors.Value;

    private static StardewValley.Object Incubator(Pair viewer)
    {
        var room = PoultryRoom(viewer);
        var tile = new Vector2(2, 3);
        Require(room.objects.ContainsKey(tile), "installed Big Coop has no incubator");
        var machine = room.objects[tile];
        Require(machine.QualifiedItemId == "(BC)101" && machine.TileLocation == tile &&
            machine.bigCraftable.Value && machine.Name == "Incubator", "wrong incubator item or tile");
        return machine;
    }

    private static void VisitMachine(Pair visitor, Pair observer, bool enter, bool stall = false)
    {
        visitor.Send(5, w =>
        {
            w.Write((short)(enter ? (stall ? 3 : 2) : 51));
            w.Write((short)(enter ? (stall ? 8 : 4) : 43));
            w.Write(enter ? PoultryRoom(visitor).NameOrUniqueName : "Farm");
            w.Write((byte)(enter ? 33 : 32));
        });
        observer.PeerEdit(visitor.id);
        if (!enter) visitor.PeerEdit(observer.id);
    }

    private sealed partial class ForageWalk
    {
        internal void ApproachCoop(Pair who) => Approach(who, 51, 43, 0);
    }

    private static string HatchChick(int port, Pair a, Pair b, bool rejoin)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        (rejoin ? b : a).Join(port, rejoin ? 2 : 1);
        (rejoin ? a : b).Join(port, rejoin ? 1 : 2);
        b.Peer(1);
        a.Peer(2);
        if (!rejoin)
        {
            var devices = new[] { Incubator(a), Incubator(b) };
            int clock = a.WorldField<Netcode.NetInt>("timeOfDay").Value;
            int atSix = devices[0].MinutesUntilReady + (clock / 100 - 6) * 60 + clock % 100;
            foreach (var viewer in new[] { a, b })
            {
                int before = Incubator(viewer).MinutesUntilReady;
                viewer.ReceiveFarm(20000);
                Require(Incubator(viewer) == devices[viewer.id - 1] &&
                    Incubator(viewer).MinutesUntilReady == before - 10, "incubator clock tick");
            }
            var walk = new ForageWalk(a, b, a.Map);
            walk.Go("Cabin");
            for (int i = 1; i <= 7; ++i)
            {
                walk.Rest(changes: 1);
                int due = Math.Max(0, atSix - i * 1440);
                foreach (var viewer in new[] { a, b })
                {
                    var machine = Incubator(viewer);
                    Require(machine == devices[viewer.id - 1] && machine.MinutesUntilReady == due &&
                        !machine.readyForHarvest.Value && machine.heldObject.Value?.Stack == 1,
                        $"overnight incubator {i} expected {due}, saw {machine.MinutesUntilReady}");
                }
            }
            walk.Go("Farm");
            walk.ApproachCoop(b);
            Require(!PoultryRoom(b).animals.Pairs.Any() && Incubator(b).heldObject.Value?.ItemId == "182",
                "egg did not wait for the first visit");
            VisitMachine(b, a, true, stall: true);
            foreach (var viewer in new[] { a, b })
                for (int i = 0; i < 3; i++) viewer.ReceiveFarm();
            string token = "";
            b.Send(10, w => { w.Write(0L); w.Write((short)0); w.Write("!animals"); });
            b.Expect(10, -2, r =>
            {
                Require(r.ReadInt64() == 2 && r.ReadInt16() == 0, "private chick listing");
                token = r.ReadString().Split(' ')[0];
            });
            b.Board("!name " + token + " Mine", "AccessDenied");
            VisitMachine(b, a, false);
            walk.ApproachCoop(a);
            VisitMachine(a, b, true, stall: true);
            a.Board("!name " + token + " 金羽", "金羽");
            a.ReceiveFarm();
            b.ReceiveFarm();
            VisitMachine(a, b, false);
        }
        foreach (var viewer in new[] { a, b })
        {
            var room = PoultryRoom(viewer);
            var chick = room.animals.Pairs.Single();
            Require(Incubator(viewer).heldObject.Value == null && Incubator(viewer).MinutesUntilReady == 0 &&
                room.animalsThatLiveHere.Single() == chick.Key && chick.Value.ownerID.Value == 1 &&
                chick.Value.type.Value == "Brown Chicken" && chick.Value.age.Value == 0, "hatch, owner or roster");
            Require(chick.Value.Name == "金羽", "chick name not replicated to peer " + viewer.id);
        }
        return "visitor hatch, owner-only name and empty incubator" + (rejoin ? " after restart" : "");
    }

    private static void DropEgg(Pair sender, bool inReach)
    {
        sender.Activate();
        var room = PoultryRoom(sender);
        Game1.currentLocation = sender.Actor.currentLocation = room;
        ForageWalk.ApplyCalendar(sender);
        sender.Actor.Position = (inReach ? new Vector2(2, 4.25f) : new Vector2(3, 8.25f)) * 64;
        sender.Actor.CurrentToolIndex = 8;
        using var preview = Contracts.Preview(sender.Map, room, sender.Actor);
        sender.scene.MarkClean();
        sender.scene.TickTree();
        sender.owner.MarkClean();
        sender.owner.TickTree();
        var unit = Incubator(sender);
        int before = sender.Actor.ActiveObject.Stack;
        Require(unit.performObjectDropInAction(sender.Actor.ActiveObject, false, sender.Actor, false) &&
            unit.heldObject.Value?.Stack == 1 && (sender.Actor.ActiveObject?.Stack ?? 0) == before - 1,
            "native drop did not predict one egg");
        // Deliver the inventory first. Its prediction alone cannot pay for a job.
        sender.SendBag();
        sender.ReceiveBag();
        Require(sender.Actor.Items[8]?.Stack == before, "backpack prediction spent an egg");
        sender.SendFarm();
    }

    private static string Incubation(int port, Pair a, Pair b, bool resume, bool direct = false)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        (resume ? b : a).Join(port, resume ? 2 : 1);
        (resume ? a : b).Join(port, resume ? 1 : 2);
        b.Peer(1);
        a.Peer(2);
        var rooms = new[] { PoultryRoom(a), PoultryRoom(b) };
        if (!resume)
        {
            foreach (var viewer in new[] { a, b })
                Require(Incubator(viewer).heldObject.Value == null && Incubator(viewer).MinutesUntilReady == 0,
                    "new incubator not empty");
            b.Board("!incubate 9", "inside");
            if (direct)
            {
                VisitMachine(b, a, true, stall: true);
                DropEgg(b, inReach: false);
                b.ReceiveFarm();
                b.ReceiveFarm();
                b.ReceiveBag();
                Require(Incubator(b).heldObject.Value == null && b.Actor.Items[8]?.ItemId == "442",
                    "out-of-reach prediction not restored");
                VisitMachine(b, a, false);
            }
            VisitMachine(a, b, true);
            a.Board("!incubate", "empty");
            a.Board("!incubate 0", "slot");
            a.Board("!incubate 10", "InvalidPayload");
            if (direct) DropEgg(a, inReach: true);
            else a.Board("!incubate 9", "Incubating");
            foreach (var viewer in new[] { a, b })
            {
                viewer.ReceiveFarm();
                viewer.ReceiveFarm();
            }
            a.ReceiveBag();
            a.Board("!incubate 9", "ResourceBusy");
            a.Board("!incubate", "minutes");
            VisitMachine(a, b, false);
        }
        Require(rooms[0] == PoultryRoom(a) && rooms[1] == PoultryRoom(b), "egg replaced the occupied room");
        foreach (var viewer in new[] { a, b })
        {
            var unit = Incubator(viewer);
            Require(unit.heldObject.Value?.ItemId == "182" && unit.heldObject.Value.Stack == 1 &&
                unit.heldObject.Value.Quality == 2 && unit.MinutesUntilReady > 8900 && unit.MinutesUntilReady <= 9000 &&
                !unit.readyForHarvest.Value && !PoultryRoom(viewer).animals.Pairs.Any(),
                "inconsistent held egg, timer or early hatch");
        }
        Require(a.Actor.Items[8].Stack == 1 && a.Actor.Items[8].Quality == 2 && b.Actor.Items[8].Stack == 1,
            "wrong payer or quantity");
        return (direct ? "native input and rollback, " : "") +
            "one gold egg in the same coop for both clients" + (resume ? " on rejoin" : " after placement");
    }
}
