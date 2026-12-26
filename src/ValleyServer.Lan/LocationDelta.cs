using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal enum FarmImpact { None, Hoe, Water }
internal enum FarmAction { Till, Water, Plant, Fertilize, ClearFertilizer, Harvest, RemoveSoil, CacheOnly }

internal sealed record LocationDelta(uint Host, uint Tick, Position Tile, NetVersion Version,
    FarmAction Action, bool Wet = false, string? Input = null)
{
    public DebrisEffect[] Effects { get; init; } = [];
    public bool Add => Action == FarmAction.Till;

    public static LocationDelta? Read(ReadOnlySpan<byte> data, long player) =>
        ReadBatch(data, player) is [var only] ? only : null;

    public static LocationDelta[]? ReadBatch(ReadOnlySpan<byte> data, long player, string location = "Farm")
    {
        var r = NetReader.Frame(data, 6, player, out _);
        if (location is not ("Farm" or "Greenhouse") || r.Boolean() || r.String(12) != location) return null;
        var fields = r.Root(ClientMap.Supported[location].FieldCount, out var clock);
        if (!fields.Has(19) || !fields.Only(19, 21, 22)) return null;
        var changes = ReadEntries(ref r, clock);
        if (changes == null || location == "Greenhouse" && changes.Any(c => !WarpRequest.InBounds(location, c.Tile)))
            return null;
        if (fields.Has(21))
        {
            bool dig = location == "Farm" && changes[0].Action == FarmAction.Till;
            if (!dig && changes[0].Action != FarmAction.Harvest) return null;
            var effects = DropDelta.ReadEffects(ref r, player, clock, changes.Length, dig ? changes : null);
            if (effects == null) return null;
            changes[0] = changes[0] with { Effects = effects };
        }
        if (fields.Has(22) && !SkipAudio(ref r)) return null;
        return r.End ? changes : null;
    }

    internal static LocationDelta? ReadTerrain(ref NetReader r, NetVersion clock) =>
        ReadEntries(ref r, clock) is [var only] ? only : null;

    // Structural edits and keyed updates have separate counts. Validate the full
    // dictionary, including rain cache fields, before accepting its root clock.
    private static LocationDelta[]? ReadEntries(ref NetReader r, NetVersion clock)
    {
        int structural = r.Count(FarmToolEdit.MaxChargedTargets);
        int count = structural > 0 ? structural : r.Count(FarmToolEdit.MaxChargedTargets);
        if (!r.Valid || count == 0) return null;
        var edits = new LocationDelta[count];
        for (int i = 0; i < count; i++)
        {
            var operation = structural == 0 ? NetEdit.Update : r.Boolean() ? NetEdit.Remove : NetEdit.Add;
            var edit = ReadEntry(ref r, clock, operation);
            if (edit == null) return null;
            for (int j = 0; j < i; j++)
                if (edits[j].Tile == edit.Tile) return null;
            edits[i] = edit;
        }
        // Watering or planting beside a recently updated tile can send the
        // neighbour's cache field in this same dictionary. Validate every
        // key and payload above, but never issue an action for the cache.
        if (structural == 0 && Array.Exists(edits, e => e.Action == FarmAction.CacheOnly))
            edits = Array.FindAll(edits, e => e.Action != FarmAction.CacheOnly);
        if (edits.Length == 0 || edits.Any(e => e.Action != edits[0].Action || e.Input != edits[0].Input))
            return null;
        if (edits.Length > FarmToolEdit.MaxTargets)
        {
            if (edits[0].Action is not (FarmAction.Till or FarmAction.Water)) return null;
            double width = edits.Max(e => e.Tile.X) - edits.Min(e => e.Tile.X) + 1;
            double height = edits.Max(e => e.Tile.Y) - edits.Min(e => e.Tile.Y) + 1;
            if (Math.Min(width, height) > 3 || Math.Max(width, height) > 6) return null;
        }
        if (structural == 0) return edits;
        // After a rain correction the next till can carry field 5 for
        // the four adjacent, already-present keys as well as its own key.
        // Consume only those cache writes, never turn them into tool edits.
        int caches = r.Count(edits[0].Add ? count * 5 : 0);
        if (!r.Valid || caches == 0) return r.Valid ? edits : null;
        var seen = new HashSet<Position>();
        for (int i = 0; i < caches; i++)
        {
            var tile = new Position(r.Single(), r.Single());
            var version = r.Version();
            if (!r.Valid || !WarpRequest.InBounds("Farm", tile) ||
                tile.X != Math.Truncate(tile.X) || tile.Y != Math.Truncate(tile.Y) ||
                version.Host > clock.Host || version.Client > clock.Client || !seen.Add(tile)) return null;
            var added = Array.Find(edits, e => e.Tile == tile);
            if (added != null ? added.Version != version :
                !Array.Exists(edits, e => Math.Abs(e.Tile.X - tile.X) + Math.Abs(e.Tile.Y - tile.Y) == 1)) return null;
            var update = r.Block();
            if (update.Boolean()) return null;
            var attributes = update.Block();
            var mask = attributes.Fields(NetSchema.HoeDirt);
            if (!update.End || !mask.Has(5) || !mask.Only(5) ||
                attributes.Int32() != 0 || !attributes.End) return null;
        }
        return r.Valid ? edits : null;
    }

    internal static LocationDelta? ReadEntry(ref NetReader r, NetVersion clock, NetEdit operation)
    {
        var tile = new Position(r.Single(), r.Single());
        if (!WarpRequest.InBounds("Farm", tile) || tile.X != Math.Truncate(tile.X) || tile.Y != Math.Truncate(tile.Y))
            return null;
        var version = r.Version();
        if (!r.Valid || version.Host > clock.Host || version.Client > clock.Client) return null;
        bool wet = false;
        string? input = null;
        FarmAction action;
        switch (operation)
        {
            case NetEdit.Add:
                if (version.Client == 0 || r.Byte() != 0 || !r.Match("StardewValley.TerrainFeatures.HoeDirt"u8) ||
                    r.Int32() != 0 || r.Int16() != 0) return null; // no mod data or crop
                int state = r.Int32();
                if (state is not (0 or 1) || r.Boolean() || r.Int32() != -1 || r.Int32() is not (-1 or 0)) return null;
                wet = state == 1;
                action = FarmAction.Till;
                break;
            case NetEdit.Update:
                var update = r.Block();
                if (update.Byte() != 0) return null;
                var dirt = update.Block();
                var changes = dirt.Fields(NetSchema.HoeDirt);
                if (!update.End) return null;
                if (changes.Only(5) && changes.Has(5))
                    action = FarmAction.CacheOnly;
                else if (changes.Only(2, 5) && changes.Has(2))
                {
                    if (dirt.Int32() != 1) return null;
                    wet = true;
                    action = FarmAction.Water;
                }
                else if (changes.Only(3, 5) && changes.Has(3))
                {
                    if (dirt.Boolean())
                    {
                        input = dirt.String(6) switch
                        {
                            "(O)368" => "fertilizer",
                            "(O)369" => "quality-fertilizer",
                            "(O)370" => "retaining-soil",
                            _ => null
                        };
                        if (input == null) return null;
                        action = FarmAction.Fertilize;
                    }
                    else action = FarmAction.ClearFertilizer;
                }
                else if (changes.Only(1, 5) && changes.Has(1))
                {
                    bool replace = dirt.Boolean();
                    var crop = dirt.Block();
                    if (replace)
                    {
                        if (!LobbyProtocol.ReadPlanting(ref crop, clock, out input)) return null;
                        action = input == null ? FarmAction.Harvest : FarmAction.Plant;
                    }
                    else
                    {
                        // A regrowing crop retains the reference. Discard the proposed
                        // countdown and let the engine determine the next harvest day.
                        var progress = crop.Fields(18);
                        if (!progress.Only(5, 10) || !progress.Has(5) || crop.Int32() is < 1 or > 28 ||
                            (progress.Has(10) && !crop.Boolean()) || !crop.End) return null;
                        action = FarmAction.Harvest;
                    }
                }
                else return null;
                if (changes.Has(5) && dirt.Int32() is not (0 or -1)) return null;
                if (!dirt.End) return null;
                break;
            case NetEdit.Remove:
                action = FarmAction.RemoveSoil;
                break;
            default: return null;
        }
        return r.Valid ? new(clock.Host, clock.Client, tile, version, action, wet, input) : null;
    }

    // Audio is a separate field. Do not import or forward client sound events.
    internal static bool SkipAudio(ref NetReader r)
    {
        var audio = r.Fields(2);
        if (!audio.Only(0) || !audio.Has(0)) return false;
        int count = r.Count(128);
        for (int i = 0; i < count && r.Valid; i++)
        {
            r.UInt32();
            r.Block();
        }
        return r.Valid;
    }
}

