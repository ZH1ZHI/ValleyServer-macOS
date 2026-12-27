using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.TerrainFeatures;

internal sealed partial class Pair
{
    private static string CutCrops(int port, Pair a, Pair b, string scenario)
    {
        string product = scenario switch
        {
            "cut-rice" => "271", "cut-wheat" => "262", "cut-fiber" or "cut-indoor" => "771", _ => "250"
        };
        bool indoor = scenario == "cut-indoor", race = scenario == "cut-race";
        bool mixed = scenario is "cut-mixed" or "cut-mixed-full";
        bool full = scenario is "cut-full" or "cut-mixed-full";
        string area = indoor ? "Greenhouse" : null;
        Contracts.PrepareMining();
        a.Join(port, 1, area);
        b.Join(port, 2, area);
        b.Peer(1);
        a.Peer(2);
        var row = indoor ? new[] { new Vector2(10, 17), new Vector2(11, 17) } :
            new[] { new Vector2(60, 18), new Vector2(61, 18) };
        GameLocation MapOf(Pair who) => (indoor ? who.outside : who.scene).Value;
        HoeDirt Dirt(Pair who, Vector2 tile) => (HoeDirt)MapOf(who).terrainFeatures[tile];
        void Receive(Pair who) => who.ReceiveLocation(indoor ? who.outside : who.scene);
        void Equip(Pair who, Pair observer)
        {
            if (!indoor)
            {
                who.Board("!scythe", "Issued");
                who.ReceiveBag();
            }
            who.Actor.CurrentToolIndex = 9;
            who.SendBag();
            who.ReceiveBag();
            observer.PeerEdit(who.id);
        }

        var patches = new[] { new Vector2(59, 18), new Vector2(59, 17) };
        void CheckGrass(Pair viewer)
        {
            if (!mixed) return;
            var terrain = viewer.Map.terrainFeatures;
            Require(((Grass)terrain[patches[0]]).numberOfWeeds.Value == (full ? 4 : 3) &&
                terrain.ContainsKey(patches[1]) == full, "grass and crops did not settle together");
        }
        void Swing(Pair who)
        {
            who.Activate();
            var map = Game1.currentLocation = who.Actor.currentLocation = MapOf(who);
            var scythe = (StardewValley.Tools.MeleeWeapon)who.Actor.CurrentTool;
            scythe.lastUser = who.Actor;
            who.Actor.Position = new Vector2((indoor ? 9 : 59) + who.id, indoor ? 18 : 17) * 64;
            who.Actor.FacingDirection = indoor ? 0 : 2;
            foreach (var tile in row)
            {
                var soil = Dirt(who, tile);
                Require(soil.crop?.indexOfHarvest.Value == product &&
                    soil.crop.GetHarvestMethod().ToString() == "Scythe", "ripe scythe crop in field");
                Require(!soil.performToolAction(scythe, 0, tile) && soil.crop == null, "scythe harvest");
            }
            if (mixed)
                foreach (var tile in patches)
                    if (map.terrainFeatures[tile].performToolAction(scythe, 0, tile))
                        map.terrainFeatures.Remove(tile);
            Require(map.debris.Count > 0, "client predicted a harvest");
            if (indoor) who.Send(6, w => { w.Write(false); w.Write(area); who.outside.Write(w); });
            else who.SendFarm();
        }

        Equip(a, b);
        if (race) Equip(b, a);
        Swing(a);
        Receive(a);
        Require(MapOf(a).debris.Count == 0, "removed client-only harvest predictions");
        if (full)
        {
            a.scene = a.ReceiveMap(false);
            a.ReceiveBag();
            Require(row.All(t => Dirt(a, t).crop != null && Dirt(b, t).crop != null) &&
                a.Map.debris.Count == 0, "full bag lost a crop");
            CheckGrass(a);
            CheckGrass(b);
            return "full backpack restores both crops without duplicate drops";
        }
        foreach (var _ in row) Receive(a);
        a.ReceiveBag();
        // Deliberately leave A's edits queued for B to force a stale second
        // swing with genuine client-generated keys and creation versions.
        if (race) Swing(b);
        foreach (var _ in row) Receive(b);
        if (mixed)
            foreach (var _ in patches) Receive(b);
        CheckGrass(a);
        CheckGrass(b);
        if (race)
        {
            Receive(b);
            b.scene = b.ReceiveMap(false);
            b.ReceiveBag();
        }
        foreach (var viewer in new[] { a, b })
            Require(row.All(t => Dirt(viewer, t).crop == null) && MapOf(viewer).debris.Count == 0, "shared harvest");
        Require(a.Actor.Items[10]?.QualifiedItemId == "(O)" + product &&
            a.Actor.Items[10].Stack == (product == "771" ? 8 : 2) &&
            !b.Actor.Items.Any(i => i?.QualifiedItemId == "(O)" + product), "exact server harvest");
        return "native scythe on two mature crops " + scenario;
    }

