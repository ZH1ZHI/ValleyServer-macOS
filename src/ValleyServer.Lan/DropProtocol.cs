using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed record DropDelta(NetVersion Clock, Guid Key, NetVersion Creation, ItemHint? Item)
{
    public static DropDelta? Read(ReadOnlySpan<byte> data, long playerId, FarmScene scene = default)
    {
        if (!scene.Read(data, playerId, out var r, out var fields, out var clock)) return null;
        if (!fields.Has(21) || !fields.Only(21, 22)) return null;
        var change = ReadDebris(ref r, playerId, clock);
        if (fields.Has(22) && !LocationDelta.SkipAudio(ref r)) return null;
        return r.End ? change : null;
    }

    internal static DropDelta? ReadDebris(ref NetReader r, long playerId, NetVersion clock, Position? dug = null)
    {
        if (!NetDictionary.Single(ref r, out var operation) ||
            operation == NetEdit.Update || r.Take(16) is not { Length: 16 } bytes) return null;
        var key = new Guid(bytes);
        var created = r.Version();
        if (key == Guid.Empty || !r.Valid || created.Client > clock.Client || created.Host > clock.Host ||
            dug.HasValue && operation != NetEdit.Add) return null;
        ItemHint? hint = null;
        if (operation == NetEdit.Add)
        {
            if (created.Client == 0 ||
                !LobbyProtocol.ReadDrop(ref r, playerId, out hint, dug)) return null;
        }
        // A newly thrown item can also include a chunk animation for the same key.
        if (r.Count(1) != 0)
        {
            if (operation != NetEdit.Add || !r.Take(16).SequenceEqual(bytes) || r.Version() != created) return null;
            var motion = r.Block();
            if (motion.Boolean()) return null;
            var values = motion.Block();
            var mask = values.Fields(19);
            if (!motion.End || !mask.Only(0, 4, 16, 17) || !mask.Has(0)) return null;
            // Motion is client presentation. Never forward its bytes or take a position from it.
            values.Take(values.Left);
        }
        return r.Valid ? new(clock, key, created, hint) : null;
    }
}

internal static partial class LobbyProtocol
{
    internal static bool VisibleDrop(WorldDropState drop) =>
        drop.LocationId is "Farm" or "Cabin" && WarpRequest.InBounds(drop.LocationId, drop.Position) &&
        Objects.ContainsKey(drop.Item.DefinitionId) &&
        Guid.TryParseExact(drop.Id, "N", out _);

    private static void WriteDrops(BinaryWriter w, EntryMapSnapshot snapshot, string location)
    {
        var drops = snapshot.Drops.Where(d => d.LocationId == location && (VisibleDrop(d) || VisibleMineDrop(d))).ToArray();
        w.Write(drops.Length);
        foreach (var drop in drops)
        {
            w.Write(Guid.ParseExact(drop.Id, "N").ToByteArray());
            w.Write((byte)0);
            WriteDrop(w, drop);
        }
    }

    private static string Qualified(ObjectInfo obj) => FormattableString.Invariant($"({(obj.Category == -9 ? "BC" : "O")}){obj.Index}");

    internal static void WriteDrop(BinaryWriter w, WorldDropState drop)
    {
        Reference(w, "StardewValley.Debris");
        w.Write(1);
        Reference(w, "StardewValley.Chunk");
        var y = (int)(drop.Position.Y * 64 + 32);
        w.Write((float)(drop.Position.X * 64 + 16)); w.Write((float)y); w.Write(false);
        w.Write(0f); w.Write(0f); w.Write(2000); w.Write(1); w.Write(0); w.Write(0);
        w.Write(0f); w.Write(1f); w.Write(true);
        w.Write(0); w.Write(8); w.Write(drop.Item.Quality == ItemQuality.Iridium ? 4 : (int)drop.Item.Quality);
        w.Write(y); w.Write(0); w.Write(1f); w.Write(false);
        w.Write((short)4); w.Write(false); Text(w, "");
        w.Write(uint.MaxValue); w.Write(0); w.Write(false);
        WriteItem(w, drop.Item, default);
        w.Write(drop.Claim != null); w.Write(drop.Claim?.PlayerId ?? 0L);
        w.Write(drop.DroppedByPlayerId); w.Write(true);
        Text(w, Qualified(Objects[drop.Item.DefinitionId]));
    }

