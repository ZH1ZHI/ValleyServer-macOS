using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal enum GiftEdit { Offer, Accept, Reject, Cancel, Confirm, Remove }

// Team field 2 is a dictionary keyed by the sender, not by the recipient.
// A key can be reused. Every response is bound to the entry's creation version.
internal sealed record GiftDelta(NetVersion Clock, NetVersion Creation, long Sender, GiftEdit Edit,
    long Recipient = 0, ItemHint? Item = null)
{
    public static GiftDelta? Read(ReadOnlySpan<byte> frame, long player)
    {
        var r = NetReader.Frame(frame, 13, player, out _);
        var mask = r.Root(NetSchema.Team, out var clock);
        if (!mask.Has(2) || !mask.Only(2) || clock.Client == 0 || !NetDictionary.Single(ref r, out var edit))
            return null;
        long sender = r.Int64();
        var created = r.Version();
        if (sender <= 0 || created == default || created.Host > clock.Host || created.Client > clock.Client) return null;
        if (edit == NetEdit.Add)
        {
            if (sender != player || created.Client == 0 || r.Version() != default ||
                !r.Match("StardewValley.Proposal"u8) || !r.Boolean() || r.Int64() != sender || !r.Boolean()) return null;
            long recipient = r.Int64();
            if (recipient <= 0 || recipient == sender || r.Int16() != 0 || r.Int16() != 0 || r.Boolean() ||
                !LobbyProtocol.ReadInlineObject(ref r, out var item) || r.Boolean() || r.Boolean() ||
                r.Count(0) != 0 || !r.End) return null;
            return new(clock, created, sender, GiftEdit.Offer, recipient, item);
        }
        if (edit == NetEdit.Remove)
            return sender == player && r.Count(0) == 0 && r.End ? new(clock, created, sender, GiftEdit.Remove) : null;

        var reference = r.Block();
        if (!r.End || reference.Boolean()) return null;
        var update = reference.Block();
        if (!reference.End) return null;
        var fields = update.Fields(8);
        if (fields.Has(6) && fields.Only(6))
            return sender == player && update.Boolean() && update.End ? new(clock, created, sender, GiftEdit.Cancel) : null;
        if (sender == player || !fields.Has(3) || !fields.Only(3, 4)) return null;
        int reply = update.Int16();
        if (fields.Has(4) && update.Boolean()) update.String(128); // Never forward client-selected text or resource paths.
        return update.End && reply is 1 or 2
            ? new(clock, created, sender, reply == 2 ? GiftEdit.Accept : GiftEdit.Reject) : null;
    }
}

internal static partial class LobbyProtocol
{
    internal static byte[] GiftOffer(NetVersion clock, long sender, long recipient, ItemStack item) =>
        GiftChange(clock, clock, sender, NetEdit.Add, w =>
        {
            Reference(w, "StardewValley.Proposal");
            w.Write(true); w.Write(sender);
            w.Write(true); w.Write(recipient);
            w.Write((short)0); w.Write((short)0); w.Write(false);
            WriteItem(w, item, default);
            w.Write(false); w.Write(false);
        });

    internal static byte[] GiftReply(NetVersion clock, NetVersion created, long sender, GiftEdit result) =>
        GiftChange(clock, created, sender, NetEdit.Update, entry =>
        {
            entry.Write(false);
            entry.Block(p =>
            {
                if (result is GiftEdit.Confirm or GiftEdit.Cancel)
                {
                    p.Fields(8, result == GiftEdit.Confirm ? 7 : 6);
                    p.Write(true);
                }
                else
                {
                    p.Fields(8, 3);
                    p.Write((short)(result == GiftEdit.Accept ? 2 : 1));
                }
            });
        });

    internal static byte[] GiftRemoval(NetVersion clock, NetVersion created, long sender) =>
        GiftChange(clock, created, sender, NetEdit.Remove, null);

    private static byte[] GiftChange(NetVersion clock, NetVersion created, long sender, NetEdit edit,
        Action<BinaryWriter>? write) => Frame(13, w => w.Root(clock, fields =>
    {
        fields.Fields(NetSchema.Team, 2);
        fields.Edit(edit, created, key => key.Write(sender), write);
    }), HostId);
}