    private static string Scythe(int port, Pair a, Pair b)
    {
        Contracts.PrepareMining();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        a.Activate();
        Game1.currentLocation = a.Actor.currentLocation = a.Map;
        var left = new Vector2(60, 18);
        var right = new Vector2(61, 18);
        static int Size(Pair p, Vector2 tile) => p.Map.terrainFeatures.TryGetValue(tile, out var value)
            ? ((Grass)value).numberOfWeeds.Value : 0;
        Require(Size(a, left) == 4 && Size(b, right) == 2, "resumed grass density");
        a.Send(10, w => { w.Write(0L); w.Write((short)0); w.Write("!scythe"); });
        a.Expect(10, -2, r => Require(r.ReadInt64() == 1 && r.ReadInt16() == 0 &&
            r.ReadString().Contains("Issued"), "scythe command"));
        a.ReceiveBag();
        Require(a.Actor.Items[9]?.QualifiedItemId == "(W)47", "ordinary scythe");
        (a.Actor.Items[10], a.Actor.Items[9]) = (a.Actor.Items[9], a.Actor.Items[10]);
        a.SendBag();
        a.ReceiveBag();
        a.Actor.CurrentToolIndex = 10;
        a.SendBag();
        a.ReceiveBag();
        b.PeerEdit(1);
        var scythe = (StardewValley.Tools.MeleeWeapon)a.Actor.CurrentTool;
        Require(scythe.QualifiedItemId == "(W)47" && scythe.Category == -99 && scythe.isScythe() &&
            scythe.minDamage.Value == 1 && scythe.maxDamage.Value == 3, "scythe identity");
        scythe.lastUser = a.Actor;
        for (int i = 1; i <= 4; i++)
        {
            int hits = 0;
            foreach (var tile in new[] { left, right })
                if (a.Map.terrainFeatures.TryGetValue(tile, out var grass))
                {
                    if (grass.performToolAction(scythe, 0, tile)) a.Map.terrainFeatures.Remove(tile);
                    hits++;
                }
            a.SendFarm();
            for (int j = 0; j < hits; j++) b.ReceiveFarm();
            foreach (var p in new[] { a, b })
                Require(Size(p, left) == 4 - i && Size(p, right) == Math.Max(2 - i, 0), "sweep " + i);
        }
        return "issued and equipped scythe, two densities, mixed grass updates and removals";
    }

    private static string GrassStarter(int port, Pair a, Pair b, bool bagFirst)
    {
        a.Join(port, 1, "SeedShop");
        b.Join(port, 2, "SeedShop");
        b.Peer(1);
        a.Peer(2);
        new ForageWalk(a, b, a.outside.Value).StartPasture(bagFirst);
        return "seed shop purchase, grass placed on a shared farm and one starter consumed";
    }

