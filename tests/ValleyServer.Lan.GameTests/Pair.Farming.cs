using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Tools;
using Netcode;
using StardewValley.TerrainFeatures;

internal sealed partial class Pair
{
    private void SendGather(int slot, int before, Action sendMap, bool split)
    {
        // Exercise both immediate sends and a separate host update between
        // the predicted gain and the map edit. Only the edit can grant items.
        SendBag();
        if (!split) sendMap();
        ReceiveBag();
        bool corrected = (Actor.Items[slot]?.Stack ?? 0) == before;
        if (split)
        {
            Require(corrected, "backpack prediction alone granted forage");
            sendMap();
        }
        if (corrected)
        {
            Console.WriteLine($"CHECK peer {id} received a correction before the forage grant");
            ReceiveBag();
        }
    }

    public static void Forage(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        void Gather(Pair who, Pair partner, int x, int y, int slot, int amount, bool split = false)
        {
            who.Activate();
            Game1.currentLocation = who.Map;
            who.Actor.currentLocation = who.Map;
            who.Actor.Position = new Vector2(x, 21) * 64;
            who.owner.MarkClean();
            who.owner.TickTree();
            var key = new Vector2(x, y);
            var obj = who.Map.objects[key];
            int before = who.Actor.Items[slot].Stack;
            Require(obj.IsSpawnedObject && obj.TileLocation == key && obj.Stack == amount &&
                obj.QualifiedItemId == who.Actor.Items[slot].QualifiedItemId, "mapped forage");
            Require(who.Map.checkAction(new xTile.Dimensions.Location(x, y),
                new xTile.Dimensions.Rectangle(), who.Actor), "local pickup");
            Require(!who.Map.objects.ContainsKey(key) && who.Actor.Items[slot].Stack == before + 1,
                "client prediction");
            who.SendGather(slot, before, who.SendFarm, split);
            partner.ReceiveFarm();
            Require(!partner.Map.objects.ContainsKey(key) && who.Actor.Items[slot].Stack == before + amount,
                "authoritative pickup and removal");
        }
        Gather(a, b, 56, 20, 0, 5, split: true);
        Gather(b, a, 57, 20, 1, 3);
        Gather(a, b, 56, 22, 5, 3);
        Gather(b, a, 57, 22, 6, 1);
        Console.WriteLine("CHECK original checkAction and private stack corrections");
        MeetIndoors(a, b);
        a.Walk(5, 7.25f, b);
        b.Walk(6, 8, a);
        b.Walk(9, 7.25f, a);
        Settle(new[] { a, b }, null, false, extraObjects: 4);
        foreach (var p in new[] { a, b })
            Require(p.Map.objects.Count() == 4 && p.Map.objects.Values.All(o => o.IsSpawnedObject) &&
                p.Map.objects[new Vector2(56, 20)].Stack == 5, "fresh morning piles");
        Require(a.Actor.Items[0].Stack == 15 && b.Actor.Items[1].Stack == 8, "inventory persisted");
        Console.WriteLine("PASS loopback original forage action, two players, stack correction and morning replenishment");
    }

