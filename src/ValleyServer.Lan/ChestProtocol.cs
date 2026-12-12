using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal enum ChestAction { Place, Open, Close, Color, Remove, Inventory }

internal sealed record ChestDelta(NetVersion Clock, Position Tile, NetVersion Creation, ChestAction Action,
    int? Color = null, byte[]? Contents = null)
{
    public static ChestDelta? Read(ReadOnlySpan<byte> data, long playerId, FarmScene scene = default)
    {
        if (!scene.Read(data, playerId, out var r, out var fields, out var clock)) return null;
        if (!fields.Has(16) || !fields.Only(16, 22) || !NetDictionary.Single(ref r, out var operation)) return null;
        var tile = new Position(r.Single(), r.Single());
        if (!WarpRequest.InBounds(scene.Location, tile) || tile.X != Math.Truncate(tile.X) || tile.Y != Math.Truncate(tile.Y))
            return null;
        var creation = r.Version();
        if (!r.Valid || creation.Host > clock.Host || creation.Client > clock.Client) return null;
        ChestAction action;
        int? color = null;
        byte[]? content = null;
        if (operation == NetEdit.Add)
        {
            if (creation.Client == 0) return null;
            // Only a canonical empty, standard chest can be placed. Reject preloaded
            // items, arbitrary object types, shared inventory IDs and claimed locks.
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            LobbyProtocol.WriteChest(writer, new(scene.Location, tile, null));
            if (!r.Take((int)stream.Length).SequenceEqual(stream.GetBuffer().AsSpan(0, (int)stream.Length)) ||
                r.Count(0) != 0) return null;
            action = ChestAction.Place;
        }
        else if (operation == NetEdit.Remove)
        {
            if (r.Count(0) != 0) return null;
            action = ChestAction.Remove;
        }
        else
        {
            var update = r.Block();
            if (update.Boolean()) return null;
            var body = update.Block();
            var mask = body.Fields(62);
            if (!update.End || !mask.Only(43, 44, 46, 52, 56)) return null;
            if (mask.Has(43)) body.Int32(); // lid animation
            if (mask.Has(44))
            {
                bool replacement = body.Boolean();
                var inventory = body.Block();
                if (replacement || !inventory.Valid || inventory.Left is < 2 or > 32000) return null;
                content = inventory.Take(inventory.Left).ToArray();
            }
            if (mask.Has(46))
            {
                int rgb = (body.Byte() << 16) | (body.Byte() << 8) | body.Byte();
                if (body.Byte() != 255) return null;
                color = rgb;
            }
            if (mask.Has(52))
            {
                var mutex = body.Fields(2);
                if (mutex.Only(1) && mutex.Has(1))
                {
                    if (body.Count(1) != 1 || body.UInt32() != 0 || body.Int64() != playerId ||
                        content != null || color != null) return null;
                    action = ChestAction.Open;
                }
                else if (mutex.Only(0) && mutex.Has(0) && body.Int64() == -1) action = ChestAction.Close;
                else return null;
            }
            else if (content != null) action = ChestAction.Inventory;
            else if (color != null) action = ChestAction.Color;
            else return null;
            if (mask.Has(56) && body.Int32() != 0 || !body.End) return null;
        }
        if (fields.Has(22) && !LocationDelta.SkipAudio(ref r)) return null;
        return r.End ? new(clock, tile, creation, action, color, content) : null;
    }
}

internal static partial class LobbyProtocol
{
    internal static byte[] ChestUpdate(MapChest chest, NetEdit operation, NetVersion clock, NetVersion creation,
        InventoryState? contents = null, bool clear = false, FarmScene scene = default) => Frame(6, w =>
    {
        if (chest.LocationId != scene.Location) throw new ArgumentException("Chest is in a different location.");
        scene.Write(w, clock, (root, count) =>
        {
            root.Fields(count, 16);
            root.Edit(operation, creation, key =>
            {
                key.Write((float)chest.Position.X); key.Write((float)chest.Position.Y);
            }, value =>
            {
                if (operation == NetEdit.Add) { WriteChest(value, chest); return; }
                value.Write(false);
                value.Block(body =>
                {
                    bool include = contents != null || clear;
                    body.Fields(62, include ? [44, 46, 52] : [46, 52]);
                    if (include)
                    {
                        body.Write(true);
                        body.Block(b =>
                        {
                            clock.Write(b);
                            b.Write("StardewValley.Inventories.Inventory");
                            if (contents == null) ObjectList(b, "StardewValley.Item");
                            else
                            {
                                int count = Math.Min(ChestTransfer.Limit, contents.Slots.Length);
                                while (count > 0 && !Mapped(contents.Slots[count - 1])) count--;
                                WriteItemList(b, contents.Slots, count, clock, ChestTransfer.Capacity(contents));
                            }
                        });
                    }
                    int rgb = chest.ColorRgb ?? 0;
                    body.Write((byte)(rgb >> 16)); body.Write((byte)(rgb >> 8)); body.Write((byte)rgb); body.Write((byte)255);
                    body.Fields(2, 0);
                    body.Write(chest.LockedBy ?? -1L);
                });
            });
        });
    }, HostId);
}

// Only the request variant of message 32 is accepted. Move/delete notifications
// from clients do not own any authority over the dictionary.
internal sealed record ChestHit(Position Tile)
{
    public static ChestHit? Read(ReadOnlySpan<byte> data, long player, string location = "Farm")
    {
        var r = NetReader.Frame(data, 32, player, out _);
        if (r.Byte() != 0 || location is not ("Farm" or "Cabin") || r.Boolean() != (location == "Cabin") ||
            r.String(5) != location) return null;
        var tile = new Position(r.Int32(), r.Int32());
        r.Single(); r.Single(); // tool animation
        r.Int32(); r.Int32(); // predicted standing pixel
        int direction = r.Int32();
        r.Boolean(); // held input
        bool canHit = r.Boolean();
        bool repeated = r.Boolean();
        return r.End && WarpRequest.InBounds(location, tile) && direction is >= 0 and < 4 &&
            canHit && !repeated ? new(tile) : null;
    }
}