    internal static bool ReadDrop(ref NetReader r, long playerId, out ItemHint? hint, Position? dug = null)
    {
        hint = null;
        if (r.Version() != default || !r.Match("StardewValley.Debris"u8) ||
            r.Int32() != 1 || r.Version() != default || !r.Match("StardewValley.Chunk"u8)) return false;
        float x = r.Single(), y = r.Single();
        if (dug is { } tile && (Math.Abs(x / 64d - tile.X) > 1 || Math.Abs(y / 64d - tile.Y) > 1)) return false;
        r.Boolean();
        r.Single(); r.Single(); r.Int32(); r.Int32(); r.Int32(); r.Int32();
        r.Single(); r.Single(); r.Boolean();
        r.Int32(); r.Int32(); r.Int32(); r.Int32(); r.Int32(); r.Single();
        if (r.Boolean() || r.Int16() != 4 || r.Boolean() || !r.Boolean() || r.String(0).Length != 0) return false;
        r.UInt32(); r.UInt32();
        if (r.Boolean()) return false;
        if (dug.HasValue)
        {
            // Incidental dig effects use a null item reference and a qualified
            // object ID. This is only enough to remove the local prediction.
            // It cannot enter the discard, pickup or object-recovery paths.
            if (r.Version() != default || !r.Match(""u8)) return false;
            bool claimed = r.Boolean();
            long receiver = r.Int64(), source = r.Int64();
            r.Boolean();
            if (!r.Boolean()) return false;
            string qualified = r.String(16);
            return r.Valid && (!claimed || receiver == playerId) && (source == 0 || source == playerId)
                && qualified.StartsWith("(O)", StringComparison.Ordinal) && qualified.Length > 3
                && qualified.AsSpan(3).IndexOfAnyExceptInRange('0', '9') < 0;
        }
        if (!ReadInlineObject(ref r, out hint) || hint == null) return false;
        bool assigned = r.Boolean();
        long collector = r.Int64();
        long owner = r.Int64();
        r.Boolean();
        return (!assigned || collector == playerId) && (owner == 0 || owner == playerId) &&
            r.Boolean() && r.String(16) == Qualified(Objects[hint.Id]) && r.Valid;
    }

    // Object refs embedded in events have no enclosing length. Only the known
    // fixed layouts can be consumed without running into the following field.
    internal static bool ReadInlineObject(ref NetReader r, out ItemHint? hint)
    {
        hint = null;
        var head = r;
        if (head.Version() != default || !head.Match("StardewValley.Object"u8) || head.Int32() != 0) return false;
        int category = head.Int32();
        if (!head.Boolean()) return false;
        string name = head.String(64);
        var obj = Objects.Values.FirstOrDefault(o => o.Category == category && o.Name == name);
        if (obj == null) return false;
        string id = obj.Index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        int length = 22 + 30 + name.Length + id.Length + 80 + obj.Type.Length;
        var item = new NetReader(r.Take(length));
        return ReadHint(ref item, default, out hint) && hint != null && r.Valid;
    }

    internal static byte[] DropUpdate(Guid key, WorldDropState? drop, NetVersion created, NetVersion clock,
        FarmScene scene = default) => Frame(6, w =>
        {
            if (drop != null && drop.LocationId != scene.Location) throw new ArgumentException("Drop is in a different location.");
            scene.Write(w, clock, (f, count) =>
            {
                f.Fields(count, 21);
                f.Edit(drop == null ? NetEdit.Remove : NetEdit.Add, created,
                    b => b.Write(key.ToByteArray()), drop == null ? null : b => WriteDrop(b, drop));
            });
        }, HostId);
}
