using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;

internal sealed partial class Pair
{
    public static void Elevator(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1, "Mine");
        b.Join(port, 2, "Mine");
        a.Peer(2);
        b.Peer(1);
        Require(a.Actor.deepestMineLevel == 100 && b.Actor.deepestMineLevel == 0 &&
            a.world.Value.LowestMineLevel == 100 && b.world.Value.LowestMineLevel == 100, "elevator availability");
        var walk = new ForageWalk(a, b, a.outside.Value);
        walk.Go("UndergroundMine100");
        foreach (var peer in new[] { a, b })
            Require(peer.outside.Value is StardewValley.Locations.MineShaft floor &&
                floor.mineLevel == 100 && floor.characters.Count == 0 &&
                floor.tileBeneathElevator == new Vector2(12, 10), "lift landing");
        walk.Go("UndergroundMine101");
        foreach (var peer in new[] { a, b })
            Require(peer.outside.Value.characters.Count == 1 && peer.Actor.deepestMineLevel == 101, "shaft progress");
        walk.Go("Mine");
        Console.WriteLine("PASS loopback team elevator, rest floor, three-digit descent and return");
    }

    private sealed partial class ForageWalk
    {
        private static readonly Stop[] MineralsRoute =
        {
            new("UndergroundMine1", 9, 5, 80, -2, 0, 1, 0),
            new("UndergroundMine1", 8, 7, 86, -2, 1, 2, 0),
            new("UndergroundMine2", 7, 6, 84, -2, 2, 1, 0),
            new("UndergroundMine2", 8, 7, 82, -2, 3, 2, 0),
            new("UndergroundMine2", 9, 6, 62, -2, 4, 1, 0),
            new("UndergroundMine2", 10, 7, 536, 0, 3, 2, 0)
        };

        private void ClearFloor()
        {
            foreach (var player in new[] { a, b })
            {
                SelectTool(player, 2);
                Approach(player, 10, 4, 0);
            }
            static void SendFloor(Pair player)
            {
                var root = player.outside;
                player.Send(6, w => { w.Write(false); w.Write(root.Value.Name); root.Write(w); });
                root.MarkClean();
                root.TickTree();
            }

            // Two distinct predictions on the same scene that just lost
            // two shared items. The host supplies both the ladder and loot.
            var slime = (StardewValley.Monsters.Monster)a.outside.Value.characters.Single();
            Require(slime.Health == 2, "unexpected first floor");
            slime.Health--;
            SendFloor(a);
            b.ReceiveLocation(b.outside);
            var other = (StardewValley.Monsters.Monster)b.outside.Value.characters.Single();
            Require(other.Health == 1, "missing peer floor progress");
            b.outside.Value.characters.Remove(other);
            SendFloor(b);
            a.ReceiveLocation(a.outside);
            foreach (var player in new[] { a, b })
            {
                player.ReceiveLocation(player.outside);
                player.ReceiveLocation(player.outside);
                var level = player.outside.Value;
                Require(level.characters.Count == 0 && level.debris.Any(d => d.item != null) &&
                    level.Map.GetLayer("Buildings").Tiles[11, 6]?.TileIndex == 173, "shared ladder and drop");
            }
            b.ReceiveBag();
        }

        internal void VerifyMinerals()
        {
            foreach (var stop in MineralsRoute)
            {
                var owner = stop.Player == 1 ? a : b;
                var other = stop.Player == 1 ? b : a;
                Require(owner.Actor.Items.Single(i => i?.QualifiedItemId == stop.Id) is { Stack: 1, Quality: 0 } &&
                    !other.Actor.Items.Any(i => i?.QualifiedItemId == stop.Id), "mineral ownership " + stop.Item);
            }
            foreach (var player in new[] { a, b })
                Require(player.Actor.deepestMineLevel == 2 && player.world.Value.LowestMineLevel == 2, "mine depth");
        }

        internal void RefreshMinerals()
        {
            VerifyMinerals();
            Go("Backwoods");
            Go("Farm");
            Go("Cabin");
            Rest();
            Go("Farm");
            Go("Backwoods");
            Go("Mountain");
            Go("Mine");
            Go("UndergroundMine1");
            foreach (var viewer in new[] { a, b })
            {
                var floor = viewer.outside.Value;
                Require(floor.characters.Count == 1 && floor.Map.GetLayer("Buildings").Tiles[11, 6] == null &&
                    MineralsRoute.Take(2).All(s => floor.objects[new Vector2(s.X, s.Y)].QualifiedItemId == s.Id),
                    "stale mine on the second day");
            }
            Go("Mine");
            Go("Mountain");
            VerifyMinerals();
        }

        internal void OfferMinerals()
        {
            VerifyMinerals();
            Go("Town");
            Donate(21, 3, MineralsRoute.Take(4).Select(WithSlot).ToArray());
            Donate(34, 5, new[] { WithSlot(MineralsRoute[4]) });
            Donate(32, 5, new[] { WithSlot(MineralsRoute[5]) });
            foreach (var p in new[] { a, b })
                Require(p.world.Value.Bundles[21].All(value => value) && p.world.Value.Bundles[34][4] &&
                    p.world.Value.Bundles[32][3] && !p.Actor.Items.Any(i => i != null &&
                    MineralsRoute.Any(s => s.Id == i.QualifiedItemId)), "donation of the six mine items");
        }

        internal void Minerals()
        {
            Go("Farm");
            if (a.Actor.Items[10] != null)
            {
                Stow(10);
                Go("Farm");
            }
            Stow(11);
            Go("Farm");
            Go("Backwoods");
            Go("Mountain");
            Go("Mine");
            Go("UndergroundMine1");
            foreach (var stop in MineralsRoute.Take(2)) Pick(stop);
            ClearFloor();
            Go("UndergroundMine2");
            foreach (var stop in MineralsRoute.Skip(2)) Pick(stop);
            Go("Mine");
            Go("Mountain");
        }
    }
}
