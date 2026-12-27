using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Interior objects live inside Farm.buildings[id].indoors. Only the outer root
// owns a clock. The nested references must point to the advertised building.
internal readonly record struct FarmScene(Guid? CabinId = null)
{
    public const int GlassX = 27, GlassY = 10, GlassWidth = 7, GlassHeight = 6;
    public static bool HasGreenhouse(EntryMapSnapshot snapshot) =>
        snapshot.StaticLocations.Any(l => l.Id == "Greenhouse");
    public const int CabinX = 40, CabinY = 20, CabinWidth = 5, CabinHeight = 3;
    public const int DoorX = 2, DoorY = CabinHeight - 1;
    public const int LandingX = 3, LandingY = 11;
    public static readonly Position Entrance = new(CabinX + DoorX, CabinY + CabinHeight);
    public static readonly Position Landing = new(LandingX, LandingY);

    // Reserve exactly the fixtures projected into the client's Farm root. The
    // standalone world's occupancy index cannot see this synthetic building.
    public static IEnumerable<(string Location, Position Tile)> Reserved(EntryMapSnapshot snapshot)
    {
        var farm = snapshot.Locations.FirstOrDefault(l => l.Id == "Farm");
        if (farm?.WaterSource is { } water) yield return ("Farm", water);
        if (farm?.ShippingBin is { } bin)
        {
            yield return ("Farm", bin);
            yield return ("Farm", bin with { X = bin.X + 1 });
        }
        bool cabin = snapshot.Locations.Any(l => l.Id == "Cabin" && l.InstanceId == null);
        foreach (var point in FixedFarmTiles(HasGreenhouse(snapshot), cabin)) yield return ("Farm", point);
        if (!cabin) yield break;
        yield return ("Cabin", Landing);
        foreach (var tile in AisleTiles(snapshot.Members.Length)) yield return ("Cabin", tile);
        foreach (var bed in LobbyProtocol.VisibleBeds(snapshot))
            foreach (var tile in BedTiles(bed)) yield return ("Cabin", tile);
    }

    public static IEnumerable<Position> FixedFarmTiles(bool greenhouse, bool cabin)
    {
        if (greenhouse)
            for (int x = GlassX; x < GlassX + GlassWidth; x++)
                for (int y = GlassY; y < GlassY + GlassHeight; y++)
                    yield return new(x, y);
        if (!cabin) yield break;
        for (int x = CabinX; x < CabinX + CabinWidth; x++)
            for (int y = CabinY; y < CabinY + CabinHeight; y++)
                yield return new(x, y);
        yield return Entrance;
    }

    // Keep placeable objects out of the path from the door to every bed.
    internal static IEnumerable<Position> AisleTiles(int count)
    {
        if (count <= 4) yield break;
        for (int y = 5; y < LandingY; y++) yield return new(3, y);
        for (int x = 4; x < 8; x++) yield return new(x, 7);
        for (int y = 5; y <= 9; y++) yield return new(8, y);
    }

    // 1.6.15 leaves the farmer on the right half when the west side
    // touches the wall or another bed. Only used if no landing delta arrived.
    internal static Position WakePosition(WorldSnapshot world, Position bed)
    {
        var west = new Position(bed.X - 2, bed.Y);
        bool blocked = west.X < 1 ||
            world.Players.Any(p => p.HomeLocationId == "Cabin" && p.BedPosition is { } b && BedTiles(b).Contains(west)) ||
            world.Entities!.Chests.Any(c => c.LocationId == "Cabin" && c.Position == west) ||
            world.Entities.Objects.Any(o => o.LocationId == "Cabin" && o.Position == west);
        return new(blocked ? bed.X : bed.X - 1, bed.Y + 0.5);
    }

    internal static IEnumerable<Position> BedTiles(Position bed)
    {
        for (int dx = -1; dx <= 0; dx++)
            for (int dy = -1; dy <= 1; dy++)
                yield return new(bed.X + dx, bed.Y + dy);
    }

    public string Location => CabinId.HasValue ? "Cabin" : "Farm";

    public static Guid BuildingId(Guid world, bool cabin) => BuildingId(world, cabin ? "shared-cabin" : "shipping-bin");

    internal static Guid BuildingId(Guid world, string key)
    {
        return new Guid(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{world:N}/{key}")).AsSpan(0, 16));
    }

    public bool Read(ReadOnlySpan<byte> frame, long player, out NetReader reader, out NetMask fields, out NetVersion clock)
    {
        reader = NetReader.Frame(frame, 6, player, out _);
        fields = default;
        clock = default;
        if (reader.Boolean() || !reader.Match("Farm"u8)) return false;
        fields = reader.Root(NetSchema.Farm, out clock);
        if (CabinId is not Guid expected) return reader.Valid;
        if (!fields.Has(39) || !fields.Only(39) || !NetDictionary.Single(ref reader, out var operation) ||
            operation != NetEdit.Update || reader.Take(16) is not { Length: 16 } key || new Guid(key) != expected ||
            reader.Version() != default) return false;
        var entry = reader.Block();
        if (!reader.End || entry.Boolean()) return false;
        var building = entry.Block();
        var changed = building.Fields(NetSchema.Building);
        if (!entry.End || !changed.Has(1) || !changed.Only(1) || building.Boolean()) return false;
        reader = building.Block();
        fields = reader.Fields(NetSchema.Cabin);
        return building.End && reader.Valid;
    }

    public void Write(BinaryWriter w, NetVersion clock, Action<BinaryWriter, int> body)
    {
        var id = CabinId;
        w.Write(false);
        w.Write("Farm");
        w.Root(clock, root =>
        {
            if (id is not Guid key)
            {
                body(root, NetSchema.Farm);
                return;
            }
            root.Fields(NetSchema.Farm, 39);
            root.Edit(NetEdit.Update, default, k => k.Write(key.ToByteArray()), entry =>
            {
                entry.Write(false);
                entry.Block(building =>
                {
                    building.Fields(NetSchema.Building, 1);
                    building.Write(false);
                    building.Block(inside => body(inside, NetSchema.Cabin));
                });
            });
        });
    }
}
