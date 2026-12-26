using System;
using System.Linq;
using StardewValley;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

internal sealed partial class Pair
{
    public static void PowerTools(int port, int tier)
    {
        Contracts.PrepareMining();
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        a.Peer(2);
        b.Peer(1);
        void Use(Pair who)
        {
            who.Activate();
            Game1.currentLocation = who.Actor.currentLocation = who.Map;
            var tool = who.Actor.CurrentTool;
            Require(tool?.UpgradeLevel == tier, "equipped tier " + tier);
            who.Actor.Position = new Microsoft.Xna.Framework.Vector2(60, 17.25f) * 64;
            who.Actor.FacingDirection = 2;
            who.Actor.toolPower.Value = tier;
            tool.DoFunction(who.Map, 60 * 64 + 32, 18 * 64 + 32, tier, who.Actor);
            Console.WriteLine("CHECK used " + tool.ItemId + " stamina " + who.Actor.Stamina +
                " water " + (tool is WateringCan can ? can.WaterLeft : 0) + " by " + who.Actor.Tile + " with " + who.Map.debris.Count +
                " effects on " + string.Join(" ", who.Map.terrainFeatures.Pairs.Where(t => t.Value is HoeDirt).Select(t => t.Key)));
            bool effects = who.Map.debris.Count > 0;
            who.SendFarm();
            if (effects)
            {
                who.ReceiveFarm();
                Require(who.Map.debris.Count == 0, "no predicted dig loot");
            }
        }
        Use(a);
        var tiles = a.Map.terrainFeatures.Pairs.Where(t => t.Value is HoeDirt).Select(t => t.Key).ToArray();
        Require(tiles.Length == new[] {0, 3, 5, 9, 18}[tier], "client's charged shape");
        var hoeEnergy = a.Actor.Stamina;
        a.ReceiveBag();
        Require(a.Actor.Stamina == hoeEnergy, "hoe charged per swing");
        foreach (var tile in tiles) b.ReceiveFarm();
        Use(b);
        var canEnergy = b.Actor.Stamina;
        var remaining = ((WateringCan)b.Actor.CurrentTool).WaterLeft;
        b.ReceiveBag();
        Require(b.Actor.Stamina == canEnergy && ((WateringCan)b.Actor.CurrentTool).WaterLeft == remaining,
            "can charged per swing");
        foreach (var tile in tiles) a.ReceiveFarm();
        foreach (var who in new[] { a, b })
            Require(tiles.All(t => who.Map.terrainFeatures[t] is HoeDirt dirt && dirt.state.Value == 1), "dry tile after sweep");
        Console.WriteLine("PASS loopback charged hoe and watering can " + tier);
    }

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
