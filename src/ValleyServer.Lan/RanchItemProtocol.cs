using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Views of the herd and its fixed equipment, never transferable world objects.
internal sealed record RanchItem(Guid Home, Guid Animal, Position Tile, ItemStack Item, IncubatingEgg? Egg = null)
{
    public static readonly ItemStack Hay = new("cc-178", 1);
    private static readonly ItemStack Incubator = new("coop-incubator", 1);
    public bool IsMachine => Item == Incubator;
    // Only the countdown changes within one egg's dictionary lifetime.
    public long Revision(Calendar date) => Egg == null ? 1 :
        1 + IncubatingEgg.DurationMinutes - Egg.MinutesLeft(date);
    public (Guid Home, Position Tile) Key => (Home, Tile);

    public static RanchItem? Machine(BuildingState house) => IncubatingEgg.HasMachine(house)
        ? new(house.Id, Guid.Empty, IncubatingEgg.Tile, Incubator, house.Incubator) : null;

    public static IEnumerable<RanchItem> All(EntryMapSnapshot maps) =>
        maps.Herd.SelectMany(For).Concat(maps.Ranches.Select(Machine).OfType<RanchItem>());

    public static IEnumerable<RanchItem> For(AnimalState animal)
    {
        var kind = Ranch.Kinds[animal.Kind].House;
        if (animal.TroughSlot is int slot)
            yield return new(animal.HomeId, animal.Id, Ranch.TroughPosition(kind, slot), Hay);
        if (Ranch.GroundTile(animal) is { } tile)
            yield return new(animal.HomeId, animal.Id, tile, animal.Produce!.Item);
    }
}

internal sealed record RanchItemDelta(RanchTarget Target, Position Tile, NetVersion Creation, NetEdit Edit)
{
    public ItemHint? Egg { get; init; }

    public static RanchItemDelta? Read(ReadOnlySpan<byte> data, long player)
    {
        if (!RanchTarget.ReadRoom(data, player, out var target, out var room, out var mask) ||
            !mask.Has(16) || !mask.Only(16, 22) || !NetDictionary.Single(ref room, out var op)) return null;
        var tile = new Position(room.Single(), room.Single());
        if (tile.X != Math.Truncate(tile.X) || tile.Y != Math.Truncate(tile.Y) ||
            tile.X is < 0 or >= 25 || tile.Y is < 0 or >= 15) return null;
        var creation = room.Version();
        if (!room.Valid || creation.Host > target.Clock.Host || creation.Client > target.Clock.Client) return null;
        ItemHint? egg = null;
        if (op == NetEdit.Update)
        {
            if (tile != IncubatingEgg.Tile || !ReadEgg(ref room, target.Clock, out egg)) return null;
        }
        else if (op == NetEdit.Add)
        {
            if (tile.Y != 3 || tile.X is < 6 or > 19 || creation.Client == 0 ||
                !LobbyProtocol.ReadTrough(ref room, tile, creation)) return null;
        }
        else if (op != NetEdit.Remove || room.Count(0) != 0) return null;
        if (mask.Has(22) && !LocationDelta.SkipAudio(ref room)) return null;
        return room.End ? new(target, tile, creation, op) { Egg = egg } : null;
    }

    private static bool ReadEgg(ref NetReader room, NetVersion clock, out ItemHint? source)
    {
        source = null;
        var entry = room.Block();
        if (entry.Boolean()) return false;
        var body = entry.Block();
        var fields = body.Fields(42);
        // The original input may contain a whole stack. The machine only holds one.
        if (!entry.End || !fields.Only(30, 31, 32, 33) || !fields.Has(30) || !fields.Has(31) ||
            !fields.Has(32) || !fields.Has(33) ||
            !InventoryDelta.ReadRef(ref body, clock, out var held) || held is not { Quantity: 1 } ||
            IncubatingEgg.Species(held.Id) == null || !InventoryDelta.ReadRef(ref body, clock, out source) ||
            source == null || held != (source with { Quantity = 1 })) return false;
        // Neither the timer nor any predicted item state is authoritative.
        return body.Boolean() && body.Match("Default"u8) && body.Int32() > 0 && body.End;
    }
}

