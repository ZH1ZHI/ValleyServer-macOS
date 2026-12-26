using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// The coop, barn and each occupied room live on the farm root. A client
// may edit an existing building, never introduce or replace one.
internal readonly record struct RanchTarget(NetVersion Clock, Guid Home, NetVersion Creation)
{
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
