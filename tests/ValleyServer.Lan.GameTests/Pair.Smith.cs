using System;
using System.Linq;
using StardewValley;
using StardewValley.Tools;

internal sealed partial class Pair
{
    public static void Smith(int port, bool resume)
    {
        using var a = new Pair();
        using var b = new Pair();
        if (!resume)
        {
            a.Join(port, 1, "Blacksmith");
            b.Join(port, 2, "Blacksmith");
        }
        else
        {
            b.Join(port, 2, "Blacksmith");
            a.Join(port, 1, "Blacksmith");
        }
        a.Peer(2);
        b.Peer(1);
        if (!resume)
        {
            void Start(Pair who, int slot, int balance)
            {
                who.Board("!smith " + slot, "2000g");
                who.Board("!smith " + slot + " copper", "D3");
                who.ReceiveBag();
                Require(who.Actor.Items[slot-1] == null && who.Actor.Items[8] == null && who.Actor.Items[9] == null,
                    "physical deposit of the tool and two stacks of bars");
                foreach (var peer in new[] { a, b })
                {
                    peer.ReceiveTeam();
                    Require(peer.team.Value.money.Value == balance, "shared upgrade cost");
                }
                who.Board("!smith " + slot + " copper", "D3");
            }
            Start(a, 4, 2000);
            Start(b, 3, 0);
            Console.WriteLine("PASS loopback two paid smith orders from four stacks and one shared wallet");
            return;
        }
        a.Board("!smith take", "D3");
        b.Board("!smith", "D3");
        new ForageWalk(a, b, a.outside.Value).CollectTools();
        Console.WriteLine("PASS loopback reverse reconnect, two nights, individual tool collection and no duplicate");
    }

    private sealed partial class ForageWalk
    {
        internal void CollectTools()
        {
            Go("Town");
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
            Rest();
            a.Board("!smith", "D3");
            Rest();
            b.Board("!smith take", "counter");
            a.Board("!smith", "ready");
            Go("Farm");
            Go("BusStop");
            Go("Town");
            WaitForTime(900, 1540);
            Go("Blacksmith");
            foreach (var who in new[] { a, b })
            {
                Approach(who, 2 + (int)who.id, 15, 0);
                who.Board("!smith take", "collected");
                who.ReceiveBag();
                who.Board("!smith take", "quote");
            }
            var can = a.Actor.Items.OfType<WateringCan>().Single();
            var hoe = b.Actor.Items.OfType<Hoe>().Single();
            Require(can.QualifiedItemId == "(T)CopperWateringCan" && can.waterCanMax == 55 && can.WaterLeft == 40 &&
                hoe.QualifiedItemId == "(T)CopperHoe" && hoe.UpgradeLevel == 1, "collected grades and can contents");
        }
    }
}
