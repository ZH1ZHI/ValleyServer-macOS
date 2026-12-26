using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.TerrainFeatures;

internal sealed partial class Pair
{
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
