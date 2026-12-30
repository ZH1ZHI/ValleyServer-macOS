using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// The coop, barn and each occupied room live on the farm root. A client
// may edit an existing building, never introduce or replace one.
internal readonly record struct RanchTarget(NetVersion Clock, Guid Home, NetVersion Creation)
{
    public static bool ReadRoom(ReadOnlySpan<byte> data, long player, out RanchTarget target,
        out NetReader room, out NetMask mask)
    {
        room = default;
        mask = default;
        if (!Read(data, player, out target, out var house)) return false;
        var fields = house.Fields(NetSchema.Building);
        if (!fields.Has(1) || !fields.Only(1) || house.Boolean()) return false;
        room = house.Block();
        mask = room.Fields(NetSchema.AnimalHouse);
        return house.End && room.Valid;
    }

    public static bool Read(ReadOnlySpan<byte> data, long player, out RanchTarget target, out NetReader house)
    {
        target = default;
        house = default;
        var r = NetReader.Frame(data, 6, player, out _);
        if (r.Boolean() || !r.Match("Farm"u8)) return false;
        var farm = r.Root(NetSchema.Farm, out var clock);
        if (clock.Client == 0 || !farm.Has(39) || !farm.Only(22, 39) ||
            farm.Has(22) && !LocationDelta.SkipAudio(ref r) ||
            !NetDictionary.Single(ref r, out var edit) || edit != NetEdit.Update ||
            r.Take(16) is not { Length: 16 } bytes) return false;
        var creation = r.Version();
        var entry = r.Block();
        if (!r.End || creation.Host > clock.Host || creation.Client != 0 || entry.Boolean()) return false;
        house = entry.Block();
        target = new(clock, new Guid(bytes), creation);
        return entry.End && target.Home != Guid.Empty;
    }
}

internal sealed record RanchDoorDelta(RanchTarget Target, bool Open)
{
    public static RanchDoorDelta? Read(ReadOnlySpan<byte> data, long player)
    {
        if (!RanchTarget.Read(data, player, out var target, out var house)) return null;
        var fields = house.Fields(NetSchema.Building);
        if (!fields.Has(16) || !fields.Only(16, 21)) return null;
        bool open = house.Boolean();
        // The animation amount is a local prediction, never a state change.
        if (fields.Has(21) && house.Single() is < 0 or > 1) return null;
        return house.End ? new(target, open) : null;
    }
}

internal sealed record RanchCareDelta(RanchTarget Target, long Resident, NetVersion Creation, bool Collect = false,
    bool Sheared = false, bool? Reproduction = null)
{
    public bool Outside => Target.Home == Guid.Empty;

    public static RanchCareDelta? Read(ReadOnlySpan<byte> data, long player)
    {
        // Only a root-level Farm animal may omit the building reference.
        if (!RanchTarget.ReadRoom(data, player, out var target, out var room, out var mask))
        {
            room = NetReader.Frame(data, 6, player, out _);
            if (room.Boolean() || !room.Match("Farm"u8)) return null;
            mask = room.Root(NetSchema.Farm, out var clock);
            if (clock.Client == 0) return null;
            target = new(clock, Guid.Empty, default);
        }
        if (!mask.Has(40) || !mask.Only(22, 40) ||
            mask.Has(22) && !LocationDelta.SkipAudio(ref room) ||
            !NetDictionary.Single(ref room, out var op) || op != NetEdit.Update) return null;
        long id = room.Int64();
        var creation = room.Version();
        var member = room.Block();
        if (!room.End || creation.Host > target.Clock.Host || creation.Client != 0 || member.Boolean()) return null;
        var animal = member.Block();
        var changes = animal.Fields(NetSchema.FarmAnimal);
        if (changes.Has(31))
        {
            if (!member.End || !changes.Only(31)) return null;
            bool allow = animal.Boolean();
            return animal.End ? new(target, id, creation, Reproduction: allow) : null;
        }
        bool collect = changes.Has(21);
        if (!member.End || collect == changes.Has(29) || !changes.Only(0, 7, 21, 22, 27, 29)) return null;
        // Shears also predict the sheep's appearance. Do not allow other
        // texture names, a new sprite object or an edit without a harvest.
        if (changes.Has(0))
        {
            if (!collect || animal.Boolean()) return null;
            var sprite = animal.Block();
            var fields = sprite.Fields(3);
            if (!fields.Has(0) || !fields.Only(0) || !sprite.Boolean() ||
                !sprite.Match(@"Animals\ShearedSheep"u8) || !sprite.End) return null;
        }
        if (changes.Has(7))
        {
            var reference = animal.Fields(NetSchema.LocationRef);
            bool inside = target.Home != Guid.Empty;
            string key = inside ? $"room-{target.Home:N}" : "Farm";
            if (!reference.Has(0) || !animal.Boolean() || animal.String(37) != key ||
                reference.Has(1) && animal.Boolean() != inside) return null;
        }
        // Tool use clears currentProduce. Accept a null request only,
        // never a replacement ID or quality.
        if (collect && animal.Boolean()) return null;
        // Client-predicted friendship and happiness never determine the
        // reward. The authoritative pet command enforces one award per day.
        if (changes.Has(22) && animal.Int32() is < 0 or > 1000) return null;
        if (changes.Has(27) && animal.Int32() is < 0 or > 255) return null;
        return (collect || animal.Boolean()) && animal.End ? new(target, id, creation, collect, changes.Has(0)) : null;
    }
}
