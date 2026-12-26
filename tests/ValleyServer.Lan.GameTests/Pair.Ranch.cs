using System;
using System.Linq;
using StardewValley;

internal sealed partial class Pair
{
    public static void Ranch(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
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
        a.Send(5, w => { w.Write((short)2); w.Write((short)9); w.Write(name); w.Write((byte)33); });
        b.PeerEdit(1);
        a.Send(5, w => { w.Write((short)61); w.Write((short)43); w.Write("Farm"); w.Write((byte)32); });
        b.PeerEdit(1);
        Console.WriteLine("PASS loopback construction, shared coop and door round trip");
    }
}