    public static void Outdoors(int port, bool resume)
    {
        using var a = new Pair();
        using var b = new Pair();
        if (resume)
        {
            b.Join(port, 2, "Forest");
            a.Join(port, 1, "Forest");
        }
        else
        {
            a.Join(port, 1);
            b.Join(port, 2);
        }
        a.Peer(2);
        b.Peer(1);

        void Travel(Pair who, string name, short x, short y, bool load)
        {
            who.Send(5, w => { w.Write(x); w.Write(y); w.Write(name); w.Write((byte)(load ? 36 : 32)); });
            if (load) who.outside = who.ReceiveMap(true, name);
        }

        if (resume)
        {
            var key = new Vector2(70, 3);
            Require(a.Actor.experiencePoints[2] == 7 && b.Actor.experiencePoints[2] == 7 &&
                !a.outside.Value.objects.ContainsKey(key) && !b.outside.Value.objects.ContainsKey(key)
                && a.Actor.Items[9].QualifiedItemId == "(O)188" && b.Actor.Items[9].QualifiedItemId == "(O)24",
                "preloaded location and inventory");
            MeetIndoors(a, b);
            a.Walk(5, 7.25f, b);
            b.Walk(6, 8, a);
            b.Walk(9, 7.25f, a);
            Settle(new[] { a, b }, null, false);
            Travel(a, "Forest", 69, 2, false);
            a.ReceiveLocation(a.outside);
            b.PeerEdit(1);
            Travel(b, "Forest", 69, 2, true);
            b.PeerEdit(1);
            a.PeerEdit(2);
            foreach (var p in new[] { a, b })
                Require(p.Map.objects.Count() == 4 && p.outside.Value.objects.Count() == 7 &&
                    p.outside.Value.objects[new Vector2(68, 3)].QualifiedItemId == "(O)16" &&
                    p.outside.Value.objects[key].QualifiedItemId == "(O)188", "replenishment on return");
            Console.WriteLine("PASS loopback preloaded forest after restart, cached and full return after sleep");
            return;
        }

        void Collect(string name, short x, short y, int tx, int ty, Pair who, int slot, string item, int amount)
        {
            Travel(a, name, x, y, true);
            b.PeerEdit(1);
            Travel(b, name, x, y, true);
            b.PeerEdit(1);
            a.PeerEdit(2);
            var tile = new Vector2(tx, ty);
            var partner = who == a ? b : a;
            var area = who.outside.Value;
            int expected = name switch
            {
                "Forest" => 7, "Railroad" => 3, "BusStop" or "Backwoods" or "Mountain" => 2, _ => 1
            };
            foreach (var p in new[] { who, partner })
                Require(p.outside.Value.objects.Count() == expected && p.outside.Value.objects[tile].IsSpawnedObject &&
                    p.outside.Value.objects[tile].Stack == amount && p.outside.Value.objects[tile].QualifiedItemId == item,
                    "visible pile in " + name);
            if (name == "Forest")
            {
                foreach (var viewer in new[] { who, partner })
                    for (int k = 0; k < 3; k++)
                    {
                        var seed = viewer.outside.Value.objects[new Vector2(68 + 2 * k, 6)];
                        Require(seed.IsSpawnedObject && seed.QualifiedItemId == "(O)" + (309 + k), "forest tree seed");
                    }
            }
            if (name == "BusStop")
            {
                Travel(partner, "Farm", 77, 17, false);
                who.PeerEdit(partner.id);
            }
            who.Activate();
            Game1.currentLocation = area;
            who.Actor.currentLocation = area;
            who.Actor.Position = new Vector2(x, y + 0.25f) * 64;
            who.owner.MarkClean();
            who.owner.TickTree();
            int before = who.Actor.Items[slot]?.Stack ?? 0;
            int experience = who.Actor.experiencePoints[2];
            Require(area.checkAction(new xTile.Dimensions.Location(tx, ty), new xTile.Dimensions.Rectangle(), who.Actor)
                && !area.objects.ContainsKey(tile), "client pickup in " + name);
            // An incorrect client-side XP hint cannot override the site's reward.
            if (name == "Town") who.Actor.experiencePoints[2] = 999;
            who.SendGather(slot, before, () =>
            {
                if (name == "Town")
                    Require(who.Actor.experiencePoints[2] == experience, "XP hint survived the correction");
                who.Send(6, w => { w.Write(false); w.Write(name); who.outside.Write(w); });
                who.outside.MarkClean();
                who.outside.TickTree();
            }, split: name == "Town");
            if (name == "BusStop") Travel(partner, name, x, y, false);
            partner.ReceiveLocation(partner.outside);
            if (name == "BusStop")
            {
                partner.PeerEdit(who.id);
                who.PeerEdit(partner.id);
            }
            Require(who.Actor.Items[slot]?.QualifiedItemId == item && who.Actor.Items[slot].Stack == before + amount &&
                !partner.outside.Value.objects.ContainsKey(tile) && partner.Map.objects.Count() == 4,
                "inventory, scene or cached farm in " + name);
            Console.WriteLine("CHECK forage in " + name);
        }
        Collect("BusStop", 12, 24, 13, 23, a, 0, "(O)388", 3);
        Collect("Town", 2, 54, 3, 53, b, 9, "(O)24", 1);
        Collect("Beach", 38, 2, 39, 3, a, 1, "(O)390", 3);
        Collect("Mountain", 15, 38, 16, 37, b, 1, "(O)390", 5);
        Collect("Railroad", 29, 59, 30, 60, a, 0, "(O)388", 3);
        Collect("Backwoods", 14, 37, 15, 36, b, 0, "(O)388", 5);
        Collect("Forest", 69, 2, 70, 3, a, 9, "(O)188", 1);
        Require(a.Actor.experiencePoints[2] == 7 && b.Actor.experiencePoints[2] == 7, "authoritative gathering XP");
        Console.WriteLine("PASS loopback original client actions and scoped forage changes across seven outdoor scenes");
    }