internal static partial class LobbyProtocol
{
    public static byte[] SoilUpdate(SoilTile tile, bool add, uint tick, NetVersion version,
        SoilTile? before = null, uint acknowledged = 0, FarmImpact impact = FarmImpact.None) => FarmTerrain(tick, acknowledged, tile.Position,
            add ? NetEdit.Add : NetEdit.Update, version, value =>
            {
                if (add) { WriteDirt(value, tile); return; }
                var changes = new NetChanges(NetSchema.HoeDirt);
                if (before?.Crop != tile.Crop)
                    changes.Add(1, w =>
                    {
                        w.Write(true);
                        w.Block(crop => WriteCrop(crop, tile.Crop, new(tick, acknowledged)));
                    });
                if (before == null || tile.IsWet != before.IsWet)
                    changes.Add(2, w => w.Write(tile.IsWet ? 1 : 0));
                if (before?.Fertilizer != tile.Fertilizer) changes.Add(3, w => WriteFertilizer(w, tile.Fertilizer));
                changes.Add(5, w => w.Write(0));
                value.Write(false);
                value.Block(changes.Write);
            }, impact, tile.LocationId);

    public static byte[] SoilRemoval(SoilTile tile, uint tick, NetVersion version, uint acknowledged) =>
        FarmTerrain(tick, acknowledged, tile.Position, NetEdit.Remove, version, null, location: tile.LocationId);

    private static byte[] FarmTerrain(uint tick, uint acknowledged, Position tile, NetEdit edit, NetVersion version,
        Action<BinaryWriter>? write, FarmImpact impact = FarmImpact.None, string location = "Farm") => Frame(6, w =>
    {
        w.Write(false); w.Write(location);
        w.Root(new(tick, acknowledged), root =>
        {
            root.Fields(ClientMap.Supported[location].FieldCount, impact == FarmImpact.None ? [19] : [19, 22]);
            root.Edit(edit, version, key => { key.Write((float)tile.X); key.Write((float)tile.Y); }, write);
            if (impact == FarmImpact.None) return;
            root.Fields(2, 0);
            root.Write7BitEncodedInt(1);
            root.Write(0u);
            root.Block(cue =>
            {
                cue.Write(impact == FarmImpact.Water ? "slosh" : "hoeHit");
                cue.Write((float)tile.X);
                cue.Write((float)tile.Y);
                cue.Write(int.MinValue); // client default pitch
                cue.Write(0);
            });
        });
    }, HostId);
}