internal static partial class LobbyProtocol
{
    private static readonly ObjectInfo IncubatorInfo = new(101, "Incubator", -9, 0, "Crafting");

    private static void WriteRoomItem(BinaryWriter w, RanchItem item, int minutes)
    {
        if (!item.IsMachine) { WriteRanchItem(w, item.Item, item.Tile); return; }
        var job = item.Egg;
        WritePlacedHeader(w, item.Item, item.Tile, IncubatorInfo, job?.OwnerId ?? 0, true, false);
        WriteItem(w, job?.Egg, default);
        WriteItem(w, job?.Egg, default);
        if (job == null) w.Write(false);
        else Text(w, "Default");
        w.Write(minutes);
        w.Write((int)item.Tile.X * 64); w.Write((int)item.Tile.Y * 64); w.Write(64); w.Write(64);
        Zeros(w, 8);
    }

    internal static void WriteRanchItem(BinaryWriter w, ItemStack item, Position tile, bool flipped = false)
    {
        w.Write((byte)0);
        WriteBasicObject(w, item, tile, spawned: item != RanchItem.Hay, flipped: flipped);
    }

    internal static bool ReadTrough(ref NetReader r, Position tile, NetVersion creation)
    {
        // Allow only one ordinary unit of hay. The client randomizes its
        // horizontal flip and may include a tile / bounds cache for the add.
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        WriteRanchItem(w, RanchItem.Hay, tile);
        var payload = r.Take((int)stream.Length);
        if (!payload.SequenceEqual(stream.GetBuffer().AsSpan(0, (int)stream.Length)))
        {
            stream.Position = 0;
            WriteRanchItem(w, RanchItem.Hay, tile, flipped: true);
            if (!payload.SequenceEqual(stream.GetBuffer().AsSpan(0, (int)stream.Length))) return false;
        }
        if (r.Count(1) == 0) return r.Valid;
        if (r.Single() != tile.X || r.Single() != tile.Y || r.Version() != creation) return false;
        var entry = r.Block();
        if (entry.Boolean()) return false;
        var cache = entry.Block();
        var fields = cache.Fields(42);
        if (!entry.End || !fields.Only(10, 34) || !fields.Has(10) && !fields.Has(34)) return false;
        if (fields.Has(10) && (cache.Single() != tile.X || cache.Single() != tile.Y)) return false;
        if (fields.Has(34) && (cache.Int32() != tile.X * 64 || cache.Int32() != tile.Y * 64 ||
            cache.Int32() != 64 || cache.Int32() != 64)) return false;
        return cache.End;
    }

    internal static byte[] RanchItemEdit(RanchTarget target, Position tile, NetVersion creation, RanchItem? item,
        int minutes = 0, int? timerDelta = null) =>
        Frame(6, w =>
        {
            w.Write(false); w.Write("Farm");
            w.Root(target.Clock, root =>
            {
                root.Fields(NetSchema.Farm, 39);
                root.Edit(NetEdit.Update, target.Creation, key => key.Write(target.Home.ToByteArray()), entry =>
                {
                    entry.Write(false);
                    entry.Block(house =>
                    {
                        house.Fields(NetSchema.Building, 1);
                        house.Write(false);
                        house.Block(room =>
                        {
                            room.Fields(NetSchema.AnimalHouse, 16);
                            var edit = item == null ? NetEdit.Remove : timerDelta.HasValue ? NetEdit.Update : NetEdit.Add;
                            room.Edit(edit, creation, k =>
                            {
                                k.Write((float)tile.X);
                                k.Write((float)tile.Y);
                            }, value =>
                            {
                                if (timerDelta is not int delta) { WriteRoomItem(value, item!, minutes); return; }
                                value.Write(false);
                                value.Block(body =>
                                {
                                    body.Fields(42, 33);
                                    body.Write(delta);
                                });
                            });
                        });
                    });
                });
            });
        }, HostId);
}