    private static string Greenhouse(int port, Pair a, Pair b)
    {
        a.Join(port, 1, "Greenhouse");
        b.Join(port, 2, "Greenhouse");
        b.Peer(1);
        a.Peer(2);
        var at = new Vector2(10, 17);
        foreach (var p in new[] { a, b })
        {
            var entry = p.Map.buildings.OfType<StardewValley.Buildings.GreenhouseBuilding>().Single();
            Require(entry.nonInstancedIndoorsName.Value == "Greenhouse" && p.Map.greenhouseUnlocked.Value &&
                p.outside.Value.IsGreenhouse && !p.outside.Value.IsOutdoors, "missing greenhouse link");
        }
        a.Activate();
        var map = a.outside.Value;
        Game1.currentLocation = map;
        a.Actor.currentLocation = map;
        ((HoeDirt)map.terrainFeatures[at]).crop = new Crop("802", 10, 17, map);
        a.Send(6, w => { w.Write(false); w.Write("Greenhouse"); a.outside.Write(w); });
        a.ReceiveLocation(a.outside);
        a.ReceiveBag();
        b.ReceiveLocation(b.outside);
        Require(a.Actor.Items[9] == null &&
            ((HoeDirt)b.outside.Value.terrainFeatures[at]).crop?.indexOfHarvest.Value == "90",
            "cactus planting or shared map");
        return "two greenhouse roots and native cactus planting";
    }

    private static string Woodlot(int port, Pair a, Pair b)
    {
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        var pine = new Vector2(59, 18);
        var oak = new Vector2(62, 18);
        foreach (var p in new[] { a, b })
        {
            var tree = (Tree)p.Map.terrainFeatures[pine];
            Require(tree.treeType.Value == "3" && tree.growthStage.Value == 5 && tree.tapped.Value, "mature pine");
            var obj = p.Map.objects[pine];
            Require(obj.QualifiedItemId == "(BC)105" && obj.readyForHarvest.Value &&
                obj.heldObject.Value.ItemId == "726", "ripe tapper");
        }
        a.Activate();
        var finished = a.Map.objects[pine];
        finished.heldObject.Value = null;
        finished.readyForHarvest.Value = finished.showNextIndex.Value = false;
        a.SendFarm();
        a.scene = a.ReceiveMap(false);
        a.ReceiveBag();
        b.ReceiveFarm();
        b.ReceiveFarm();
        Require(a.Actor.Items.Single(i => i?.ItemId == "726").Stack == 1, "wrong pine tar yield");
        foreach (var p in new[] { a, b })
            Require(!p.Map.objects[pine].readyForHarvest.Value && p.Map.objects[pine].MinutesUntilReady > 0,
                "tap cycle failed to restart");
        foreach (var (cmd, answer, attached) in new[] { ("!untap 59 18", "Removed", false), ("!tap 59 18", "Attached", true) })
        {
            a.Send(10, w => { w.Write(0L); w.Write((short)0); w.Write(cmd); });
            a.Expect(10, -2, r => Require(r.ReadInt64() == 1 && r.ReadInt16() == 0 &&
                r.ReadString().Contains(answer), "tap command " + cmd));
            foreach (var p in new[] { a, b })
            {
                p.ReceiveFarm();
                p.ReceiveFarm();
                Require(((Tree)p.Map.terrainFeatures[pine]).tapped.Value == attached &&
                    p.Map.objects.ContainsKey(pine) == attached, "tap attachment disagreement");
            }
            a.ReceiveBag();
            Require(a.Actor.Items.Count(i => i?.QualifiedItemId == "(BC)105") == (attached ? 0 : 1), "tapper inventory");
        }
        a.Walk(61, 17, b);
        a.Activate();
        a.Map.terrainFeatures.Add(oak, new Tree("1", 0, false));
        a.SendFarm();
        a.ReceiveBag();
        b.ReceiveFarm();
        Require(a.Actor.Items[11] == null && ((Tree)b.Map.terrainFeatures[oak]).growthStage.Value == 0,
            "acorn or replicated seed");
        return "shared mature pine, tar collection, next cycle and oak planting";
    }

