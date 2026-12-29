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
using StardewValley.Menus;
using StardewValley.Network;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

// Managed serialization only. No Game constructor, window, input polling, audio,
// Steam or title screen. Only explicit LAN tests use a remote endpoint.
internal static class Contracts
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    private static T Blank<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));
    private static void Set(string field, object value, object instance = null) =>
        (typeof(Game1).GetField(field, Flags) ?? throw new MissingFieldException(field)).SetValue(instance, value);

    private sealed class Data : LocalizedContentManager
    {
        public Data() : base(new GameServiceContainer(), "Content") { }
        public override T Load<T>(string assetName)
        {
            if (typeof(T) != typeof(Texture2D)) return base.Load<T>(assetName);
            // AnimatedSprite computes frames from dimensions even in a non-rendering client.
            var texture = Blank<T>();
            typeof(Texture2D).GetField("width", Flags).SetValue(texture, 64);
            typeof(Texture2D).GetField("height", Flags).SetValue(texture, 128);
            return texture;
        }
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

    // The note menu announces a deposit to the graphical chat overlay. The
    // two test peers have separate Lidgren connections and no Game1.client.
    private sealed class NoteMultiplayer : Multiplayer
    {
        public override void globalChatInfoMessage(string key, params string[] args)
        {
            if (key is not ("BundleDonate" or "Bundle" or "BuildingBuild")) base.globalChatInfoMessage(key, args);
        }
    }

    // Rock-breaking sprites normally use the graphics client's own socket.
    // Leave the location tree (including debris) on the test peer's connection.
    private sealed class MiningMultiplayer : Multiplayer
    {
        public override void broadcastSprites(GameLocation location, params TemporaryAnimatedSprite[] sprites) { }
        public override void broadcastSprites(GameLocation location, TemporaryAnimatedSpriteList sprites) { }
    }

    internal static void PrepareMining() => Set("multiplayer", new MiningMultiplayer());

    internal static void PrepareNoteMenu()
    {
        if (Game1.temporaryContent is Data) return;
        Set("multiplayer", new NoteMultiplayer());
        Set("_temporaryContent", new Data());
        PrepareMenu();
    }

    internal static void PrepareMenu()
    {
        Game1.mouseCursors ??= Game1.content.Load<Texture2D>("LooseSprites/Cursors");
        Game1.uiViewport = new xTile.Dimensions.Rectangle(0, 0, 1280, 720);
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
        // A full inventory can prompt the client to check the action binding.
        // This runner has no input device or user configuration.
        Game1.options.actionButton = Array.Empty<InputButton>();
        // Local forage quality evaluates the empty buff list and marks its UI dirty.
        Set("buffsDisplay", Blank<StardewValley.Menus.BuffsDisplay>());
        Set("_temporaryContent", Game1.content.CreateTemporary());
        typeof(ItemRegistry).GetMethod("RegisterItemTypes", Flags).Invoke(null, null);
        Game1.locationData = DataLoader.Locations(Game1.content);
        Game1.locationContextData = DataLoader.LocationContexts(Game1.content);
        Game1.objectData = DataLoader.Objects(Game1.content);
        Game1.cropData = DataLoader.Crops(Game1.content);
        Game1.bigCraftableData = DataLoader.BigCraftables(Game1.content);
        Game1.buildingData = DataLoader.Buildings(Game1.content);
        Game1.toolData = DataLoader.Tools(Game1.content);
        Game1.weaponData = DataLoader.Weapons(Game1.content);
        Game1.pantsData = DataLoader.Pants(Game1.content);
        Game1.shirtData = DataLoader.Shirts(Game1.content);
    }

    // The first update of the ferry departure reads the screen size, fade
    // state and track requests. Supply those values without creating an OS
    // window, graphics context or audio device.
    internal static void PrepareDeparture()
    {
        if (Game1.graphics != null) return;
        var display = Blank<GraphicsDeviceManager>();
        var device = Blank<GraphicsDevice>();
        GC.SuppressFinalize(display);
        GC.SuppressFinalize(device);
        typeof(GraphicsDeviceManager).GetField("_graphicsDevice", Flags).SetValue(display, device);
        typeof(GraphicsDevice).GetField("_viewport", Flags).SetValue(device, new Viewport(0, 0, 1280, 720));
        Set("graphics", display);
        Game1.viewport = new xTile.Dimensions.Rectangle(0, 0, 1280, 720);
        Game1.characterData ??= DataLoader.Characters(Game1.content);
        Set("screenFade", new StardewValley.BellsAndWhistles.ScreenFade(() => false, () => { }));
        Set("_instanceRequestedMusicTracks",
            new Dictionary<StardewValley.GameData.MusicContext, KeyValuePair<string, bool>>(), Game1.game1);
    }

    internal static void UsePlayer(Farmer player) => Set("_player", player);

    internal static IList<StardewValley.Quests.IQuest> OpenJournal()
    {
        Set("dayTimeMoneyBox", Blank<DayTimeMoneyBox>());
        var log = new QuestLog();
        return (IList<StardewValley.Quests.IQuest>)typeof(QuestLog).GetMethod("GetAllQuests", Flags).Invoke(log, null);
    }

    // The windowless harness doesn't run the normal local map loader. The
    // ranch action checks for pets in the host's house before listing supplies.
    internal static void PrepareCounter(GameLocation farm)
    {
        PrepareMenu();
        Game1.characterData ??= DataLoader.Characters(Game1.content);
        Game1.cropData ??= DataLoader.Crops(Game1.content);
        Game1.fruitTreeData ??= DataLoader.FruitTrees(Game1.content);
        if (Game1.currentLocation.Name != "AnimalShop") return;
        if (!Game1.locations.Any(l => l.Name == "Farm")) Game1.locations.Add(farm);
        if (!Game1.locations.Any(l => l.Name == "FarmHouse"))
            Game1.locations.Add(new StardewValley.Locations.FarmHouse(
                Game1.locationData["FarmHouse"].CreateOnLoad.MapPath, "FarmHouse"));
    }

    // The game loads these locations before opening the remote building view.
    // A non-instanced interior missing from the lookup recurses through the farm.
    // Supply dimensions and key bindings only. No window, audio device or game loop.
    private sealed class PlacementInput : InputState
    {
        public override Microsoft.Xna.Framework.Input.MouseState GetMouseState() => new(384, 320, 0, Microsoft.Xna.Framework.Input.ButtonState.Released,
            Microsoft.Xna.Framework.Input.ButtonState.Released, Microsoft.Xna.Framework.Input.ButtonState.Released,
            Microsoft.Xna.Framework.Input.ButtonState.Released, Microsoft.Xna.Framework.Input.ButtonState.Released);
        public override Microsoft.Xna.Framework.Input.KeyboardState GetKeyboardState() => default;
    }

    // Both client roots run in one windowless process. The game normally
    // completes a warp on the next frame. Don't carry that pending warp,
    // keyboard focus or location lookup into the other player's transaction.
    private sealed class EndPreview(Action cleanup) : IDisposable
    {
        public void Dispose() => cleanup();
    }

    internal static IDisposable Preview(GameLocation farm, GameLocation shop, Farmer buyer)
    {
        PrepareDeparture();
        var input = Game1.input;
        var viewport = Game1.viewport;
        var frozen = Game1.viewportFreeze;
        var request = Game1.locationRequest;
        var fading = Game1.fadeToBlack;
        var keyboard = Game1.keyboardDispatcher;
        var locations = Game1.locations.ToArray();
        var scope = new EndPreview(() =>
        {
            Game1.locations.Clear();
            foreach (var location in locations) Game1.locations.Add(location);
            Game1.flushLocationLookup();
            Game1.input = input;
            Game1.viewport = viewport;
            Game1.viewportFreeze = frozen;
            Game1.locationRequest = request;
            Game1.fadeToBlack = fading;
            Game1.keyboardDispatcher = keyboard;
            Game1.activeClickableMenu = null;
            Game1.dialogueUp = false;
            Game1.currentLocation = buyer.currentLocation = shop;
            buyer.CanMove = true;
        });
        try
        {
            Game1.locations.Clear();
            Game1.flushLocationLookup();
            PreparePlacement(farm, shop);
            Game1.viewport = new xTile.Dimensions.Rectangle(0, 0, 1280, 720);
            Game1.keyboardDispatcher ??= Blank<KeyboardDispatcher>();
            return scope;
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    private static void PreparePlacement(GameLocation farm, GameLocation shop)
    {
        PrepareNoteMenu();
        PrepareCounter(farm);
        Game1.farmAnimalData ??= DataLoader.FarmAnimals(Game1.content);
        // The native random spawn may collide with an existing egg. Its
        // passability check queries the normal floor and path definitions.
        Game1.floorPathData ??= DataLoader.FloorsAndPaths(Game1.content);
        var chars = Enumerable.Range(32, 95).Select(i => (char)i).ToList();
        var rects = chars.Select(_ => new Rectangle(0, 0, 8, 16)).ToList();
        Game1.smallFont = Game1.dialogueFont = Game1.tinyFont = new SpriteFont(Game1.mouseCursors, rects, rects,
            chars, 16, 0, chars.Select(_ => new Vector3(0, 8, 0)).ToList(), '?');
        if (!Game1.locations.Contains(farm)) Game1.locations.Add(farm);
        if (!Game1.locations.Any(x => x.Name == "FarmHouse"))
            Game1.locations.Add(new StardewValley.Locations.FarmHouse(
                Game1.locationData["FarmHouse"].CreateOnLoad.MapPath, "FarmHouse"));
        foreach (string name in farm.buildings.Select(b => b.nonInstancedIndoorsName.Value)
            .Where(n => !string.IsNullOrEmpty(n)).Distinct())
            if (!Game1.locations.Any(x => x.Name == name))
                Game1.locations.Add(new GameLocation(Game1.locationData[name].CreateOnLoad.MapPath, name));
        if (!Game1.locations.Contains(shop)) Game1.locations.Add(shop);
        Game1.activeClickableMenu = null;
        Game1.input = new PlacementInput();
        Set("zoomModifier", 1f, Game1.game1);
        Game1.options.desiredBaseZoomLevel = Game1.options.desiredUIScale = 1;
        Game1.options.baseZoomLevel = Game1.options.baseUIScale = 1;
        foreach (var field in typeof(Options).GetFields(BindingFlags.Instance | BindingFlags.Public))
            if (field.FieldType == typeof(InputButton[]) && field.GetValue(Game1.options) == null)
                field.SetValue(Game1.options, Array.Empty<InputButton>());
    }

    internal static void PlacePointer(int x, int y)
    {
        Game1.oldMouseState = Game1.input.GetMouseState();
        Game1.viewport = new xTile.Dimensions.Rectangle(x * 64 - Game1.getMouseX(), y * 64 - Game1.getMouseY(), 1280, 720);
    }

    internal static void FinishFade()
    {
        var fade = (StardewValley.BellsAndWhistles.ScreenFade)typeof(Game1).GetField("screenFade", Flags).GetValue(null);
        for (int i = 0; i < 300 && Game1.globalFade; i++) fade.UpdateGlobalFade();
        Check(!Game1.globalFade, "placement fade");
    }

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

    private static void CheckStandardBundles()
    {
        var rows = File.ReadAllLines("data/standard-bundles").ToDictionary(row => int.Parse(row.Split('/')[0]));
        int count = 0, needed = 0, gold = 0;
        foreach (var entry in DataLoader.Bundles(Game1.content))
        {
            var key = entry.Key.Split('/');
            int id = int.Parse(key[1]);
            if (id == 36) continue; // The abandoned store is a separate project.
            int room = StardewValley.Locations.CommunityCenter.getAreaNumberFromName(key[0]);
            var fields = entry.Value.Split('/');
            var ingredients = fields[2].Split(' ');
            int n = int.TryParse(fields[4], out int required) ? required : ingredients.Length / 3;
            Check(rows.Remove(id, out string host) && host == $"{id}/{room}/{n}/{fields[2]}",
                $"standard bundle {entry.Key} differs in room, required count, items, quality or price");
            if (room == 4) gold += int.Parse(ingredients[1]);
            else { count += ingredients.Length / 3; needed += n; }
        }
        Check(rows.Count == 0 && count == 125 && needed == 106 && gold == 42500, "standard bundle totals");
        Console.WriteLine($"PASS standard bundles {count} options, {needed} contributions and {gold}g");
    }

    private static void Run()
    {
        Setup();
        CheckStandardBundles();
        var farm = new NetRoot<GameLocation>();
        Read("farm", 3, r =>
        {
            Check(!r.ReadBoolean(), "farm activation");
            farm.ReadConnectionPacket(r);
        });
        var map = (Farm)farm.Value;
        Check(map.Name == "Farm" && map.buildings.Any(b => b.indoors.Value?.NameOrUniqueName == "Cabin"), "cabin");
        Game1.locations.Add(map);
        using (var output = new BinaryWriter(File.Create("data/plantings")))
        {
            foreach (var (seed, data) in Game1.cropData)
            {
                if (!Game1.objectData.ContainsKey(seed) || !Game1.objectData.ContainsKey(data.HarvestItemId)) continue;
                var crop = new Crop(seed, 60, 18, map);
                using var bytes = new MemoryStream();
                using var fields = new BinaryWriter(bytes);
                crop.NetFields.WriteFull(fields);
                output.Write(seed);
                output.Write((int)bytes.Length);
                output.Write(bytes.ToArray());
            }
        }
        // Reproduce the order on a community center reconnect. The concrete
        // CommunityCenter constructor needs Game1.serverHost to already exist.
        var preloaded = new NetRoot<GameLocation>();
        Read("preload-cc", 3, r =>
        {
            Check(!r.ReadBoolean() && Game1.serverHost == null, "community center before host");
            preloaded.ReadConnectionPacket(r);
        });
        Check(preloaded.Value.NameOrUniqueName == "CommunityCenter" && !preloaded.Value.IsOutdoors &&
            preloaded.Value.warps.Any(w => w.TargetName == "Town"), "community center reconnect exit");
        Console.WriteLine("PASS community center preload before host introduction");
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
        Check(world.Value.LowestMineLevel == 2, "shared mine depth on join");
        Read("clock", 12, world.Read);
        for (int i = 0; i < 20; i++) world.TickTree();
        Check(((NetInt)typeof(NetWorldState).GetField("timeOfDay", Flags).GetValue(world.Value)).Value == 610, "clock");
        using var offers = new BinaryWriter(File.Create("data/smith-offers"));
        void CheckTools(string fixture, string first, string second, string replacements)
        {
            var tools = new NetFarmerRoot(new Farmer());
            using (var sink = new BinaryWriter(Stream.Null)) tools.CreateConnectionPacket(sink, 2L);
            tools.MarkClean();
            Read(fixture, 0, r =>
            {
                Check(r.ReadInt64() == 1, "private collection of upgraded tools");
                tools.Read(r);
            });
            for (int i = 0; i < 20; i++) tools.TickTree();
            tools.MarkClean();
            tools.TickTree();
            string[] metals = { "Copper", "Steel", "Gold", "Iridium" };
            var buyer = new Farmer();
            buyer.Items.Add(null);
            for (int i = 0; i < 8; i++)
            {
                var item = (Tool)tools.Value.Items[i];
                var model = (Tool)ItemRegistry.Create("(T)" + metals[i % 4] + (i < 4 ? first : second));
                Check(item.GetType() == model.GetType() && item.QualifiedItemId == model.QualifiedItemId &&
                    item.UpgradeLevel == model.UpgradeLevel && item.Name == model.Name &&
                    item.InitialParentTileIndex == model.InitialParentTileIndex && item.IndexOfMenuItemView == model.IndexOfMenuItemView,
                    "upgraded tool identity " + model.ItemId + " got " + item.ItemId);
                if (item is WateringCan received)
                    Check(received.WaterLeft == 7 && received.waterCanMax == ((WateringCan)model).waterCanMax,
                        "upgraded watering can capacity " + item.ItemId);
                var recipe = Game1.toolData[model.ItemId];
                buyer.Items[0] = ItemRegistry.Create(recipe.ConventionalUpgradeFrom);
                var price = StardewValley.Internal.ShopBuilder.GetToolUpgradeData(recipe, buyer);
                Check(price != null, "missing smith price " + model.ItemId);
                offers.Write(model.UpgradeLevel);
                offers.Write(price.TradeItemId);
                offers.Write(price.TradeItemAmount);
                offers.Write(price.Price);
                tools.Value.Items[i] = model;
            }
            using (var file = new BinaryWriter(File.Create("data/" + replacements))) tools.Write(file);
        }
        CheckTools("upgraded-tools", "Hoe", "WateringCan", "tool-replacements");
        CheckTools("upgraded-axes", "Axe", "Pickaxe", "axe-replacements");
        Console.WriteLine("PASS sixteen client tool grades, held sprites, names and water capacities");
        var player = new NetFarmerRoot(Game1.player);
        using (var sink = new BinaryWriter(Stream.Null)) player.CreateConnectionPacket(sink, 2L);
        player.MarkClean();
        Read("bag", 0, r =>
        {
            Check(r.ReadInt64() == 1, "private bag");
            player.Read(r);
        });
        for (int i = 0; i < 20; i++) player.TickTree();
        Check(player.Value.deepestMineLevel == 1, "owner mine depth on join");
        var can = (WateringCan)player.Value.Items[3];
        Check(can.WaterLeft == 40 && can.WaterLeft == can.waterCanMax && player.Value.Items[0].Stack == 10,
            "new can should match the installed client's capacity");
        can.WaterLeft = 0;
        player.MarkClean();
        player.TickTree();
        can.WaterLeft = can.waterCanMax;
        using (var output = new BinaryWriter(File.Create("data/refill"))) player.Write(output);
        player.MarkClean();
        player.TickTree();
        player.Value.Items[9] = ItemRegistry.Create("(O)378", 2);
        player.Value.Items[11] = ItemRegistry.Create("(O)685", 3);
        using (var output = new BinaryWriter(File.Create("data/retail-items"))) player.Write(output);
        player.MarkClean();
        player.TickTree();
        player.Value.Items[9].Stack = 1;
        player.Value.Items[11] = null;
        using (var output = new BinaryWriter(File.Create("data/retail-sale"))) player.Write(output);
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
        Game1.serverHost = host;
        CheckLocations(player, map);
        Read("world-depth", 12, world.Read);
        Read("owner-depth", 0, r =>
        {
            Check(r.ReadInt64() == 1, "owner depth recipient");
            player.Read(r);
        });
        for (int i = 0; i < 20; i++) { world.TickTree(); player.TickTree(); }
        Check(world.Value.LowestMineLevel == 3 && player.Value.deepestMineLevel == 2, "shared vs owner mine depth");
        Console.WriteLine("PASS original mine depth on join and live world and owner updates");
        player.MarkClean();
        player.TickTree();
        player.Value.Position = new Vector2(4, 6) * 64;
        player.Value.deepestMineLevel = 120;
        using (var output = new BinaryWriter(File.Create("data/predict-depth"))) player.Write(output);
        Console.WriteLine("PASS original Netcode read all frames");
    }

    private static void CheckLocations(NetFarmerRoot player, Farm map)
    {
        Game1.characterData = DataLoader.Characters(Game1.content);
        Game1.NPCGiftTastes = DataLoader.NpcGiftTastes(Game1.content);
        var gifts = File.ReadAllLines("data/suggested-gifts").Select(line => line.Split('/')).ToDictionary(g => g[0]);
        var destinations = new[] { "SamHouse", "HaleyHouse", "Hospital", "ScienceHouse", "AnimalShop",
            "FishShop", "Saloon", "Blacksmith", "CommunityCenter", "Woods", "Mine", "IslandSouth",
            "Desert", "SeedShop" };
        foreach (var id in destinations)
        {
            var root = new NetRoot<GameLocation>();
            Read("scene-" + id, 3, r =>
            {
                Check(r.ReadBoolean(), "activate " + id);
                root.ReadConnectionPacket(r);
            });
            var scene = root.Value;
            var expectedType = Game1.locationData[id].CreateOnLoad.Type ?? typeof(GameLocation).FullName;
            Check(scene.NameOrUniqueName == id && scene.GetType().FullName == expectedType, "client type " + id);
            Check(scene.IsOutdoors == (id is "Desert" or "IslandSouth" or "Woods") && scene.warps.Count > 0,
                "outdoors flag or missing exit " + id);
            if (id == "SeedShop") Check(scene.doesTileHaveProperty(4, 18, "Action", "Buildings") == "Buy General", "seed counter");
            if (id == "FishShop") Check(scene.doesTileHaveProperty(5, 5, "Action", "Buildings") == "Buy Fish", "fish counter");
            if (id == "Blacksmith") Check(scene.doesTileHaveProperty(3, 14, "Action", "Buildings") == "Blacksmith", "smith counter");
            if (id == "Mine") CheckEncounter(root);
            string villager = id switch
            {
                "SamHouse" => "Sam", "HaleyHouse" => "Haley", "Hospital" => "Harvey",
                "ScienceHouse" => "Demetrius", "AnimalShop" => "Shane", "FishShop" => "Willy",
                "Saloon" => "Emily", "Blacksmith" => "Clint", "SeedShop" => "Pierre",
                _ => null
            };
            if (villager != null)
            {
                Check(scene.characters.Count == (id is "AnimalShop" or "ScienceHouse" ? 2 : 1), "resident count " + id);
                foreach (var local in scene.characters)
                {
                    var data = Game1.characterData[local.Name];
                    Check(local.Birthday_Season == data.BirthSeason.ToString().ToLowerInvariant() &&
                        local.Birthday_Day == data.BirthDay, "birthday for " + local.Name);
                    var gift = gifts[local.Name];
                    int taste = local.getGiftTasteForThisItem(ItemRegistry.Create(gift[1]));
                    Check(taste == (gift[2] == "20" ? 0 : 2), "suggested gift for " + local.Name);
                    gifts.Remove(local.Name);
                }
                var npc = scene.characters.Single(n => n.Name == villager);
                var before = npc.Tile;
                CheckConversation(scene, villager, player);
                Read("resident-" + id, 6, r =>
                {
                    Check(!r.ReadBoolean() && r.ReadString() == id, "scheduled location " + id);
                    root.Read(r);
                });
                for (int tick = 0; tick < 30; tick++) root.TickTree();
                Check(scene.characters.Single(n => n.Name == villager) == npc && npc.Tile != before,
                    "resident identity and tile " + id);
                CheckConversation(scene, villager, player, false);
                if (id == "AnimalShop") CheckRanch(root, map, player);
                if (id == "ScienceHouse") CheckCarpenter(root, map, player);
            }
        }
        Check(gifts.Count == 0, "unvisited residents");
        Console.WriteLine("PASS eleven resident birthdays and suggested gifts");
        var names = File.ReadAllLines("data/mine-enemies");
        var routes = File.ReadAllLines("data/mine-routes");
        Check(routes.Length == 120, "expected mine route coverage");
        foreach (var row in routes)
        {
            var fields = row.Split(' ').Select(int.Parse).ToArray();
            int level = fields[0], x = fields[3], y = fields[4];
            string id = "UndergroundMine" + level;
            var root = new NetRoot<GameLocation>();
            Read("scene-" + id, 3, r =>
            {
                Check(r.ReadBoolean(), "activate " + id);
                root.ReadConnectionPacket(r);
            });
            var mine = (StardewValley.Locations.MineShaft)root.Value;
            Check(mine.NameOrUniqueName == id && mine.mineLevel == level && !mine.IsOutdoors &&
                mine.tileBeneathLadder == new Vector2(x, y), "mine arrival " + id);
            Check(mine.Map.GetLayer("Buildings").Tiles[x, y - 1]?.TileIndex == 115 &&
                mine.Map.GetLayer("Buildings").Tiles[x, y] == null, "mine exit ladder " + id);
            var walls = mine.Map.GetLayer("Buildings");
            Check(walls.LayerWidth == fields[1] && walls.LayerHeight == fields[2], "shaft bounds " + id);
            if (fields[9] != 0)
                Check(walls.Tiles[fields[9], fields[10]]?.TileIndex == 112 &&
                    mine.tileBeneathElevator == new Vector2(fields[9], fields[10] + 1), "mine lift " + id);
            bool walkable(int px, int py) => walls.Tiles[px, py] == null && mine.Map.GetLayer("Back").Tiles[px, py] != null;
            Check(walkable(fields[5], fields[6]), "blocked target " + id);
            if (level % 10 == 0)
                Check(mine.characters.Count == 0 && (walls.Tiles[fields[7], fields[8]]?.TileIndex == 173) ==
                    (level != 120), "rest or terminal floor " + id);
            else
            {
                var monster = (StardewValley.Monsters.Monster)mine.characters.Single();
                Check(walkable(fields[7], fields[8]) && monster.Health == fields[11] &&
                    monster.MaxHealth == fields[11] && monster.Name == names[level - 1] &&
                    monster.Tile == new Vector2(fields[5], fields[6]), "target or ladder " + id);
            }
            if (level != 1) continue;
            Check(mine.Map.GetLayer("Buildings").Tiles[11, 6] == null, "premature ladder");
            Read("open-ladder", 6, r =>
            {
                Check(!r.ReadBoolean() && r.ReadString() == id, "mine ladder destination");
                root.Read(r);
            });
            for (int i = 0; i < 30; ++i) root.TickTree();
            Check(mine.Map.GetLayer("Buildings").Tiles[11, 6]?.TileIndex == 173, "active ladder");
            var resumed = new NetRoot<GameLocation>();
            Read("open-shaft", 3, r =>
            {
                Check(r.ReadBoolean(), "activate open mine");
                resumed.ReadConnectionPacket(r);
            });
            Check(resumed.Value.Map.GetLayer("Buildings").Tiles[11, 6]?.TileIndex == 173, "ladder after reload");
            Console.WriteLine("PASS original mine descent ladder in active and fresh scenes");
        }
        Console.WriteLine("PASS 120 original mine shaft roots, arrivals, encounters, lifts, ladders and terminal floor");
        Console.WriteLine("PASS 14 destination frames with client types, scene flags and exits");
    }

    private static void CheckEncounter(NetRoot<GameLocation> root)
    {
        var monster = (StardewValley.Monsters.Monster)root.Value.characters.Single();
        Check(monster.Health == 2 && monster.MaxHealth == 2 && monster.DamageToFarmer == 0, "training target");
        void Apply(string name)
        {
            Read(name, 6, r =>
            {
                Check(!r.ReadBoolean() && r.ReadString() == "Mine", "encounter map");
                root.Read(r);
            });
            for (int tick = 0; tick < 30; tick++) root.TickTree();
        }
        Apply("mine-hit");
        Check(monster.Health == 1, "first hit");
        Apply("mine-defeat");
        Check(root.Value.characters.Count == 0, "defeated target");
        Console.WriteLine("PASS client mine damage and elimination");
    }

    private static void CheckCarpenter(NetRoot<GameLocation> root, Farm farm, NetFarmerRoot player)
    {
        var shop = root.Value;
        var robin = shop.characters.Single(c => c.Name == "Robin");
        var resident = shop.characters.Single(c => c.Name == "Demetrius");
        CheckConversation(shop, robin.Name, player, false);
        PrepareCounter(farm);
        Game1.dayOfMonth = 3;
        Game1.player.Position = new Vector2(8, 20.25f) * 64;
        Game1.player.FacingDirection = 0;
        foreach (int hour in new[] { 900, 1700 })
        {
            Game1.timeOfDay = hour;
            Read("carpenter-" + hour, 6, r =>
            {
                Check(!r.ReadBoolean() && r.ReadString() == "ScienceHouse", "carpenter root");
                root.Read(r);
            });
            for (int i = 0; i < 30; i++) root.TickTree();
            Check(shop.characters.Count == 2 && shop.characters.Contains(robin) && shop.characters.Contains(resident) &&
                resident.Tile == new Vector2(5, 21), "carpenter update disturbed another resident");
            bool opened = shop.checkAction(new xTile.Dimensions.Location(8, 19), Game1.viewport, Game1.player);
            if (hour == 1700)
            {
                Check(!opened && robin.Tile == new Vector2(12, 21), "carpenter open after closing");
                continue;
            }
            Check(opened && robin.Tile == new Vector2(8, 18) && shop.lastQuestionKey == "carpenter",
                "carpenter closed at 09:00");
            var box = (StardewValley.Menus.DialogueBox)Game1.activeClickableMenu;
            var supplies = box.responses.Single(r => r.responseKey == "Shop");
            Game1.activeClickableMenu = null;
            Check(shop.answerDialogue(supplies) && Game1.activeClickableMenu is StardewValley.Menus.ShopMenu menu &&
                menu.ShopId == "Carpenter" && menu.itemPriceAndStock.Any(s => s.Key.QualifiedItemId == "(O)388" &&
                    s.Value.Price == 10) && menu.itemPriceAndStock.Any(s => s.Key.QualifiedItemId == "(O)390" &&
                    s.Value.Price == 20), "native wood and stone offers");
            Game1.activeClickableMenu = null;
            Game1.dialogueUp = false;
            Game1.player.CanMove = true;
        }
        Console.WriteLine("PASS Robin dialogue, opening, material prices, closing and Demetrius identity");
    }

    private static void CheckRanch(NetRoot<GameLocation> root, Farm farm, NetFarmerRoot player)
    {
        var shop = root.Value;
        var keeper = shop.characters.Single(c => c.Name == "Marnie");
        var shane = shop.characters.Single(c => c.Name == "Shane");
        CheckConversation(shop, keeper.Name, player, false);
        PrepareCounter(farm);
        Game1.dayOfMonth = 3;
        var tile = new xTile.Dimensions.Location(12, 15);
        Game1.player.Position = new Vector2(12, 16.25f) * 64;
        Game1.player.FacingDirection = 0;
        foreach (int hour in new[] { 900, 1600 })
        {
            Game1.timeOfDay = hour;
            Read("ranch-" + hour, 6, r =>
            {
                Check(!r.ReadBoolean() && r.ReadString() == "AnimalShop", "ranch root");
                root.Read(r);
            });
            for (int i = 0; i < 30; i++) root.TickTree();
            Check(shop.characters.Count == 2 && shop.characters.Contains(keeper) && shop.characters.Contains(shane) &&
                shane.Tile == new Vector2(12, 17), "rancher update disturbed another resident");
            bool opened = shop.checkAction(tile, Game1.viewport, Game1.player);
            if (hour == 1600)
            {
                Check(!opened && keeper.Tile == new Vector2(16, 17), "ranch open after closing");
                continue;
            }
            Check(opened && keeper.Tile == new Vector2(12, 14) && shop.lastQuestionKey == "Marnie",
                "ranch counter closed at 09:00");
            var box = (StardewValley.Menus.DialogueBox)Game1.activeClickableMenu;
            var supplies = box.responses.Single(r => r.responseKey == "Supplies");
            Game1.activeClickableMenu = null;
            Check(shop.answerDialogue(supplies) && Game1.activeClickableMenu is StardewValley.Menus.ShopMenu menu &&
                menu.ShopId == "AnimalShop" && menu.itemPriceAndStock.Any(s => s.Key is Item item &&
                    item.QualifiedItemId == "(O)178" && s.Value.Price == 50 && s.Value.Stock >= 10), "native hay offer");
            Game1.activeClickableMenu = null;
            Game1.dialogueUp = false;
            Game1.player.CanMove = true;
        }
        Console.WriteLine("PASS two ranch residents, native hay shelf and scheduled closing");
    }

    private static void CheckConversation(GameLocation scene, string name, NetFarmerRoot player, bool first = true)
    {
        var villager = scene.characters.Single(npc => npc.Name == name);
        Check(scene.warps.All(w => w.X != villager.Tile.X || w.Y != villager.Tile.Y), "NPC on exit " + name);
        Check(scene.Map.GetLayer("Buildings").Tiles[(int)villager.Tile.X + 1, (int)villager.Tile.Y] == null,
            "blocked conversation tile " + name);
        Game1.locations.Add(scene);
        Game1.currentLocation = scene;
        Game1.player.currentLocation = scene;
        Game1.player.Position = villager.Position + new Vector2(64, 16);
        Game1.player.FacingDirection = 3;
        Game1.dayOfMonth = 1;
        Game1.year = 1;
        Game1.timeOfDay = 1000;
        Game1.NPCGiftTastes = DataLoader.NpcGiftTastes(Game1.content);
        player.MarkClean();
        player.TickTree();
        Check(villager.checkAction(Game1.player, scene) && Game1.currentSpeaker == villager &&
            Game1.activeClickableMenu is StardewValley.Menus.DialogueBox, "dialogue with " + name);
        // No game loop closes this test menu or unfreezes the player between locations.
        Game1.activeClickableMenu = null;
        Game1.player.CanMove = true;
        Game1.currentSpeaker = null;
        Game1.dialogueUp = false;
        if (first && scene.Name == "SeedShop")
        {
            using (var output = new BinaryWriter(File.Create("data/npc-talk"))) player.Write(output);
            int originalSlot = Game1.player.CurrentToolIndex;
            Game1.player.CurrentToolIndex = 0;
            player.MarkClean();
            player.TickTree();
            int before = Game1.player.ActiveObject.Stack;
            Check(villager.checkAction(Game1.player, scene) && Game1.player.ActiveObject.Stack == before - 1 &&
                Game1.player.friendshipData[name].GiftsToday == 1, "client gift to resident");
            using (var output = new BinaryWriter(File.Create("data/npc-gift"))) player.Write(output);
            Game1.player.CurrentToolIndex = originalSlot;
            Game1.activeClickableMenu = null;
            Game1.player.CanMove = true;
            Game1.currentSpeaker = null;
            Game1.dialogueUp = false;
            Console.WriteLine("PASS client gift and dialogue through NPC.checkAction");
        }
        Console.WriteLine("PASS client NPC conversation " + scene.Name + " " + name);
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
                if (args.Length == 4 && args[1] is "lan-p1" or "lan-coop" or "lan-well")
                {
                    var address = System.Net.IPAddress.Parse(args[3]);
                    var bytes = address.GetAddressBytes();
                    if (bytes.Length != 4 || !(bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
                        bytes[0] == 192 && bytes[1] == 168))
                        throw new ArgumentException("Expected a private LAN test address");
                    Console.WriteLine("READY network client");
                    if (args[1] == "lan-p1") Pair.RunP1(int.Parse(args[0]), args[2], address);
                    else
                    {
                        string step = args[2];
                        if (args[1] == "lan-coop" && step.StartsWith("well-") ||
                            args[1] == "lan-well" && step.StartsWith("coop-") && step != "coop-store")
                            throw new ArgumentException("Step belongs to a different farm route");
                        Pair.RunFarmStep(int.Parse(args[0]), step, address);
                    }
                    return 0;
                }
                if (args.Length == 2 && args[1] == "restored-roster")
                {
                    // Restored farms can introduce occupied barns during the first map read.
                    Game1.farmAnimalData ??= DataLoader.FarmAnimals(Game1.content);
                    using var plan = System.Text.Json.JsonDocument.Parse(Environment.GetEnvironmentVariable("RESTORED_ROSTER"));
                    var root = plan.RootElement;
                    var roles = root.GetProperty("roles");
                    Console.WriteLine("READY network client");
                    Pair.RunRoster(int.Parse(args[0]), root.GetProperty("day").GetInt32() - 1, true,
                        roles.GetArrayLength(), System.Net.IPAddress.Loopback, true,
                        root.GetProperty("clock").GetInt32(), root);
                    return 0;
                }
                if (args.Length == 3 && args[1] is "capacity" or "capacity-resume")
                {
                    var address = System.Net.IPAddress.Parse(Environment.GetEnvironmentVariable("TEST_SERVER"));
                    int count = int.Parse(Environment.GetEnvironmentVariable("CAPACITY"));
                    int nights = int.Parse(args[2]);
                    if (nights is < 1 or > 112) throw new ArgumentOutOfRangeException(nameof(nights));
                    Console.WriteLine("READY network client");
                    int clock = int.Parse(Environment.GetEnvironmentVariable("ENTRY_CLOCK") ?? "600");
                    Pair.RunRoster(int.Parse(args[0]), nights, args[1] == "capacity-resume", count, address, true, clock);
                    return 0;
                }
                if (args.Length > 3 || args.Length == 3 && args[1] is not ("four" or "four-resume" or "lan-four" or "income" or "income-start" or "capital" or "capital-start" or "market" or "parts"))
                    throw new ArgumentException("Expected a port, case and optional night count");
                if (args.Length == 2 && args[1] == "lan-four") throw new ArgumentException("Expected a LAN address");
                int days = args.Length == 3 && args[1] != "lan-four" ? int.Parse(args[2]) : 1;
                if (days is < 1 or > 1120) throw new ArgumentOutOfRangeException(nameof(days));
                int port = int.Parse(args[0]);
                Console.WriteLine("READY network client");
                switch (args.Length == 1 ? "pair" : args[1])
                {
                    case "forage": Pair.Forage(port); break;
                    case "woods": Pair.Woods(port, false); break;
                    case "woods-resume": Pair.Woods(port, true); break;
                    case "spring": Pair.Spring(port, false); break;
                    // Apply the same day and balance checks on a local well rehearsal.
                    case "well-build":
                    case "well-ready":
                    case "well-confirm":
                        Pair.RunFarmStep(port, args[1], null);
                        break;
                    case "spring-rest":
                    case "spring-rain":
                    case "spring-scroll":
                    case "spring-donate":
                    case "spring-confirm":
                    case "spring-wizard":
                    case "summer":
                    case "fall":
                    case "winter":
                    case "winter-confirm":
                    case "vault-first":
                    case "vault-confirm":
                    case "vault-last":
                    case "bus-repair":
                    case "bus-trip":
                    case "bus-confirm":
                    case "spring-sow":
                    case "spring-harvest":
                    case "pantry-confirm":
                    case "summer-funds":
                    case "summer-shop":
                    case "summer-crops":
                    case "summer-harvest":
                    case "fall-funds":
                    case "fall-shop":
                    case "fall-crops":
                    case "fall-harvest":
                    case "gold-funds":
                    case "gold-shop":
                    case "gold-crops":
                    case "gold-harvest":
                    case "crops-confirm":
                    case "desert-funds":
                    case "desert-harvest":
                    case "construction":
                    case "timber-confirm":
                    case "construction-confirm":
                    case "finish-crafts":
                    case "crafts-confirm":
                    case "coop-store":
                    case "coop-build":
                    case "coop-ready":
                    case "coop-stock":
                    case "coop-care":
                    case "coop-confirm":
                    case "ranch-funds":
                    case "ranch-shop":
                    case "ranch-confirm":
                    case "rod-funds":
                    case "rod-shop":
                    case "rod-confirm":
                    case "rod-catch":
                    case "catch-confirm":
                    case "catch-stack":
                    case "stack-confirm":
                    case "lake-funds":
                    case "lake-shop":
                    case "lake-spring":
                    case "lake-partial":
                    case "lake-summer":
                    case "lake-confirm":
                    case "cart-funds":
                    case "cart-buy":
                    case "cart-confirm":
                    case "cart-reset":
                    case "mine-start":
                    case "mine-confirm":
                    case "mine-refresh":
                    case "mine-return":
                    case "mine-offer":
                    case "wheat-shop":
                    case "grow-wheat":
                    case "hay-shop":
                    case "market":
                    case "center-confirm":
                    case "dock-pair":
                    case "sail-pair":
                    case "dock-repair":
                    case "ferry-open":
                    case "embark":
                    case "ferry-confirm":
                    case "parts-confirm":
                    case "parts":
                    case "race-start":
                    case "race-confirm":
                    case "race-refresh":
                    case "race-return":
                    case "spring-market":
                    case "income-start":
                    case "income":
                    case "capital-start":
                    case "capital":
                    case "capital-confirm":
                    case "spring-intro": Pair.ForageJourney(port, args[1], days); break;
                    case "spring-resume": Pair.Spring(port, true); break;
                    case "outdoors": Pair.Outdoors(port, false); break;
                    case "outdoors-resume": Pair.Outdoors(port, true); break;
                    case "rows": Pair.Rows(port); break;
                    case "rebase": Pair.Rebase(port); break;
                    case "npc-day": Pair.Residents(port, false); break;
                    case "npc-resume": Pair.Residents(port, true); break;
                    case "pair": Pair.Test(port); break;
                    case "resume": Pair.Resume(port); break;
                    case "separate": Pair.Separate(port); break;
                    case "power-copper": Pair.PowerTools(port, 1); break;
                    case "power-steel": Pair.PowerTools(port, 2); break;
                    case "power-gold": Pair.PowerTools(port, 3); break;
                    case "power-iridium": Pair.PowerTools(port, 4); break;
                    case "smith-axes": Pair.Smith(port, false, true, axes: true); break;
                    case "smith-axes-resume": Pair.Smith(port, true, true, axes: true); break;
                    case "smith-menu": Pair.Smith(port, false, true); break;
                    case "smith-separate": Pair.Smith(port, false, true, true); break;
                    case "smith-menu-resume": Pair.Smith(port, true, true); break;
                    case "smith": Pair.Smith(port, false); break;
                    case "smith-resume": Pair.Smith(port, true); break;
                    case "parcels": Pair.Parcels(port, false); break;
                    case "mailbox": Pair.Parcels(port, false, true); break;
                    case "mailbox-full": Pair.Parcels(port, false, true, true); break;
                    case "mailbox-full-resume": Pair.Parcels(port, true, true, true); break;
                    case "mailbox-resume": Pair.Parcels(port, true, true); break;
                    case "parcels-resume": Pair.Parcels(port, true); break;
                    case "tasks": Pair.Tasks(port, false); break;
                    case "journal": Pair.JournalCapacity(port, false); break;
                    case "journal-resume": Pair.JournalCapacity(port, true); break;
                    case "tasks-resume": Pair.Tasks(port, true); break;
                    case "resident": Pair.Resident(port, false); break;
                    case "resident-resume": Pair.Resident(port, true); break;
                    case "birthday": Pair.Resident(port, false, true); break;
                    case "birthday-resume": Pair.Resident(port, true, true); break;
                    case "gift": Pair.Gift(port); break;
                    case "lan-four": Pair.Four(port, 1, false, System.Net.IPAddress.Parse(args[2])); break;
                    case "four": Pair.Four(port, days, false); break;
                    case "four-resume": Pair.Four(port, days, true); break;
                    case "storage": Pair.Storage(port); break;
                    case "legacy": Pair.Storage(port, legacy: true); break;
                    case "sign": Pair.Signs(port, false); break;
                    case "sign-resume": Pair.Signs(port, true); break;
                    case "cabin": Pair.Cabin(port); break;
                    case "craft": Pair.Craft(port); break;
                    case "barriers": Pair.Barriers(port); break;
                    case "craft-resume": Pair.CraftResume(port); break;
                    default: Pair.RunP1(port, args[1], System.Net.IPAddress.Loopback); break;
                }
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
