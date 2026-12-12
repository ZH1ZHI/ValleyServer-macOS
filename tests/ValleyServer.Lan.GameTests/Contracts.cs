using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Netcode;
using StardewValley;
using StardewValley.Network;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

// Managed serialization only. No Game constructor, window, input polling, audio,
// Steam or title screen. Only the explicit four-player LAN test uses a remote endpoint.
internal static class Contracts
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    private static T Blank<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));
    private static void Set(string field, object value, object instance = null) =>
        (typeof(Game1).GetField(field, Flags) ?? throw new MissingFieldException(field)).SetValue(instance, value);

    private sealed class Data : LocalizedContentManager
    {
        public Data() : base(new GameServiceContainer(), "Content") { }
        public override T Load<T>(string assetName) => typeof(T) == typeof(Texture2D) ? Blank<T>() : base.Load<T>(assetName);
    }

    private sealed class Display : xTile.Display.IDisplayDevice
    {
        public void LoadTileSheet(xTile.Tiles.TileSheet sheet) { }
        public void DisposeTileSheet(xTile.Tiles.TileSheet sheet) { }
        public void BeginScene(SpriteBatch batch) { }
        public void SetClippingRegion(xTile.Dimensions.Rectangle clipping) { }
        public void DrawTile(xTile.Tiles.Tile tile, xTile.Dimensions.Location point, float depth) { }
        public void EndScene() { }
    }

    private static void Setup()
    {
        Game1.content = new Data();
        Set("multiplayer", new Multiplayer());
        var instance = Blank<Game1>();
        Set("game1", instance);
        Set("_locations", new List<GameLocation>(), instance);
        Game1.currentGameTime = new GameTime();
        GameRunner.instance = Blank<GameRunner>();
        typeof(GameRunner).GetField("gameInstances", Flags).SetValue(GameRunner.instance, new List<Game1>());
        CraftingRecipe.craftingRecipes = new();
        CraftingRecipe.cookingRecipes = new();
        Game1.netWorldState = new NetRoot<NetWorldState>(new NetWorldState());
        Set("_player", new Farmer());
        Game1.player.UniqueMultiplayerID = 1;
        Set("xTileContent", Game1.content, instance);
        Game1.mapDisplayDevice = new Display();
        Game1.multiplayerMode = 1;
        Game1.otherFarmers = new NetRootDictionary<long, Farmer>();
        Game1.options = Blank<Options>();
        // Local forage quality evaluates the empty buff list and marks its UI dirty.
        Set("buffsDisplay", Blank<StardewValley.Menus.BuffsDisplay>());
        Set("_temporaryContent", Game1.content.CreateTemporary());
        typeof(ItemRegistry).GetMethod("RegisterItemTypes", Flags).Invoke(null, null);
        Game1.locationData = DataLoader.Locations(Game1.content);
        Game1.locationContextData = DataLoader.LocationContexts(Game1.content);
        Game1.objectData = DataLoader.Objects(Game1.content);
        Game1.bigCraftableData = DataLoader.BigCraftables(Game1.content);
        Game1.buildingData = DataLoader.Buildings(Game1.content);
        Game1.toolData = DataLoader.Tools(Game1.content);
        Game1.weaponData = DataLoader.Weapons(Game1.content);
        Game1.pantsData = DataLoader.Pants(Game1.content);
        Game1.shirtData = DataLoader.Shirts(Game1.content);
    }

    internal static void UsePlayer(Farmer player) => Set("_player", player);

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidDataException(label);
    }

    private static void Read(string name, int kind, Action<BinaryReader> parse)
    {
        using var input = File.OpenRead("data/" + name);
        using var r = new BinaryReader(input);
        Check(r.ReadByte() == kind && r.ReadInt64() == (kind == 3 ? 0 : -2) && r.ReadInt32() == input.Length - 13, name);
        parse(r);
        Check(input.Position == input.Length, "trailing bytes " + name);
        Console.WriteLine("CHECK " + name);
    }

    private static void Run()
    {
        Setup();
        var farm = new NetRoot<GameLocation>();
        Read("farm", 3, r =>
        {
            Check(!r.ReadBoolean(), "farm activation");
            farm.ReadConnectionPacket(r);
        });
        var map = (Farm)farm.Value;
        Check(map.Name == "Farm" && map.buildings.Any(b => b.indoors.Value?.NameOrUniqueName == "Cabin"), "cabin");
        Game1.locations.Add(map);
        var host = new NetFarmerRoot();
        var team = new NetRoot<FarmerTeam>();
        var world = new NetRoot<NetWorldState>();
        Read("host", 1, r =>
        {
            host.ReadConnectionPacket(r);
            team.ReadConnectionPacket(r);
            world.ReadConnectionPacket(r);
        });
        Check(host.Value.UniqueMultiplayerID == -2, "host ID");
        Read("clock", 12, world.Read);
        for (int i = 0; i < 20; i++) world.TickTree();
        Check(((NetInt)typeof(NetWorldState).GetField("timeOfDay", Flags).GetValue(world.Value)).Value == 610, "clock");
        var player = new NetFarmerRoot(Game1.player);
        using (var sink = new BinaryWriter(Stream.Null)) player.CreateConnectionPacket(sink, 2L);
        player.MarkClean();
        Read("bag", 0, r =>
        {
            Check(r.ReadInt64() == 1, "private bag");
            player.Read(r);
        });
        for (int i = 0; i < 20; i++) player.TickTree();
        var can = (WateringCan)player.Value.Items[3];
        Check(can.WaterLeft == 6 && player.Value.Items[0].Stack == 10, "item states");
        player.MarkClean();
        player.TickTree();
        can.WaterLeft = 40;
        using (var output = new BinaryWriter(File.Create("data/refill"))) player.Write(output);
        void Edit(string name) => Read(name, 6, r =>
        {
            Check(!r.ReadBoolean() && r.ReadString() == "Farm", "farm edit");
            farm.Read(r);
            for (int i = 0; i < 20; i++) farm.TickTree();
        });
        Edit("till");
        var soil = (HoeDirt)map.terrainFeatures[new Vector2(60, 18)];
        Check(soil.state.Value == 0, "dry soil");
        Edit("water");
        Check(soil.state.Value == 1, "wet soil");
        Edit("chest");
        Check(map.objects[new Vector2(60, 19)] is StardewValley.Objects.Chest, "chest");
        Edit("jar");
        Check(map.objects[new Vector2(61, 18)].QualifiedItemId == "(BC)15", "jar");
        Edit("drop");
        Check(map.debris.Count == 1, "drop");
        Edit("pickup");
        Check(map.debris.Count == 0, "pickup");
        var bin = map.buildings.OfType<StardewValley.Buildings.ShippingBin>().Single();
        Check(bin.tileX.Value == 64 && bin.tileY.Value == 18, "shipping bin footprint");
        Edit("sold");
        Check(map.getShippingBin(player.Value).Single().Stack == 4, "shared shipments");
        Edit("empty");
        var current = map.getShippingBin(player.Value);
        Check(current.Count == 0, "empty bin");
        farm.MarkClean();
        farm.TickTree();
        current.Add(ItemRegistry.Create("(O)388", 3));
        using (var output = new BinaryWriter(File.Create("data/deposit"))) farm.Write(output);
        farm.MarkClean();
        farm.TickTree();
        current.RemoveAt(0);
        using (var output = new BinaryWriter(File.Create("data/undo"))) farm.Write(output);
        farm.MarkClean();
        farm.TickTree();
        var target = new Vector2(62, 19);
        map.terrainFeatures.Add(target, new HoeDirt());
        map.debris.Add(new Debris("(O)330", target * 64 + new Vector2(32, 32), target * 64));
        using (var output = new BinaryWriter(File.Create("data/dig"))) farm.Write(output);
        Console.WriteLine("PASS original Netcode read all frames");
    }

    public static int Main(string[] args)
    {
        try
        {
            var version = typeof(Game1).Assembly.GetName().Version;
            Console.WriteLine("ASSEMBLY " + version);
            Check(version.ToString().StartsWith("1.6.15."), "Expected game 1.6.15");
            if (args.Length == 0) Run();
            else
            {
                Setup();
                if (args.Length > 3 || args.Length == 3 && args[1] is not ("four" or "four-resume" or "lan-four"))
                    throw new ArgumentException("Expected a port, case and optional night count");
                if (args.Length == 2 && args[1] == "lan-four") throw new ArgumentException("Expected a LAN address");
                int days = args.Length == 3 && args[1] != "lan-four" ? int.Parse(args[2]) : 1;
                if (days is < 1 or > 1120) throw new ArgumentOutOfRangeException(nameof(days));
                int port = int.Parse(args[0]);
                Console.WriteLine("READY network client");
                switch (args.Length == 1 ? "pair" : args[1])
                {
                    case "forage": Pair.Forage(port); break;
                    case "outdoors": Pair.Outdoors(port, false); break;
                    case "outdoors-resume": Pair.Outdoors(port, true); break;
                    case "rows": Pair.Rows(port); break;
                    case "rebase": Pair.Rebase(port); break;
                    case "field": Pair.Field(port); break;
                    case "pair": Pair.Test(port); break;
                    case "resume": Pair.Resume(port); break;
                    case "separate": Pair.Separate(port); break;
                    case "gift": Pair.Gift(port); break;
                    case "lan-four": Pair.Four(port, 1, false, System.Net.IPAddress.Parse(args[2])); break;
                    case "four": Pair.Four(port, days, false); break;
                    case "four-resume": Pair.Four(port, days, true); break;
                    case "storage": Pair.Storage(port); break;
                    case "legacy": Pair.Storage(port, legacy: true); break;
                    case "sign": Pair.Signs(port, false); break;
                    case "sign-resume": Pair.Signs(port, true); break;
                    case "cabin": Pair.Cabin(port); break;
                    case "workshop": Pair.Workshop(port); break;
                    case "craft": Pair.Craft(port); break;
                    case "barriers": Pair.Barriers(port); break;
                    case "craft-resume": Pair.CraftResume(port); break;
                    default: throw new ArgumentException("Unrecognized case");
                }
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
