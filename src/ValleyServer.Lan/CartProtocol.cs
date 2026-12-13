using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// 1.6.15 stores global limited items under the offer's shelf name. The
// client sends the number left, not ownership, an item ID or an award.
internal sealed record CartDelta(CartSelection Selection, NetEdit Edit, NetVersion Creation)
{
    internal static string Key(int shelf) => shelf == 1 ? "Traveler/Global/RandomObjects" :
        FormattableString.Invariant($"Traveler/Global/RandomObjects{shelf}");

    public static CartDelta? Read(ref NetReader r, NetVersion clock)
    {
        if (!r.Fields(1).Has(0) || !NetDictionary.Single(ref r, out var edit) || edit == NetEdit.Remove) return null;
        string key = r.String(31);
        int shelf = Enumerable.Range(1, 10).FirstOrDefault(i => Key(i) == key);
        if (shelf == 0) return null;
        var created = r.Version();
        if (created.Host > clock.Host || created.Client > clock.Client) return null;
        int remaining;
        if (edit == NetEdit.Add)
        {
            remaining = r.Int32();
            if (created == default) return null;
            // Several clicks before the first sync dirty the newly added
            // counter. Netcode writes the final value twice, once inline and
            // once as an update. Treat only an identical echo as one edit.
            if (r.Count(1) == 1)
            {
                if (r.String(31) != key || r.Version() != created) return null;
                var echo = r.Block();
                if (echo.Int32() != remaining || !echo.End) return null;
            }
        }
        else
        {
            var block = r.Block();
            remaining = block.Int32();
            if (!block.End) return null;
        }
        return r.Valid && remaining is >= 0 and <= 4 ? new(new(shelf, remaining), edit, created) : null;
    }
}

internal sealed class CartBook
{
    private sealed record Entry(NetVersion Creation, int Remaining);
    private readonly Dictionary<int, Entry> known = [];

    public void Install(ImmutableArray<CartSelection> current)
    {
        known.Clear();
        foreach (var item in current) known.Add(item.Shelf, new(default, item.Remaining));
    }

    // Only for reconciling local predictions. The engine derives the real
    // quantity from the day's assortment and the committed purchase ledger.
    public bool Observe(CartDelta edit)
    {
        int slot = edit.Selection.Shelf;
        if (edit.Edit == NetEdit.Add)
            return known.TryAdd(slot, new(edit.Creation, edit.Selection.Remaining));
        if (!known.TryGetValue(slot, out var prior) || prior.Creation != edit.Creation) return false;
        known[slot] = prior with { Remaining = edit.Selection.Remaining };
        return true;
    }

    public Action? Plan(NetChanges fields, ImmutableArray<CartSelection> current, NetVersion clock)
    {
        if (known.Count == 0 && current.IsEmpty) return null;
        var deleted = known.Where(p => !current.Any(item => item.Shelf == p.Key)).ToArray();
        var added = current.Where(item => !known.ContainsKey(item.Shelf)).ToArray();
        var changed = current.Where(item => known.TryGetValue(item.Shelf, out var before) &&
            before.Remaining != item.Remaining).ToArray();
        if (deleted.Length + added.Length + changed.Length == 0) return null;
        fields.Add(35, w =>
        {
            w.Fields(1, 0);
            w.Write7BitEncodedInt(added.Length + deleted.Length);
            foreach (var (slot, entry) in deleted)
            {
                w.Write(true); w.Write(CartDelta.Key(slot)); entry.Creation.Write(w);
            }
            foreach (var item in added)
            {
                w.Write(false); w.Write(CartDelta.Key(item.Shelf)); clock.Write(w); w.Write(item.Remaining);
            }
            w.Write7BitEncodedInt(changed.Length);
            foreach (var item in changed)
            {
                w.Write(CartDelta.Key(item.Shelf)); known[item.Shelf].Creation.Write(w);
                w.Block(b => b.Write(item.Remaining));
            }
        });
        return () =>
        {
            foreach (var (slot, _) in deleted) known.Remove(slot);
            foreach (var item in added) known[item.Shelf] = new(clock, item.Remaining);
            foreach (var item in changed)
                known[item.Shelf] = known[item.Shelf] with { Remaining = item.Remaining };
        };
    }
}
