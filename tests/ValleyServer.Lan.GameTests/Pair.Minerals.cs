using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;

internal sealed partial class Pair
{
    private static string Mining(int port, Pair a, Pair b)
    {
        Contracts.PrepareMining();
        const string map = "UndergroundMine4";
        a.Join(port, 1, map);
        b.Join(port, 2, map);
        a.Peer(2);
        b.Peer(1);
        a.Activate();
        a.Send(10, w => { w.Write(0L); w.Write((short)0); w.Write("!pickaxe"); });
        a.Expect(10, -2, r => Require(r.ReadInt64() == 1 && r.ReadInt16() == 0 &&
            r.ReadString().Contains("Issued"), "pickaxe command"));
        a.ReceiveBag();
        Require(a.Actor.Items[9] is StardewValley.Tools.Pickaxe, "starter tool");
        a.Actor.Items[10] = a.Actor.Items[9];
        a.Actor.Items[9] = null;
        a.SendBag();
        a.ReceiveBag();
        Require(a.Actor.Items[10] is StardewValley.Tools.Pickaxe, "pickaxe bag transfer");
        a.Actor.CurrentToolIndex = 10;
        a.SendBag();
        a.ReceiveBag();
        b.PeerEdit(1);
        void SendFloor()
        {
            a.Send(6, w => { w.Write(false); w.Write(map); a.outside.Write(w); });
            a.outside.MarkClean();
            a.outside.TickTree();
        }
        foreach (var (x, rock, loot, amount) in new[] { (19, "751", "378", 2), (17, "BasicCoalNode0", "382", 1) })
        {
            var tile = new Vector2(x, 7);
            var node = a.outside.Value.objects[tile];
            Require(node.ItemId == rock && node.IsBreakableStone() && node.MinutesUntilReady == 1 &&
                !node.IsSpawnedObject && b.outside.Value.objects.ContainsKey(tile), "wrong ore " + rock);
            Game1.currentLocation = a.Actor.currentLocation = a.outside.Value;
            a.Actor.Position = new Vector2(18, 6.25f) * 64;
            a.Actor.CurrentTool.DoFunction(a.outside.Value, x * 64 + 32, 7 * 64 + 32, 0, a.Actor);
            Require(!a.outside.Value.objects.ContainsKey(tile), "native swing did not remove stone");
            SendFloor();
            a.outside = a.ReceiveMap(false, map);
            b.ReceiveLocation(b.outside);
            b.ReceiveLocation(b.outside);
            foreach (var p in new[] { a, b })
            {
                var item = p.outside.Value.debris.Single().item;
                Require(!p.outside.Value.objects.ContainsKey(tile) &&
                    item.ItemId == loot && item.Stack == amount, "ore quantity and removal");
            }
            a.ReceiveBag();
            a.outside.Value.debris.Remove(a.outside.Value.debris.Single(d => d.item != null));
            SendFloor();
            b.ReceiveLocation(b.outside);
            a.ReceiveBag();
            Require(!b.outside.Value.debris.Any(d => d.item != null), "mine debris still occupied");
        }
        Require(a.Actor.Items[0].Stack == 25 && a.Actor.Items.Single(item => item?.ItemId == "382").Stack == 1,
            "copper and coal missing");
        return "pickaxe, rock removal, ore and coal pickup and peer sync";
    }

    private static string Sword(int port, Pair a, Pair b)
    {
        Contracts.PrepareMining();
        const string map = "UndergroundMine101";
        a.Join(port, 1, map);
        b.Join(port, 2, map);
        a.Peer(2);
        b.Peer(1);
        a.Activate();
        a.Board("!quest take hunt", "hunt 0/1 active");
        a.ReceiveTeam();
        b.Board("!order take hunt", "hunt 0/2 active");
        a.ReceiveTeam();
        b.ReceiveTeam();
        a.Send(10, w => { w.Write(0L); w.Write((short)0); w.Write("!sword"); });
        a.Expect(10, -2, r => Require(r.ReadInt64() == 1 && r.ReadInt16() == 0 &&
            r.ReadString().Contains("Issued"), "sword command"));
        a.ReceiveBag();
        Require(a.Actor.Items[9]?.QualifiedItemId == "(W)0", "starter sword");
        (a.Actor.Items[10], a.Actor.Items[9]) = (a.Actor.Items[9], a.Actor.Items[10]);
        a.SendBag();
        a.ReceiveBag();
        a.Actor.CurrentToolIndex = 10;
        a.SendBag();
        a.ReceiveBag();
        b.PeerEdit(1);
        Require(a.Actor.CurrentTool is StardewValley.Tools.MeleeWeapon && a.Actor.Items[9]?.QualifiedItemId == "(BC)37",
            "equip sword and retain wood sign");
        var sword = (StardewValley.Tools.MeleeWeapon)a.Actor.CurrentTool;
        Require(sword.ItemId == "0" && sword.minDamage.Value == 2 && sword.maxDamage.Value == 5, "sword stats");
        var shaft = a.outside.Value;
        Game1.currentLocation = a.Actor.currentLocation = shaft;
        a.Actor.Position = new Vector2(7, 7.25f) * 64;
        a.Actor.FacingDirection = 2;
        // Use the center of the swing. A windowless client has no draw loop
        // to advance the wielding farmer's animation.
        a.Actor.FarmerSprite.currentAnimationIndex = 3;
        sword.lastUser = a.Actor;
        for (int left = 2; left >= 0; left -= 2)
        {
            if (left == 0) System.Threading.Thread.Sleep(550);
            var bat = (StardewValley.Monsters.Monster)shaft.characters.Single();
            bat.currentLocation = shaft;
            bat.invincibleCountdown = 0;
            sword.DoDamage(shaft, 7 * 64 + 32, 8 * 64 + 32, 2, 1, a.Actor);
            Require(bat.Health == left + 1, "missing client strike before server correction");
            a.Send(6, w => { w.Write(false); w.Write(map); a.outside.Write(w); });
            a.outside.MarkClean();
            a.outside.TickTree();
            foreach (var p in new[] { a, b })
            {
                p.ReceiveLocation(p.outside);
                var actors = p.outside.Value.characters;
                Require(left == 0 ? actors.Count == 0 : ((StardewValley.Monsters.Monster)actors.Single()).Health == left,
                    "sword damage mismatch");
            }
        }
        foreach (var p in new[] { a, b })
        {
            p.ReceiveLocation(p.outside);
            p.ReceiveLocation(p.outside);
            var mine = p.outside.Value;
            Require(mine.debris.Single(d => d.item != null).item.Stack == 3 &&
                mine.Map.GetLayer("Buildings").Tiles[8, 8]?.TileIndex == 173, "sword drop and ladder");
        }
        a.ReceiveBag();
        Require(a.Actor.experiencePoints[4] == 10 && b.Actor.experiencePoints[4] == 0, "sword XP owner");
        a.ReceiveTeam();
        a.PrivateNotice("!quest claim hunt");
        b.ReceiveTeam();
        foreach (var who in new[] { a, b }) who.Journal("Farm Hunt 1/2");
        a.Board("!quest", "hunt 1/1 ready");
        b.Board("!order", "hunt 1/2 active");
        return "starter sword, native attacks, shared health, task credit and ladder";
    }

