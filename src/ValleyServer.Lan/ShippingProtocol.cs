using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Each bin is an ordered list. An original client can append one stack or
// undo its last shipment. It never chooses the owner, unit price or payout.
internal sealed record ShippingDelta(NetVersion Clock, int Index, ItemHint? Deposit)
{
    internal const int Limit = 36;
    internal const int Capacity = 40;

    public static ShippingDelta? Read(ReadOnlySpan<byte> frame, long player) => Read(frame, player, out _);

    // A well-framed, unsupported prediction (e.g. a 37th stack) still needs
    // correction on the sender. Never synthesize an operation from its contents.
    public static ShippingDelta? Read(ReadOnlySpan<byte> frame, long player, out NetVersion? prediction)
    {
        prediction = null;
        var r = NetReader.Frame(frame, 6, player, out _);
        if (r.Boolean() || !r.Match("Farm"u8)) return null;
        var mask = r.Root(NetSchema.Farm, out var clock);
        if (clock.Client == 0 || !mask.Has(44) || !mask.Only(22, 44)) return null;
        if (mask.Has(22) && !LocationDelta.SkipAudio(ref r)) return null;
        var result = ReadBin(ref r, clock);
        if (!r.End) return null;
        prediction = clock;
        return result;
    }

    public static ShippingDelta? ReadBin(ref NetReader r, NetVersion clock)
    {
        bool replace = r.Boolean();
        var list = r.Block();
        if (replace) return null;
        var items = new InventoryDelta();
        if (!items.ReadList(ref list, clock, false, Capacity) || items.Counts.Count != 0 ||
            items.Replaced.Count != 1 || items.Size is not int size) return null;
        var (slot, item) = items.Replaced.Single();
        return slot < Limit && (item == null ? slot == size : slot == size - 1)
            ? new(clock, slot, item) : null;
    }
}

internal static partial class LobbyProtocol
{
    // Sending a bounded, preallocated array keeps the field mask stable when
    // clients cross the first 10-slot boundary or undo a previous deposit.
    private static void WriteShipping(BinaryWriter w, ShippingState shipping, NetVersion version)
    {
        version.Write(w);
        w.Write("StardewValley.Inventories.Inventory");
        var slots = shipping.Pending.Take(ShippingDelta.Limit).Select(e => e.Item).ToArray();
        WriteItemList(w, slots, slots.Length, version, ShippingDelta.Capacity);
    }

    internal static byte[] ShippingUpdate(ShippingState state, NetVersion version) => Frame(6, w =>
    {
        w.Write(false);
        w.Write("Farm");
        w.Root(version, fields =>
        {
            fields.Fields(NetSchema.Farm, 44);
            fields.Write(true);
            fields.Block(b => WriteShipping(b, state, version));
        });
    }, HostId);
}