    private sealed partial class ForageWalk
    {
        internal void StartPasture(bool bagFirst)
        {
            Buy(a, 9, "297", 100);
            Go("Town");
            Go("BusStop");
            Go("Farm");
            var tile = new Vector2(60, 21);
            Approach(a, 60, 20, 0);
            a.Activate();
            Game1.currentLocation = a.Actor.currentLocation = a.Map;
            a.owner.MarkClean();
            a.owner.TickTree();
            a.Actor.CurrentToolIndex = 9;
            a.SendBag();
            b.PeerEdit(1);
            Game1.floorPathData ??= DataLoader.FloorsAndPaths(Game1.content);
            var starter = (StardewValley.Object)a.Actor.Items[9];
            Require(starter.QualifiedItemId == "(O)297" && starter.placementAction(a.Map, (int)tile.X * 64,
                (int)tile.Y * 64, a.Actor) && a.Map.terrainFeatures[tile] is Grass, "original grass placement");
            a.Actor.reduceActiveItemByOne();
            Console.WriteLine("CHECK starter placed at " + tile);
            if (bagFirst) a.SendBag();
            a.SendFarm();
            if (!bagFirst) a.SendBag();
            a.ReceiveBag();
            b.PeerEdit(1);
            b.ReceiveFarm();
            Require(a.Actor.Items[9] == null && a.Map.terrainFeatures[tile] is Grass &&
                b.Map.terrainFeatures[tile] is Grass, "grass starter debit and shared terrain");
        }
    }

    private static string Pasture(int port, Pair a, Pair b)
    {
        Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        a.Join(port, 1);
        var gate = new Vector2(62, 43);
        var egg = new Vector2(4, 7);
        AnimalHouse Home(Pair p) => (AnimalHouse)p.Map.buildings.Single(h => h.buildingType.Value == "Coop").indoors.Value;
        long id = Home(a).animalsThatLiveHere.Single();
        Require(Home(a).animals[id].myID.Value == id && !a.Map.animals.Any() &&
            a.Map.terrainFeatures.TryGetValue(gate, out var patch) && patch is Grass, "pasture before the door opens");
        void Check(Pair p, bool outside, bool petted, Vector2 tile)
        {
            var home = Home(p);
            Require(home.animalsThatLiveHere.Single() == id && home.objects[egg].ItemId == "176" &&
                home.animals.Count() + p.Map.animals.Count() == 1 && !p.Map.terrainFeatures.ContainsKey(gate),
                "lost egg, grass, duplicate animal or missing resident");
            var hen = (outside ? p.Map.animals : home.animals)[id];
            Require(hen.myID.Value == id && hen.ownerID.Value == 1 && hen.fullness.Value == 255 &&
                hen.wasPet.Value == petted && hen.Position == tile * 64, $"wrong animal at {hen.Position}, expected {tile * 64}");
        }
        // Read the two dictionary edits and the grazed terrain. Join the
        // second client after the move so its full map must match the deltas.
        a.ReceiveFarm(14000);
        a.ReceiveFarm();
        a.ReceiveFarm();
        Check(a, true, false, gate);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        Check(b, true, false, gate);
        a.Activate();
        Game1.currentLocation = a.Actor.currentLocation = a.Map;
        a.Actor.Position = new Vector2(61, 43.25f) * 64;
        Game1.timeOfDay = 1640;
        Pet(a, a.Map, a.Map.animals[id]);
        a.SendFarm();
        a.ReceiveFarm();
        b.ReceiveFarm();
        a.ReceiveBag();
        foreach (var p in new[] { a, b }) Check(p, true, true, gate);
        foreach (var p in new[] { a, b }) p.ReceiveFarm(14000);
        var step = a.Map.animals[id].Position / 64;
        Require(Math.Abs(step.X - gate.X) + Math.Abs(step.Y - gate.Y) == 1, "missing pasture movement");
        foreach (var p in new[] { a, b }) Check(p, true, true, step);
        foreach (var p in new[] { a, b })
        {
            p.ReceiveFarm(14000);
            Check(p, true, true, gate);
        }
        foreach (var p in new[] { a, b })
        {
            p.ReceiveFarm(14000);
            p.ReceiveFarm();
            Check(p, false, true, new Vector2(3, 7));
        }
        return "grass meal, late join, outdoor pet, same step and evening return with egg intact";
    }
}
