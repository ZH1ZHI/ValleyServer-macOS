using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// A native pickaxe action removes one stone, predicts debris and may also
// predict a ladder. Only the location-scoped object key is an input.
internal sealed record MineVeinDelta(NetVersion Clock, Position Tile, NetVersion Creation)
{
    internal static MineVeinDelta? Read(ReadOnlySpan<byte> data, long player, MineSite site)
    {
        if (data.Length > 32768 || site.Veins.IsEmpty) return null;
        var r = NetReader.Frame(data, 6, player, out _);
        if (r.Boolean() || r.String(32) != site.LocationId) return null;
        var mask = r.Root(66, out var clock);
        if (clock.Client == 0 || !mask.Has(16) || !mask.Has(45) || !mask.Only(16, 21, 22, 45, 58) ||
            !NetDictionary.Single(ref r, out var edit) || edit != NetEdit.Remove) return null;
        var tile = new Position(r.Single(), r.Single());
        var created = r.Version();
        if (!site.Veins.Any(v => v.Tile == tile) || created.Client > clock.Client || created.Host > clock.Host ||
            r.Count(0) != 0 || !r.Valid) return null;
        if (mask.Has(21) && !MineAttackDelta.Effects(ref r, clock, out _, mining: true)) return null;
        if (mask.Has(22) && !LocationDelta.SkipAudio(ref r)) return null;
        if (r.Int32() != -1) return null; // stone counter delta
        if (mask.Has(58))
        {
            if (!NetDictionary.Single(ref r, out var ladder) || ladder != NetEdit.Add ||
                r.Int32() != tile.X || r.Int32() != tile.Y) return null;
            var version = r.Version();
            if (version.Client == 0 || version.Client > clock.Client || version.Host > clock.Host) return null;
            r.Boolean();
            if (r.Count(0) != 0) return null;
        }
        return r.End ? new(clock, tile, created) : null;
    }
}
