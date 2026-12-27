using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// A purchase predicts an addition to both the animal dictionary and the
// resident list. Keep only the requested species, name and intended home.
// Never forward a client-created pet, position, price, ID or care record.
internal sealed record AnimalPurchase(RanchTarget Target, NetVersion Creation, long TemporaryId,
    RanchSpecies Species, string Name, int Residents, int ListCapacity)
{
    public static AnimalPurchase? Read(ReadOnlySpan<byte> data, long player)
    {
        if (!RanchTarget.ReadRoom(data, player, out var target, out var r, out var fields) ||
            !fields.Has(40) || !fields.Has(45) || !fields.Only(40, 45) ||
            !NetDictionary.Single(ref r, out var op) || op != NetEdit.Add) return null;
        long id = r.Int64();
        var created = r.Version();
        string home = $"room-{target.Home:N}";
        if (id == 0 || created.Client == 0 || created.Client > target.Clock.Client ||
            created.Host > target.Clock.Host || r.Byte() != 0 || !r.Match("StardewValley.FarmAnimal"u8) ||
            r.Byte() != 0 || !r.Match("StardewValley.AnimatedSprite"u8) || !r.Boolean()) return null;
        var sprite = r.String(48);
        int size = r.Int32();
        if (size is not (16 or 32) || r.Int32() != size) return null;
        float x = r.Single(), y = r.Single();
        if (x is < 0 or > 1600 || y is < 0 or > 960 || r.Boolean() || r.Int32() is < 0 or > 3 ||
            r.Int32() is < 0 or > 3 || r.Single() != 0 || !r.Boolean()) return null;
        string name = r.String(96);
        if (r.Single() != 1 || !Location(ref r, home) || r.Int16() != 0 || r.Int32() != -1 ||
            r.Int32() != 0 || r.Boolean() || !Zero(ref r, 9) || !r.Boolean() || !Zero(ref r, 8) ||
            r.Boolean() || r.Int32() != 0 || r.Int32() != 0 || r.Int32() != 3 || r.Int32() != 0 ||
            r.Int32() != 0 || r.Int32() != 255 || r.Int32() != 255 || r.Boolean() || r.Boolean() ||
            !r.Boolean() || !r.Boolean()) return null;
        string type = r.String(24);
        var species = Ranch.Species.FirstOrDefault(s => s.Name == type);
        if (species == null || size != (species.House == BuildingKind.Coop ? 16 : 32) ||
            sprite != @"Animals\Baby" + (species.Kind == AnimalKind.Duck ? "White Chicken" : type) ||
            !r.Boolean() || r.String(4) != (species.House == BuildingKind.Coop ? "Coop" : "Barn") ||
            r.Int64() != id || r.Int64() != player || r.Int64() != -1 || !Location(ref r, home) ||
            !Zero(ref r, 14) || r.Int32() != -1 || r.Int16() != 0) return null;

        // 1.6.15 only repeats the position when the field is dirty.
        // Require both home references and compare any repeated coordinates.
        if (r.Count(1) == 1)
        {
            if (r.Int64() != id || r.Version() != created) return null;
            var update = r.Block();
            if (update.Boolean()) return null;
            var member = update.Block();
            var mask = member.Fields(NetSchema.FarmAnimal);
            if (!update.End || !mask.Only(1, 7, 37) || !mask.Has(7) || !mask.Has(37)) return null;
            if (mask.Has(1) && (member.Byte() != 3 || member.Byte() != 1 ||
                member.Single() != x || member.Single() != y)) return null;
            if (!Reference(ref member, home) || !Reference(ref member, home) || !member.End) return null;
        }

        int count = r.Int32();
        if (count is < 1 or > 12 || r.Boolean()) return null;
        var values = r.Block();
        // The vanilla list uses a fixed array for all slots in this tier.
        var peek = values;
        int capacity = peek.Count(12);
        if (capacity is not (10 or 12)) return null;
        var indices = values.Fields(capacity);
        return r.End && indices.Has(count - 1) && indices.Only(count - 1) && values.Int64() == id && values.End
            ? new(target, created, id, species, name, count, capacity) : null;
    }

    private static bool Zero(ref NetReader r, int length) => r.Take(length).IndexOfAnyExcept((byte)0) < 0 && r.Valid;
    private static bool Location(ref NetReader r, string name) => r.Boolean() && r.String(37) == name && r.Boolean();
    private static bool Reference(ref NetReader r, string home) =>
        r.Byte() == 2 && r.Byte() == 3 && Location(ref r, home);
}
