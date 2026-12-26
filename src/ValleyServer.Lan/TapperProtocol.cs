using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// The wire has two dictionaries on the same tile. The engine has one owner:
// the tree. The tapper is an attachment, never a second placeable object.
internal sealed record TapperView(Guid Id, Position Tile, int Minutes, ItemStack Output)
{
    public bool Ready => Minutes == 0;
    public static TapperView At(TreeState tree, long day)
    {
        var tap = tree.Tap!;
        return new(tap.Id, tree.Position, 1440 * tap.Remaining(tree.SeedId, day),
            new(Woodlot.Seeds[tree.SeedId].Product, 1));
    }
}

internal static partial class LobbyProtocol
{
    private static void WriteTapper(BinaryWriter w, TapperView tap) =>
        WriteObjectAt(w, new(tap.Id.ToString("N"), "Farm", tap.Tile, new("tapper", 1)), tap: tap);

    internal static byte[] TapperUpdate(TapperView tap, TapperView? previous, NetEdit edit,
        NetVersion clock, NetVersion creation) => Frame(6, w =>
    {
        w.Write(false);
        w.Write("Farm");
        w.Root(clock, root =>
        {
            root.Fields(NetSchema.Farm, 16);
            root.Edit(edit, creation, key =>
            {
                key.Write((float)tap.Tile.X); key.Write((float)tap.Tile.Y);
            }, value =>
            {
                if (edit == NetEdit.Add) { WriteTapper(value, tap); return; }
                value.Write(false);
                value.Block(body =>
                {
                    body.Fields(42, 26, 27, 30, 33);
                    body.Write(tap.Ready);
                    body.Write(tap.Ready);
                    ReplaceItem(body, tap.Output, clock);
                    body.Write(tap.Minutes - previous!.Minutes);
                });
            });
        });
    }, HostId);
}
