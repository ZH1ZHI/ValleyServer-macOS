using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal enum FarmImpact { None, Hoe, Water }
internal enum FarmAction { Till, Water, Plant, Fertilize, ClearFertilizer, Harvest, RemoveSoil }

internal sealed record LocationDelta(uint Host, uint Tick, Position Tile, NetVersion Version,
    FarmAction Action, bool Wet = false, string? Input = null)
{
    public DropDelta? DigPrediction { get; init; }
    public bool Add => Action == FarmAction.Till;

    public static LocationDelta? Read(ReadOnlySpan<byte> data, long player)
    {
        var r = NetReader.Frame(data, 6, player, out _);
        if (r.Boolean() || !r.Match("Farm"u8)) return null;
        var fields = r.Root(NetSchema.Farm, out var clock);
        if (!fields.Has(19) || !fields.Only(19, 21, 22)) return null;
        var change = ReadTerrain(ref r, clock);
        if (fields.Has(21))
        {
            if (change is not { Action: FarmAction.Till } ||
                DropDelta.ReadDebris(ref r, player, clock, change.Tile) is not { } prediction) return null;
            change = change with { DigPrediction = prediction };
        }
        if (fields.Has(22) && !SkipAudio(ref r)) return null;
        return r.End ? change : null;
    }

    internal static LocationDelta? ReadTerrain(ref NetReader r, NetVersion clock)
    {
        if (!NetDictionary.Single(ref r, out var operation)) return null;
        var tile = new Position(r.Single(), r.Single());
        if (!WarpRequest.InBounds("Farm", tile) || tile.X != Math.Truncate(tile.X) || tile.Y != Math.Truncate(tile.Y))
            return null;
        var version = r.Version();
        bool wet = false;
        string? input = null;
        FarmAction action;
        switch (operation)
        {
            case NetEdit.Add:
                if (version.Client == 0 || version.Client > clock.Client || version.Host > clock.Host ||
                    r.Byte() != 0 || !r.Match("StardewValley.TerrainFeatures.HoeDirt"u8) ||
                    r.Int32() != 0 || r.Int16() != 0) return null; // no mod data or crop
                int state = r.Int32();
                if (state is not (0 or 1) || r.Boolean() || r.Int32() != -1 || r.Int32() is not (-1 or 0)) return null;
                // Rain can update the new dirt's paddy proximity cache in the same frame.
                if (r.Count(1) != 0)
                {
                    if (r.Single() != tile.X || r.Single() != tile.Y || r.Version() != version) return null;
                    var edit = r.Block();
                    if (edit.Boolean()) return null;
                    var attributes = edit.Block();
                    var mask = attributes.Fields(NetSchema.HoeDirt);
                    if (!edit.End || !mask.Has(5) || !mask.Only(5) ||
                        attributes.Int32() != 0 || !attributes.End) return null;
                }
                wet = state == 1;
                action = FarmAction.Till;
                break;
            case NetEdit.Update:
                var update = r.Block();
                if (update.Byte() != 0) return null;
                var dirt = update.Block();
                var changes = dirt.Fields(NetSchema.HoeDirt);
                if (!update.End) return null;
                if (changes.Only(2, 5) && changes.Has(2))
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
                if (r.Count(0) != 0) return null;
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
            }, impact);

    public static byte[] SoilRemoval(SoilTile tile, uint tick, NetVersion version, uint acknowledged) =>
        FarmTerrain(tick, acknowledged, tile.Position, NetEdit.Remove, version, null);

    private static byte[] FarmTerrain(uint tick, uint acknowledged, Position tile, NetEdit edit, NetVersion version,
        Action<BinaryWriter>? write, FarmImpact impact = FarmImpact.None) => Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(new(tick, acknowledged), root =>
        {
            root.Fields(NetSchema.Farm, impact == FarmImpact.None ? [19] : [19, 22]);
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