    private static string Pursuit(int port, Pair a, Pair b)
    {
        const string map = "UndergroundMine101";
        a.Join(port, 1, map);
        b.Join(port, 2, map);
        a.Peer(2);
        b.Peer(1);
        a.Activate();
        a.Walk(6, 8.25f, b);
        foreach (var p in new[] { a, b })
        {
            p.ReceiveLocation(p.outside);
            var enemy = (StardewValley.Monsters.Monster)p.outside.Value.characters.Single();
            Require(enemy.Position == new Vector2(6, 8) * 64 && enemy.Health == 4, "pursuit position " + enemy.Position);
        }
        a.scene = a.ReceiveMap(true);
        a.ReceiveBag();
        a.Expect(10, -2, r => Require(r.ReadInt64() == 1 && r.ReadInt16() == 0 &&
            r.ReadString().Contains("10g"), "rescue receipt"));
        b.PeerEdit(1);
        Require(a.Actor.Position == b.peer.Value.Position &&
            a.Actor.Position != new Vector2(6, 8.25f) * 64, "rescue position mismatch");
        return "shared enemy movement, contact without a client hint, rescue location and single charge";
    }

    private static string Combat(int port, Pair a, Pair b)
    {
        const string map = "UndergroundMine101";
        a.Join(port, 1, map);
        b.Join(port, 2, map);
        a.Peer(2);
        b.Peer(1);
        static void Submit(Pair p)
        {
            var root = p.outside;
            p.Send(6, w => { w.Write(false); w.Write(root.Value.Name); root.Write(w); });
            root.MarkClean();
            root.TickTree();
        }
        static StardewValley.Monsters.Monster Target(Pair p) =>
            (StardewValley.Monsters.Monster)p.outside.Value.characters.Single();
        Require(Target(a).Name == "Lava Bat" && Target(b).Health == 4, "lava encounter");
        for (int remaining = 3; remaining >= 0; remaining--)
        {
            var player = remaining % 2 == 1 ? a : b;
            var viewer = player == a ? b : a;
            if (remaining == 1) System.Threading.Thread.Sleep(550);
            player.Activate();
            if (remaining > 0) Target(player).Health--;
            else player.outside.Value.characters.Remove(Target(player));
            Submit(player);
            viewer.ReceiveLocation(viewer.outside);
            if (remaining > 0) Require(Target(viewer).Health == remaining, "peer hit");
        }
        foreach (var p in new[] { a, b })
        {
            p.ReceiveLocation(p.outside);
            p.ReceiveLocation(p.outside);
            var mine = p.outside.Value;
            var loot = mine.debris.Single(d => d.item != null).item;
            Require(mine.characters.Count == 0 && mine.Map.GetLayer("Buildings").Tiles[8, 8]?.TileIndex == 173 &&
                loot.QualifiedItemId == "(O)767" && loot.Stack == 3, "lava kill, descent and loot");
        }
        b.ReceiveBag();
        a.Activate();
        a.outside.Value.debris.Remove(a.outside.Value.debris.Single(d => d.item != null));
        Submit(a);
        b.ReceiveLocation(b.outside);
        a.ReceiveBag();
        Require(!b.outside.Value.debris.Any(d => d.item != null) &&
            a.Actor.Items.Single(item => item?.QualifiedItemId == "(O)767").Stack == 3, "peer collection");
        return "deep combat, progression, bat wings and collection by the other player";
    }

    private static string Elevator(int port, Pair a, Pair b)
    {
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
        return "team elevator, rest floor, three-digit descent and return";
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
