using System.Globalization;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed record OrchardDelta(NetVersion Clock, Position Tile, NetVersion Creation, string? Sapling)
{
    public static OrchardDelta? Read(ReadOnlySpan<byte> frame, long sender)
    {
        var r = NetReader.Frame(frame, 6, sender, out _);
        if (r.Boolean() || !r.Match("Farm"u8)) return null;
        var mask = r.Root(NetSchema.Farm, out var clock);
        if (clock.Client == 0 || !mask.Has(19) || !mask.Only(19, 21, 22) ||
            !NetDictionary.Single(ref r, out var op)) return null;
        var tile = new Position(r.Single(), r.Single());
        var created = r.Version();
        if (!r.Valid || !WarpRequest.InBounds("Farm", tile) || tile.X != Math.Truncate(tile.X) ||
            tile.Y != Math.Truncate(tile.Y) || created.Host > clock.Host || created.Client > clock.Client) return null;
        string? seed = null;
        if (op == NetEdit.Add)
        {
            if (created.Client == 0 || mask.Has(21) || r.Version() != default) return null;
            string type = r.String(64);
            if (type == "StardewValley.TerrainFeatures.Tree")
            {
                if (r.Int64() != 0 || !r.Boolean()) return null;
                var treeId = r.String(3);
                seed = Woodlot.Species.FirstOrDefault(t => t.TreeId == treeId)?.SeedId;
                if (seed == null || r.Single() != 10) return null;
                r.Boolean(); // random sprite orientation
                if (r.Take(19) is not { Length: 19 } rest || rest.ContainsAnyExcept((byte)0) || r.Count(0) != 0 ||
                    mask.Has(22) && !LocationDelta.SkipAudio(ref r)) return null;
                return r.End ? new(clock, tile, created, seed) : null;
            }
            if (type != "StardewValley.TerrainFeatures.FruitTree" || r.Int64() != 0 || !r.Boolean()) return null;
            seed = "sapling-" + r.String(3);
            if (!Orchard.Seeds.ContainsKey(seed) || r.Int32() != Orchard.Days || r.Int32() != 0 ||
                !EmptyArray(ref r, clock) || r.Int32() != 0 || r.Single() != 10) return null;
            r.Boolean(); // left/right sprite orientation
            if (r.Int32() != 0 || r.Int64() != 0 || r.Int32() != 1 || r.Count(0) != 0) return null;
        }
        else if (op == NetEdit.Update)
        {
            var edit = r.Block();
            if (edit.Boolean()) return null;
            var tree = edit.Block();
            var fields = tree.Fields(14);
            if (!edit.End || !fields.Only(4, 10) || !fields.Has(4) || tree.Int32() != 0 || !tree.Boolean()) return null;
            var list = tree.Block();
            if (!EmptyArray(ref list, clock) || !list.End) return null;
            if (fields.Has(10)) tree.Boolean();
            if (!tree.End) return null;
            // A shake also predicts up to three local debris. No item data
            // from this suffix enters the engine. Replace the sender's farm
            // to remove every prediction, even after a losing race.
            if (mask.Has(21))
            {
                int count = r.Count(TreeState.MaxFruit);
                if (count == 0) return null;
                var keys = new Dictionary<Guid, NetVersion>();
                for (int i = 0; i < count; i++)
                {
                    if (r.Boolean() || r.Take(16) is not { Length: 16 } bytes) return null;
                    var key = new Guid(bytes);
                    var delta = r.Version();
                    if (key == Guid.Empty || !keys.TryAdd(key, delta) || delta.Client == 0 ||
                        delta.Client > clock.Client || delta.Host > clock.Host ||
                        !LobbyProtocol.ReadDrop(ref r, sender, out var hint) || hint is not { Quantity: 1 } ||
                        !Orchard.Products.ContainsKey(hint.Id)) return null;
                }
                int motion = r.Count(count);
                for (int i = 0; i < motion; i++)
                {
                    if (r.Take(16) is not { Length: 16 } bytes || !keys.Remove(new Guid(bytes), out var delta) ||
                        r.Version() != delta) return null;
                    var update = r.Block();
                    if (update.Boolean()) return null;
                    var chunk = update.Block();
                    var fieldsChanged = chunk.Fields(19);
                    if (!update.End || !fieldsChanged.Only(0, 4, 16, 17) || !fieldsChanged.Has(0)) return null;
                }
            }
        }
        else return null;
        if (mask.Has(22) && !LocationDelta.SkipAudio(ref r)) return null;
        return r.End ? new(clock, tile, created, seed) : null;
    }

    private static bool EmptyArray(ref NetReader r, NetVersion clock)
    {
        var version = r.Version();
        return version.Host <= clock.Host && version.Client <= clock.Client &&
            r.Match("Netcode.NetArray`2"u8) && r.Match("StardewValley.Item"u8) &&
            r.Match("Netcode.NetRef`1"u8) && r.Match("StardewValley.Item"u8) && r.Int32() == 10 &&
            r.Take(20) is { Length: 20 } entries && !entries.ContainsAnyExcept((byte)0);
    }
}

internal static partial class LobbyProtocol
{
    private static void WriteTree(BinaryWriter w, TreeState tree, long day)
    {
        if (tree.Kind == TreeKind.Wild)
        {
            Reference(w, "StardewValley.TerrainFeatures.Tree");
            w.Write(0);
            w.Write(tree.Stage);
            Text(w, Woodlot.Seeds[tree.SeedId].TreeId);
            w.Write(10f);
            Zeros(w, 2);
            w.Write(tree.Tap != null);
            Zeros(w, 17);
            return;
        }
        Reference(w, "StardewValley.TerrainFeatures.FruitTree");
        w.Write(0);
        w.Write(tree.Stage / 7);
        Text(w, Orchard.Seeds[tree.SeedId].Sapling.ToString(CultureInfo.InvariantCulture));
        w.Write(Orchard.Days - tree.Stage);
        var fruit = FruitItems(tree, day);
        WriteItemList(w, fruit, fruit.Length, default);
        w.Write(0); w.Write(10f); Zeros(w, 13); w.Write(1);
    }

    private static ItemStack[] FruitItems(TreeState tree, long day) => tree.Fruit == 0 ? [] :
        Enumerable.Repeat(tree.Harvest(day) with { Quantity = 1 }, tree.Fruit).ToArray();

    internal static byte[] OrchardUpdate(TreeState tree, long day, NetEdit edit, NetVersion clock, NetVersion creation) =>
        FarmTerrain(clock.Host, clock.Client, tree.Position, edit, creation, value =>
        {
            if (edit == NetEdit.Add) { WriteTree(value, tree, day); return; }
            value.Write(false);
            value.Block(w =>
            {
                if (tree.Kind == TreeKind.Wild)
                {
                    w.Fields(17, 1, 6);
                    w.Write(tree.Stage);
                    w.Write(tree.Tap != null);
                    return;
                }
                w.Fields(14, 1, 3, 4);
                w.Write(tree.Stage / 7);
                w.Write(Orchard.Days - tree.Stage);
                var fruit = FruitItems(tree, day);
                w.Write(fruit.Length);
                w.Write(true);
                w.Block(array => WriteItemArray(array, fruit, fruit.Length, clock));
            });
        });
}