    private static string Orchard(int port, Pair a, Pair b)
    {
        Game1.fruitTreeData = DataLoader.FruitTrees(Game1.content);
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        var mature = new Vector2(59, 18);
        var young = new Vector2(62, 18);
        FruitTree Tree(Pair p, Vector2 at) => (FruitTree)p.Map.terrainFeatures[at];
        foreach (var p in new[] { a, b })
            Require(Tree(p, mature).treeId.Value == "633" && Tree(p, mature).fruit.Count == 3 &&
                Tree(p, mature).fruit.All(i => i.ItemId == "613"), "orchard baseline");
        a.Activate();
        Tree(a, mature).shake(mature, true);
        a.SendFarm();
        a.scene = a.ReceiveMap(false);
        a.ReceiveBag();
        b.ReceiveFarm();
        Require(a.Actor.Items.Any(i => i?.ItemId == "613" && i.Stack == 3) &&
            a.Map.debris.Count == 0 && Tree(b, mature).fruit.Count == 0, "shared fruit and predicted debris");
        a.Walk(61, 17, b);
        a.Activate();
        a.Map.terrainFeatures.Add(young, new FruitTree("633", 0));
        a.SendFarm();
        a.ReceiveBag();
        b.ReceiveFarm();
        Require(a.Actor.Items[9] == null && Tree(b, young).daysUntilMature.Value == 28,
            "sapling debit and shared placement");
        return "orchard baseline, real shake, single credit and shared planting";
    }

    private static string Field(int port, Pair a, Pair b)
    {
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        var players = new[] { a, b };
        var row = new[] { new Vector2(60, 16), new Vector2(60, 18), new Vector2(61, 18) };
        HoeDirt Soil(Pair p, Vector2 tile) => (HoeDirt)p.Map.terrainFeatures[tile];
        void Submit(Pair who, Action<HoeDirt, Vector2> edit)
        {
            who.Activate();
            Game1.currentLocation = who.Map;
            who.Actor.currentLocation = who.Map;
            who.owner.MarkClean();
            who.owner.TickTree();
            foreach (var t in row) edit(Soil(who, t), t);
            who.SendFarm();
            foreach (var p in players)
                foreach (var t in row) p.ReceiveFarm();
            who.ReceiveBag();
        }
        Submit(a, (soil, _) => soil.fertilizer.Value = "(O)370");
        Require(a.Actor.Items[8] == null && row.All(t => Soil(b, t).fertilizer.Value == "(O)370"), "row fertilizer");
        Submit(b, (soil, t) => soil.crop = new Crop("472", (int)t.X, (int)t.Y, b.Map));
        Require(b.Actor.Items[5].Stack == 7 && row.All(t => Soil(a, t).crop?.indexOfHarvest.Value == "24"), "row seeds");
        Console.WriteLine("CHECK grouped fertilizer and three seed debits");
        MeetIndoors(a, b);
        b.Walk(6, 8, a);
        for (int day = 2; day <= 5; day++)
        {
            float y = 7 + day % 2 * 0.25f;
            a.Walk(5, y, b);
            b.Walk(9, y, a);
            Settle(players, null, false, extraObjects: row.Length, day: day);
            foreach (var p in players)
                Require(row.All(t => Soil(p, t).state.Value == 1 &&
                    Soil(p, t).crop.currentPhase.Value == (day - 1)), "overnight row " + day);
        }
        a.Send(5, w => { w.Write((short)60); w.Write((short)17); w.Write("Farm"); w.Write((byte)32); });
        b.PeerEdit(1);
        b.Send(5, w => { w.Write((short)61); w.Write((short)17); w.Write("Farm"); w.Write((byte)32); });
        a.PeerEdit(2);
        b.PeerEdit(1);
        a.Board("!quest take harvest", "harvest 0/2 active");
        a.ReceiveTeam();
        b.Board("!order take harvest", "harvest 0/4 active");
        a.ReceiveTeam();
        b.ReceiveTeam();
        a.Journal("Personal Harvest 0/2", "Farm Harvest 0/4");
        Submit(a, (soil, _) => soil.crop = null);
        a.ReceiveTeam();
        a.PrivateNotice("!quest claim harvest");
        b.ReceiveTeam();
        foreach (var who in players) who.Journal("Farm Harvest 3/4");
        Require(players.All(p => row.All(t => Soil(p, t).crop == null)) &&
            a.Actor.Items.Single(i => i?.QualifiedItemId == "(O)24").Stack == 3 &&
            a.Actor.experiencePoints[0] == 24 && b.Actor.experiencePoints[0] == 0, "shared harvest");
        a.Board("!quest", "harvest 2/2 ready");
        b.Board("!order", "harvest 3/4 active");
        return "grouped fertilizer, planting, four mornings, harvest and shared task credit";
    }

    public static void Rebase(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);

        var late = new Vector2(61, 18);
        void LateRequest(NetRoot<GameLocation> old)
        {
            // A distinct client tick and a legitimate tile, but the root was replaced.
            old.Value.terrainFeatures.Add(late, new HoeDirt());
            a.Send(6, w => { w.Write(false); w.Write("Farm"); old.Write(w); });
        }
        void Till(Vector2 tile, int stamina)
        {
            a.Map.terrainFeatures.Add(tile, new HoeDirt());
            a.SendFarm();
            a.ReceiveBag();
            b.ReceiveFarm();
            Require(a.Actor.Stamina == stamina && b.Map.terrainFeatures[tile] is HoeDirt &&
                !b.Map.terrainFeatures.ContainsKey(late), "late command affected the new scene");
        }

