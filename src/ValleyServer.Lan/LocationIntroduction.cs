using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // Only known 1.6.15 client assets can be addressed. Never turn a user location ID into a path.
    public static IEnumerable<byte[]> IntroduceLocations(EntryMapSnapshot snapshot, int mineHealth = 0)
    {
        foreach (var location in snapshot.Locations.OrderByDescending(l => l.Id == "Farm"))
        {
            if (location.InstanceId != null || location.BuildingId != null || location.Id == "Cabin" ||
                !ClientMap.Supported.ContainsKey(location.Id)) continue;
            yield return Frame(3, w => WriteLocation(w, location, snapshot, mineHealth, preload: true));
        }
    }

    public static byte[] RefreshFarm(EntryMapSnapshot snapshot, uint hostTick = 0) =>
        RefreshLocation(snapshot, "Farm", hostTick);

    internal static byte[] RefreshLocation(EntryMapSnapshot snapshot, string id, uint hostTick, int mineHealth = 0) =>
        Frame(3, w => WriteLocation(w, snapshot.Locations.Single(l => l.Id == id), snapshot, mineHealth, hostTick));

    private static void WriteLocation(BinaryWriter w, LocationDefinition location, EntryMapSnapshot snapshot,
        int mineHealth, uint hostTick = 0, bool preload = false)
    {
        w.Write(false); // Preload or replace the root without requesting a warp.
        RootHeader(w, hostTick);
        WriteScene(w, location, snapshot, mineHealth, preload);
    }

    private static void WriteScene(BinaryWriter w, LocationDefinition location, EntryMapSnapshot snapshot,
        int mineHealth = 0, bool preload = false, BuildingState? ranch = null)
    {
        bool farm = location.Id == "Farm";
        bool cabin = location.Id == "Cabin";
        ClientMap map;
        if (ranch != null && ranch.RoomId == location.Id && ranch.Id == location.BuildingId && ranch.IsRanch)
            map = new(location.Id, location.Width, location.Height, "StardewValley.AnimalHouse",
                WeatherRegion.Farm, NetSchema.AnimalHouse, Ranch.Interior(ranch.Kind, ranch.Level), Indoors: true);
        else if (location.InstanceId != null || location.BuildingId != null ||
            !ClientMap.Supported.TryGetValue(location.Id, out map!)) throw new InvalidDataException("Unknown client map");
        bool Fits(Position pos) => location.Contains(pos) && map.Contains(pos)
            && pos.X == Math.Truncate(pos.X) && pos.Y == Math.Truncate(pos.Y);
        // The 1.6.15 CommunityCenter constructor consults the host's event
        // history. Rejoin packets arrive before the host, so preload the same
        // interior and exits as a plain location. Active warps use the full type.
        bool centerPreload = preload && location.Id == "CommunityCenter";
        Reference(w, centerPreload ? "StardewValley.GameLocation" : map.Type);
        Text(w, @"Maps\" + (map.Asset ?? map.Id));
        if (cabin || ranch != null) Text(w, location.Id);
        else w.Write(false);
        Text(w, ranch == null ? location.Id : map.Asset!);
        w.Write(0f); // light level
        w.Write(0); // shared lights
        w.Write(farm);
        w.Write(!map.Indoors); // outdoors
        w.Write(cabin || ranch != null); // structure
        Zeros(w, 4); // weather, lighting and outdoor overrides
        if (ranch != null)
            WriteExits(w, [new((int)Ranch.Landing(ranch.Kind).X, location.Height, "Farm",
                (int)ranch.Entrance.X, (int)ranch.Entrance.Y)]);
        else WriteExits(w, Travel.From(location.Id, snapshot));
        w.Write(0); w.Write(0); // doors, interior doors
        w.Write(0x54545454);
        var chests = snapshot.Chests.Where(c => c.LocationId == location.Id && Fits(c.Position)).ToArray();
        var objects = snapshot.Objects.Where(o => o.LocationId == location.Id && Fits(o.Position) && VisibleObject(o)).ToArray();
        var forage = snapshot.Forage.Where(f => f.Node.LocationId == location.Id && Fits(f.Node.Position) &&
            VisibleForage(f)).ToArray();
        var tappers = snapshot.Trees.Where(t => t.LocationId == location.Id && t.Tap != null && Fits(t.Position))
            .Select(t => TapperView.At(t, snapshot.State.Calendar.DayId)).ToArray();
        AnimalState[] herd = ranch == null ? [] : snapshot.Herd.Where(a => a.HomeId == ranch.Id).ToArray();
        var roomItems = herd.SelectMany(RanchItem.For).ToArray();
        var machine = ranch == null ? null : RanchItem.Machine(ranch);
        w.Write(chests.Length + objects.Length + forage.Length + tappers.Length + roomItems.Length + (machine == null ? 0 : 1));
        if (machine != null)
        {
            w.Write((float)machine.Tile.X); w.Write((float)machine.Tile.Y);
            w.Write((byte)0);
            WriteRoomItem(w, machine, machine.Egg?.MinutesLeft(snapshot.State.Calendar) ?? 0);
        }
        foreach (var item in roomItems)
        {
            w.Write((float)item.Tile.X); w.Write((float)item.Tile.Y);
            w.Write((byte)0);
            WriteRanchItem(w, item.Item, item.Tile);
        }
        foreach (var tap in tappers)
        {
            w.Write((float)tap.Tile.X); w.Write((float)tap.Tile.Y);
            w.Write((byte)0);
            WriteTapper(w, tap);
        }
        foreach (var chest in chests)
        {
            w.Write((float)chest.Position.X); w.Write((float)chest.Position.Y);
            w.Write((byte)0);
            WriteChest(w, chest);
        }
        foreach (var item in objects)
        {
            w.Write((float)item.Position.X); w.Write((float)item.Position.Y);
            w.Write((byte)0);
            WriteObjectAt(w, item);
        }
        foreach (var pile in forage)
        {
            w.Write((float)pile.Node.Position.X); w.Write((float)pile.Node.Position.Y);
            w.Write((byte)0);
            WriteForage(w, pile);
        }
        Zeros(w, 2 * 4); // projectiles, large terrain features
        var tiles = snapshot.Soil.Where(t => t.LocationId == location.Id && Fits(t.Position)).ToArray();
        var trees = snapshot.Trees.Where(t => t.LocationId == location.Id && Fits(t.Position)).ToArray();
        w.Write(tiles.Length + trees.Length + (farm ? snapshot.Grass.Length : 0));
        if (farm)
            foreach (var patch in snapshot.Grass)
            {
                w.Write((float)patch.Position.X); w.Write((float)patch.Position.Y); w.Write((byte)0);
                WriteGrass(w, patch);
            }
        foreach (var tile in tiles) WriteSoil(w, tile);
        foreach (var tree in trees)
        {
            w.Write((float)tree.Position.X); w.Write((float)tree.Position.Y); w.Write((byte)0);
            WriteTree(w, tree, snapshot.State.Calendar.DayId);
        }
        WriteSceneNpcs(w, location.Id, snapshot.State.Calendar, snapshot.State.Conditions,
            location.Id == "Mine" ? mineHealth : snapshot.State.MineTargetHealth ?? 0,
            snapshot.State.Restoration.BusReady, snapshot.State.MineTargetPosition);
        WriteDrops(w, snapshot, location.Id);
        Zeros(w, 8); // audio and lights
        Zeros(w, 8 + 1 + 8); // splash point, frenzy species, ore pan point
        w.Write(location.Id == "Greenhouse");
        w.Write(0); Text(w, ""); w.Write(false); // jukebox
        w.Write(0); // clumps
        w.Write(true); // Register preloaded scenes while the client waits for world state.
        if (cabin) WriteBeds(w, snapshot);
        else w.Write(0);
        Zeros(w, 12); // mutex queue
        if (ranch != null) Text(w, "Farm"); else w.Write(false);
        if (farm)
        {
            var home = snapshot.Locations.FirstOrDefault(l => l.Id == "Cabin" && l.InstanceId == null);
            var bin = location.ShippingBin is { } site && Fits(site) && Fits(site with { X = site.X + 1 })
                ? location.ShippingBin : null;
            bool greenhouse = FarmScene.HasGreenhouse(snapshot);
            w.Write((home == null ? 0 : 1) + (bin.HasValue ? 1 : 0) + (greenhouse ? 1 : 0) + snapshot.Ranches.Length);
            if (home != null) WriteBuilding(w, snapshot, home, new(FarmScene.CabinX, FarmScene.CabinY));
            if (bin is { } tile) WriteBuilding(w, snapshot, null, tile);
            if (greenhouse) WriteBuilding(w, snapshot, null, new(FarmScene.GlassX, FarmScene.GlassY), greenhouse: true);
            foreach (var house in snapshot.Ranches)
            {
                w.Write(house.Id.ToByteArray()); w.Write((byte)0);
                WriteRanch(w, snapshot, house);
            }
        }
        else w.Write(0);
        // Keep the resident list and egg/trough objects in the room. An
        // outdoor animal only occupies the farm's dictionary.
        var visible = farm ? snapshot.Herd.Where(a => snapshot.Pasture.ContainsKey(a.Id))
            : herd.Where(a => !snapshot.Pasture.ContainsKey(a.Id));
        WriteHerd(w, visible.ToArray(), snapshot.Pasture);
        w.Write(0); // silo
        ObjectList(w, "StardewValley.MapSeat");
        w.Write(0); // mod data
        if (farm)
        {
            if (location.ShippingBin.HasValue && snapshot.State.WalletMode == WalletMode.Shared)
                WriteShipping(w, snapshot.Shipping, default);
            else Inventory(w);
            w.Write(0); // evaluation
            w.Write(FarmScene.HasGreenhouse(snapshot) && snapshot.State.Restoration.RestoredRooms.Contains(0));
            Zeros(w, 2); // greenhouse moved, cave ready
        }
        else if (cabin)
        {
            Zeros(w, 8); // wallpaper and floor overrides
            StringList(w); StringList(w);
            WriteChest(w, null); // empty farmhouse fridge
            w.Write(1); w.Write(-1); // crib, displayed upgrade
            // Each viewer lives in this shared cabin. Vanilla checks this
            // reference before opening the current farmer's mailbox. Leave
            // the building owner and the shared room's lock unchanged.
            w.Write(true); w.Write(snapshot.State.PlayerId); w.Write(-1L);
        }
        else if (ranch != null)
        {
            w.Write(ranch.Capacity);
            WriteResidents(w, herd, ranch.Capacity, false);
        }
        else if (MineSite.At(location.Id) is { } site)
            WriteMineShaft(w, site, snapshot.State.MineTargetHealth is 0 && site.HasNext);
        else switch (location.Id)
        {
            case "SeedShop":
            case "FishShop":
                ObjectList(w, "StardewValley.Item"); // current resale stock
                ObjectList(w, "StardewValley.Item"); // next-day resale stock
                break;
            case "CommunityCenter" when !centerPreload:
                w.Write(false); // warehouse
                w.Write(6);
                for (int room = 0; room < 6; room++) w.Write(snapshot.State.Restoration.RoomComplete(room));
                Zeros(w, 8); // plaque and note event
                WriteChest(w, null); // unclaimed rewards
                w.Write(false);
                for (int i = 0; i < 7; i++) w.Write(-1L); // bundle locks
                break;
            case "Woods": Zeros(w, 6); break; // statue state and event
            case "IslandSouth":
                ObjectList(w, "StardewValley.BellsAndWhistles.ParrotUpgradePerch");
                EmptyList(w, "Microsoft.Xna.Framework.Point", "Netcode.NetPoint", 8);
                Zeros(w, 2 + 3); // no gem bird, resort and turtle flags
                w.Write(true); w.Write(0); // opening schedule and turtle event
                break;
            case "Town": w.Write(0); break;
            case "Forest":
                ObjectList(w, "StardewValley.FarmAnimal");
                EmptyList(w, "Microsoft.Xna.Framework.Rectangle", "Netcode.NetRectangle", 16);
                w.Write(TravelingCart.Visits(snapshot.State.Calendar.DayId));
                w.Write(false);
                w.Write(-1L);
                break;
            case "Beach": w.Write(false); w.Write(-1L); break;
            case "Railroad": Zeros(w, 8); break;
            case "Mountain": Zeros(w, 3); break;
        }
    }

    private static void WriteExits(BinaryWriter w, TravelLink[] exits)
    {
        const string warp = "StardewValley.Warp";
        int capacity = Math.Max(10, exits.Length);
        w.Write(exits.Length);
        Reference(w, "Netcode.NetArray`2");
        w.Write(warp); w.Write("Netcode.NetRef`1"); w.Write(warp);
        w.Write(capacity);
        foreach (var exit in exits)
        {
            Reference(w, warp);
            w.Write(exit.X); w.Write(exit.Y); w.Write(exit.ToX); w.Write(exit.ToY);
            Text(w, exit.Destination);
            w.Write(false); w.Write(false);
        }
        Zeros(w, 2 * (capacity - exits.Length));
    }

    private static void WriteSoil(BinaryWriter w, SoilTile tile)
    {
        w.Write((float)tile.Position.X);
        w.Write((float)tile.Position.Y);
        w.Write((byte)0); // dictionary entry version
        WriteDirt(w, tile);
    }

    private static void WriteDirt(BinaryWriter w, SoilTile tile)
    {
        Reference(w, "StardewValley.TerrainFeatures.HoeDirt");
        w.Write(0); // mod data
        WriteCrop(w, tile.Crop, default);
        w.Write(tile.IsWet ? 1 : 0);
        WriteFertilizer(w, tile.Fertilizer);
        w.Write(-1L);
    }
}
