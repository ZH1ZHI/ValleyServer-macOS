using System.Globalization;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// A BambooPole is a NetField on the item in the owner's private backpack.
// The bobber is in pixels. No tool properties, movement, bonus loot, skill or
// client-selected item quantity are applied to the server's item instance.
internal sealed record RodDelta(int Slot, bool Start, Position? Tile, bool Reeling, int? Species, int Size, bool Done, bool PutAway)
{
    public static RodDelta? Read(ref NetReader r, int slot)
    {
        var fields = new NetMask(r.Take(4)); // the 30-field count was already read
        if (!fields.Only(4, 11, 21, 22, 23, 24, 25, 26, 27, 28, 29)) return null;
        if (fields.Has(4)) r.Boolean();
        if (fields.Has(11)) r.Int32(); // local animation frame
        Position? tile = null;
        if (fields.Has(21))
        {
            var at = r.Fields(NetSchema.Position);
            if (!at.Only(0, 1, 2)) return null;
            if (at.Has(0))
            {
                float x = r.Single(), y = r.Single();
                if (x != 0 || y != 0) tile = new(Math.Floor(x / 64d), Math.Floor(y / 64d));
            }
            if (at.Has(1))
            {
                int count = r.Count(8);
                for (int i = 0; i < count; i++) { r.UInt32(); r.Boolean(); }
            }
            if (at.Has(2)) r.Boolean();
        }
        if (fields.Has(22) && r.Int32() is < -1 or > 3) return null;
        int? species = null;
        int size = 0;
        if (fields.Has(23))
        {
            if (r.Count(1) != 1) return null;
            r.UInt32(); // event time relative to this packet
            var pull = r.Block();
            string id = pull.String(6);
            if (id.StartsWith("(O)", StringComparison.Ordinal)) id = id[3..];
            if (id.Length != 3 || !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                || !FishSpecies.ByNumber.TryGetValue(number, out var fish) || !fish.ValidSize(size = pull.Int32()) ||
                pull.Int32() is not (0 or 1 or 2 or 4) || pull.Int32() != fish.Difficulty) return null;
            pull.Boolean(); pull.Boolean(); // ignored treasure and perfect flags
            if (pull.Boolean() || pull.String(0).Length != 0 || pull.Boolean() || pull.Int32() != 1 || !pull.End)
                return null;
            species = number;
        }
        bool done = fields.Has(24);
        if (done)
        {
            if (r.Count(1) != 1) return null;
            r.UInt32(); r.Boolean();
        }
        if (!Event(ref r, fields.Has(25), out bool start) || !Event(ref r, fields.Has(26), out _) ||
            !Event(ref r, fields.Has(27), out bool putAway)) return null;
        if (fields.Has(28)) { r.Single(); r.Single(); }
        if (!Event(ref r, fields.Has(29), out bool reeling) || !r.End) return null;
        return new(slot, start, tile, reeling, species, size, done, putAway);
    }

    private static bool Event(ref NetReader r, bool changed, out bool fired)
    {
        int count = changed ? r.Int32() : 0;
        fired = count == 1;
        return count is 0 or 1;
    }
}
