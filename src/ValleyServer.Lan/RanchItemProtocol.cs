using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// These objects are views of the animal ledger. They are never transferable
// world objects, so a reconnect cannot create a second portion of hay.
internal sealed record RanchItem(Guid Home, Guid Animal, Position Tile, ItemStack Item)
{
    public static readonly ItemStack Hay = new("cc-178", 1);
    public (Guid Home, Position Tile) Key => (Home, Tile);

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
    public static RanchItemDelta? Read(ReadOnlySpan<byte> data, long player)
    {
        if (!RanchTarget.ReadRoom(data, player, out var target, out var room, out var mask) ||
            !mask.Has(16) || !mask.Only(16, 22) || !NetDictionary.Single(ref room, out var op) ||
            op is not (NetEdit.Add or NetEdit.Remove)) return null;
        var tile = new Position(room.Single(), room.Single());
        if (tile.X != Math.Truncate(tile.X) || tile.Y != Math.Truncate(tile.Y) ||
            tile.X is < 0 or >= 25 || tile.Y is < 0 or >= 15) return null;
        var creation = room.Version();
        if (!room.Valid || creation.Host > target.Clock.Host || creation.Client > target.Clock.Client) return null;
        if (op == NetEdit.Add)
        {
            if (tile.Y != 3 || tile.X is < 6 or > 19 || creation.Client == 0 ||
                !LobbyProtocol.ReadTrough(ref room, tile, creation)) return null;
        }
        else if (room.Count(0) != 0) return null;
        if (mask.Has(22) && !LocationDelta.SkipAudio(ref room)) return null;
        return room.End ? new(target, tile, creation, op) : null;
    }
}

internal static partial class LobbyProtocol
{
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

    internal static byte[] RanchItemEdit(RanchTarget target, Position tile, NetVersion creation, ItemStack? item) =>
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
                            room.Edit(item == null ? NetEdit.Remove : NetEdit.Add, creation, k =>
                            {
                                k.Write((float)tile.X);
                                k.Write((float)tile.Y);
                            }, value => WriteRanchItem(value, item!, tile));
                        });
                    });
                });
            });
        }, HostId);
}
