using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed record CenterLock(NetVersion Clock, int Room, bool Acquire)
{
    internal static CenterLock? Read(ReadOnlySpan<byte> packet, long id)
    {
        var r = NetReader.Frame(packet, 6, id, out _);
        if (r.Boolean() || r.String(32) != "CommunityCenter") return null;
        var mask = r.Root(60, out var version);
        if (version.Client == 0) return null;
        for (int room = 0; room < 6; room++)
        {
            int index = 53 + room;
            if (!mask.Has(index)) continue;
            if (!mask.Only(20, 47, index)) return null;
            bool added = false;
            if (mask.Has(20) && !SkipAnimations(ref r, room, out added)) return null;
            if (mask.Has(47)) r.UInt32(); // newJunimoNoteCheckEvent, absent for Vault payments
            var fields = r.Fields(2);
            if (fields.Has(1) && !fields.Has(0))
            {
                if (added || mask.Has(47) || r.Count(1) != 1) return null;
                r.UInt32();
                return r.Int64() == id && r.End ? new(version, room, true) : null;
            }
            return fields.Has(0) && !fields.Has(1) && r.Int64() == -1 && r.End ? new(version, room, false) : null;
        }
        return null;
    }

    // The last menu click can create a Junimo, update it, check for new
    // notes and release the lock in one location delta. Only the release is
    // actionable. The server never spawns or relays the client's character.
    private static bool SkipAnimations(ref NetReader r, int room, out bool added)
    {
        added = r.Count(1) == 1;
        if (added)
        {
            if (r.Boolean()) return false; // one addition, no removal
            r.Take(16);
            if (r.Version().Client == 0 || r.Boolean() ||
                !r.Match("StardewValley.Characters.Junimo"u8)) return false;
            // 1.6.15 writes a full, unframed Junimo state. Its room number
            // follows 356 bytes of character and animation data.
            r.Take(356);
            if (r.Int32() != room) return false;
            r.Take(58);
        }
        int edits = r.Count(16);
        for (int i = 0; i < edits; i++) { r.Take(16); r.Version(); r.Block(); }
        return r.Valid;
    }
}

internal static partial class LobbyProtocol
{
    internal static byte[] CenterOwner(NetVersion clock, int room, long owner) => Frame(6, w =>
    {
        w.Write(false); w.Write("CommunityCenter");
        w.Root(clock, fields =>
        {
            fields.Fields(60, 53 + room);
            fields.Fields(2, 0);
            fields.Write(owner);
        });
    }, HostId);
}

// The stock client changes a boolean array and may also toggle the reward
// flag. Neither of those hints can supply an item, a price or a reward.
internal sealed record CenterOffering(NetVersion Clock, StandardBundle Bundle, ulong Bits)
{
    internal static CenterOffering? Read(ReadOnlySpan<byte> packet, long player)
    {
        var r = NetReader.Frame(packet, 12, player, out _);
        var root = r.Root(NetSchema.World, out var version);
        if (version.Client == 0 || !root.Only(17, 23, 24) || !root.Has(23) ||
            root.Has(17) && !SkipIslandWeather(ref r) ||
            !NetDictionary.Single(ref r, out var edit) || edit != NetEdit.Update ||
            StandardBundles.Find(r.Int32()) is not { } bundle || r.Version() != default) return null;
        var values = r.Block();
        int n = Length(bundle);
        var changed = values.Fields(n);
        ulong ones = 0;
        for (int i = 0; i < n; i++)
            if (changed.Has(i) && values.Boolean()) ones |= 1UL << i;
        if (!values.End || ones == 0) return null;
        if (root.Has(24))
        {
            if (!NetDictionary.Single(ref r, out var reward) || reward != NetEdit.Update ||
                r.Int32() != bundle.Id || r.Version() != default) return null;
            var prize = r.Block();
            prize.Boolean();
            if (!prize.End) return null;
        }
        return r.End ? new(version, bundle, ones) : null;
    }

    // The vanilla client may lazily add Island weather in the very same
    // NetWorldState update as the first deposit. Discard that one entry and
    // its bounded delta. No client-provided weather is forwarded or applied.
    private static bool SkipIslandWeather(ref NetReader r)
    {
        if (r.Count(1) != 1 || r.Boolean() || !r.Match("Island"u8)) return false;
        var created = r.Version();
        if (created.Client == 0 || r.Boolean() || !r.Match("StardewValley.Network.LocationWeather"u8)) return false;
        for (int i = 0; i < 2; i++)
            if (r.Boolean()) r.String(32);
        for (int i = 0; i < 5; i++) r.Boolean();
        r.Int32();
        if (r.Count(1) == 1)
        {
            if (!r.Match("Island"u8) || r.Version() != created) return false;
            var delta = r.Block();
            if (!delta.Valid || delta.Left > 256) return false;
        }
        return r.Valid;
    }

    // NetBundles reserves one bit for each ingredient token, including count and quality.
    internal static int Length(StandardBundle bundle) => Math.Max(1, bundle.Items.Length) * 3;
}

internal static partial class LobbyProtocol
{
    private static void WriteOfferings(BinaryWriter w, RestorationState progress)
    {
        w.Write(StandardBundles.All.Length);
        foreach (var bundle in StandardBundles.All)
        {
            w.Write(bundle.Id); w.Write((byte)0);
            w.Write(CenterOffering.Length(bundle));
            WriteSlots(w, bundle, progress);
        }
        w.Write(StandardBundles.All.Length);
        foreach (var bundle in StandardBundles.All)
        {
            w.Write(bundle.Id); w.Write((byte)0); w.Write(false);
        }
        // Empty data tells 1.6.15 to load its own localized standard definitions.
        w.Write(0);
    }

    private static void WriteSlots(BinaryWriter w, StandardBundle bundle, RestorationState progress)
    {
        bool done = bundle.Price == 0 && progress.Completed(bundle.Id);
        var filled = progress.Slots.GetValueOrDefault(bundle.Id, []);
        for (int i = 0; i < CenterOffering.Length(bundle); i++)
            w.Write(done || filled.Contains(i));
    }

    internal static byte[] BundleProgress(NetVersion clock, StandardBundle bundle, RestorationState progress) =>
        Frame(12, w => w.Root(clock, fields =>
        {
            fields.Fields(NetSchema.World, 23, 24);
            fields.Edit(NetEdit.Update, default, key => key.Write(bundle.Id), values =>
            {
                int n = CenterOffering.Length(bundle);
                values.Fields(n, Enumerable.Range(0, n).ToArray());
                WriteSlots(values, bundle, progress);
            });
            fields.Edit(NetEdit.Update, default, key => key.Write(bundle.Id), value => value.Write(false));
        }), HostId);

    internal static byte[] CenterRoom(NetVersion clock, int room) => Frame(6, w =>
    {
        w.Write(false); w.Write("CommunityCenter");
        w.Root(clock, fields =>
        {
            fields.Fields(60, 45);
            fields.Fields(6, room); fields.Write(true);
        });
    }, HostId);
}