        // Send only the location half of a discard. After a full correction a
        // new bag edit of the same amount cannot complete that old transaction.
        a.Activate();
        var first = a.scene;
        var pending = new Debris(ItemRegistry.Create("(O)388", 3), new Vector2(60, 18) * 64, a.Actor.Position);
        pending.DroppedByPlayerID.Value = a.id;
        a.Map.debris.Add(pending);
        a.SendFarm();
        a.ReceiveFarm();
        Require(a.Map.debris.Count == 0, "discard prediction not removed");
        a.Map.terrainFeatures.Add(new Vector2(40, 20), new HoeDirt());
        a.SendFarm();
        a.scene = a.ReceiveMap(false);
        a.ReceiveBag();
        Require(a.Actor.Stamina == 270 && a.Map.terrainFeatures.Count() == 0, "rejected till");
        a.Actor.Items[0].Stack -= 3;
        a.SendBag();
        a.ReceiveBag();
        Require(a.Actor.Items[0].Stack == 10 && a.Map.debris.Count == 0, "discard crossed a correction");
        LateRequest(first);
        Till(new Vector2(60, 18), 268);

        var refreshed = a.scene;
        a.EnterCabin();
        b.PeerEdit(1);
        a.Send(5, w => { w.Write((short)60); w.Write((short)17); w.Write("Farm"); w.Write((byte)36); });
        a.scene = a.ReceiveMap(true);
        a.PeerEdit(2);
        b.PeerEdit(1);
        LateRequest(refreshed);
        Till(new Vector2(59, 18), 266);
        Require(a.Map.terrainFeatures.Count() == 2 && b.Map.terrainFeatures.Count() == 2, "extra or missing till");
        Console.WriteLine("PASS loopback replaced farm root rejects old edits after correction and return warp");
    }

    public static void Rows(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        b.Actor.CurrentToolIndex = 3;
        b.SendBag();
        b.ReceiveBag();
        a.PeerEdit(2);
        var targets = new[] { new Vector2(60, 18), new Vector2(61, 18), new Vector2(60, 16) };
        foreach (var tile in targets) a.Map.terrainFeatures.Add(tile, new HoeDirt());
        a.SendFarm();
        a.ReceiveBag();
        foreach (var tile in targets) b.ReceiveFarm();
        Require(a.Actor.Stamina == 264 && targets.All(t => ((HoeDirt)b.Map.terrainFeatures[t]).state.Value == 0),
            "grouped till");
        foreach (var tile in targets) ((HoeDirt)b.Map.terrainFeatures[tile]).state.Value = 1;
        b.SendFarm();
        b.ReceiveBag();
        foreach (var tile in targets) a.ReceiveFarm();
        Require(b.Actor.Stamina == 264 && ((WateringCan)b.Actor.Items[3]).WaterLeft == 37 &&
            targets.All(t => ((HoeDirt)a.Map.terrainFeatures[t]).state.Value == 1), "grouped water");
        foreach (var tile in targets.Take(2)) a.Map.terrainFeatures.Remove(tile);
        a.SendFarm();
        a.ReceiveBag();
        b.ReceiveFarm();
        b.ReceiveFarm();
        a.Actor.Items[0].Stack = 99;
        a.Walk(60, 17.25f, b);
        a.ReceiveBag();
        Require(a.Actor.Items[0].Stack == 10 && a.Actor.Position == b.peer.Value.Position,
            "mixed movement and rejected inventory");
        Require(a.Actor.Stamina == 260 && new[] { a, b }.All(p => p.Map.terrainFeatures.Count() == 1 &&
            ((HoeDirt)p.Map.terrainFeatures[targets[2]]).state.Value == 1), "grouped removal");
        a.EnterCabin();
        b.PeerEdit(1);
        b.Actor.CurrentToolIndex = 0;
        b.SendBag();
        b.ReceiveBag();
        a.Send(5, w => { w.Write((short)60); w.Write((short)17); w.Write("Farm"); w.Write((byte)32); });
        b.PeerEdit(1);
        a.PeerEdit(2);
        Require(a.peer.Value.CurrentItem?.QualifiedItemId == "(O)388" && a.peer.Value.CurrentItem.Stack == 1,
            "reunion hand");
        Console.WriteLine("PASS loopback grouped till, watering, removal and public hand on reunion");
    }
}
