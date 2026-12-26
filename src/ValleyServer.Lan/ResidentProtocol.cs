using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// A single dictionary insertion may be followed by an update to that same
// entry in the same frame. Consume both, but authorize at most one action.
internal sealed record ResidentDelta(string Name, NetVersion Creation, bool Insert, long? GiftDay)
{
    private static bool Date(ref NetReader reader, NetVersion clock, out long? day)
    {
        day = null;
        var version = reader.Version();
        if (!reader.Valid || version.Host > clock.Host || version.Client > clock.Client) return false;
        var type = reader.String(48);
        if (type.Length == 0) return reader.Valid;
        if (type != "StardewValley.WorldDate") return false;
        var date = new Calendar(reader.Int32(), reader.Int16(), reader.Int32(), 600);
        if (date.Year < 1 || date.Season is < 0 or > 3 || date.Day is < 1 or > 28) return false;
        day = date.DayId;
        return reader.Valid;
    }

    internal static ResidentDelta? Read(ref NetReader r, NetVersion clock)
    {
        bool add = r.Count(1) == 1;
        string? name = null;
        NetVersion creation = default;
        bool talked = false;
        int gifts = 0;
        long? day = null;
        if (add)
        {
            if (r.Boolean()) return null;
            name = r.String(48);
            creation = r.Version();
            if (r.Version() != default || r.String(48) != "StardewValley.Friendship") return null;
            r.Int32(); // Ignore any proposed friendship score.
            r.Int32();
            gifts = r.Int32();
            if (!Date(ref r, clock, out day)) return null;
            talked = r.Boolean();
            // No proposal, spouse or family edits can be sent through this path.
            if (r.Take(16).ContainsAnyExcept((byte)0)) return null;
        }
        if (r.Count(1) == 1)
        {
            string updated = r.String(48);
            var version = r.Version();
            if (add && (name != updated || version != creation)) return null;
            name = updated;
            creation = version;
            var entry = r.Block();
            if (entry.Boolean()) return null;
            var inner = entry.Block();
            var fields = inner.Fields(11);
            if (!entry.End || !fields.Only(0, 1, 2, 3, 4)) return null;
            if (fields.Has(0)) inner.Int32();
            if (fields.Has(1)) inner.Int32();
            if (fields.Has(2)) gifts = inner.Int32();
            if (fields.Has(3))
            {
                if (!inner.Boolean()) return null;
                var stamp = inner.Block();
                if (!Date(ref stamp, clock, out day) || !stamp.End) return null;
            }
            if (fields.Has(4)) talked = inner.Boolean();
            if (!inner.End) return null;
        }
        if (!r.Valid || string.IsNullOrEmpty(name) || creation == default ||
            creation.Host > clock.Host || creation.Client > clock.Client) return null;
        if (gifts == 1 && day != null) return new(name, creation, add, day);
        return gifts == 0 && talked ? new(name, creation, add, null) : null;
    }
}

internal sealed class ResidentBook
{
    // Only the owner receives this dictionary. Remember the owner's creation
    // clock when they met the NPC locally before our reply.
    private readonly Dictionary<string, NetVersion> entries = new(StringComparer.Ordinal);
    public bool Accept(ResidentDelta edit) => edit.Insert
        ? entries.TryAdd(edit.Name, edit.Creation)
        : entries.TryGetValue(edit.Name, out var created) && created == edit.Creation;

    private static void WriteDate(BinaryWriter w, long day, NetVersion clock)
    {
        if (day == 0) { w.Write((short)0); return; }
        clock.Write(w);
        w.Write("StardewValley.WorldDate");
        w.Write(checked((int)((day - 1) / 112 + 1)));
        w.Write((short)((day - 1) / 28 % 4));
        w.Write((int)((day - 1) % 28 + 1));
    }

    private static void Write(BinaryWriter w, ResidentFriendship state, NetVersion clock, bool add)
    {
        if (add) { w.Write((byte)0); w.Write("StardewValley.Friendship"); }
        else w.Fields(11, 0, 1, 2, 3, 4);
        w.Write(ResidentProfile.Find(state.Name)?.ClientPoints(state.Points) ?? state.Points);
        w.Write(state.GiftsThisWeek);
        w.Write(state.Gifted ? 1 : 0);
        if (add) WriteDate(w, state.LastGiftDay, clock);
        else
        {
            w.Write(true);
            w.Block(d => WriteDate(d, state.LastGiftDay, clock));
        }
        w.Write(state.Talked);
        if (add) w.Write(new byte[16]);
    }

    public Action? Plan(NetChanges fields, PrivatePlayerState state, NetVersion clock, bool refresh)
    {
        var list = state.Friendships;
        if (list.IsEmpty && entries.Count == 0) return null;
        var remove = entries.Keys.Where(name => !list.Any(f => f.Name == name)).ToArray();
        var add = list.Where(f => !entries.ContainsKey(f.Name)).ToArray();
        var update = refresh ? list.Where(f => entries.ContainsKey(f.Name)).ToArray() : [];
        if (add.Length + remove.Length + update.Length == 0) return null;
        fields.Add(76, w =>
        {
            w.Write7BitEncodedInt(remove.Length + add.Length);
            foreach (var name in remove)
            {
                w.Write(true); w.Write(name); entries[name].Write(w);
            }
            foreach (var value in add)
            {
                w.Write(false); w.Write(value.Name); clock.Write(w);
                Write(w, value, clock, true);
            }
            w.Write7BitEncodedInt(update.Length);
            foreach (var value in update)
            {
                w.Write(value.Name); entries[value.Name].Write(w);
                w.Block(entry =>
                {
                    entry.Write(false);
                    entry.Block(b => Write(b, value, clock, false));
                });
            }
        });
        return () =>
        {
            foreach (var name in remove) entries.Remove(name);
            foreach (var value in add) entries[value.Name] = clock;
        };
    }
}
