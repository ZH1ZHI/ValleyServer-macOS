using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Team field 35 contains both the cart's shared shelves and a farmer's
// personal daily limits. Only the server's purchase ledger grants stock.
internal sealed record ShopStockDelta(string Key, NetEdit Edit, NetVersion Creation,
    CartSelection? Cart = null, string? Tool = null, int? SmithRow = null)
{
    internal static string CartKey(int shelf) => shelf == 1 ? "Traveler/Global/RandomObjects" :
        FormattableString.Invariant($"Traveler/Global/RandomObjects{shelf}");

    internal static string ToolKey(long playerId, string tool) => tool switch
    {
        "milk-pail" => FormattableString.Invariant($"AnimalShop/{playerId}/(T)MilkPail"),
        "shears" => FormattableString.Invariant($"AnimalShop/{playerId}/(T)Shears"),
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    public static ShopStockDelta? Read(ref NetReader r, NetVersion clock, string location, long playerId)
    {
        if (!r.Fields(1).Has(0) || !NetDictionary.Single(ref r, out var edit) || edit == NetEdit.Remove) return null;
        string key = r.String(48);
        var created = r.Version();
        if (created.Host > clock.Host || created.Client > clock.Client) return null;
        if (location is "AnimalShop" or "Blacksmith")
        {
            // Each tool is a single, per-buyer purchase. No shared keys,
            // updates to existing entries or arbitrary stock counts.
            if (edit != NetEdit.Add || created.Client == 0 || r.Int32() != 0 || r.Count(0) != 0 || !r.Valid)
                return null;
            if (location == "Blacksmith")
            {
                string prefix = FormattableString.Invariant($"ClintUpgrade/{playerId}/ToolUpgrades");
                if (!key.StartsWith(prefix, StringComparison.Ordinal)) return null;
                int row = key[prefix.Length..] switch { "" => 1, "2" => 2, "3" => 3, "4" => 4, "5" => 5, _ => 0 };
                return row == 0 ? null : new(key, edit, created, SmithRow: row);
            }
            string? tool = key == ToolKey(playerId, "milk-pail") ? "milk-pail" :
                key == ToolKey(playerId, "shears") ? "shears" : null;
            return tool == null ? null : new(key, edit, created, Tool: tool);
        }
        if (location != "Forest") return null;
        int shelf = Enumerable.Range(1, 10).FirstOrDefault(i => CartKey(i) == key);
        if (shelf == 0) return null;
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
        return r.Valid && remaining is >= 0 and <= 4 ? new(key, edit, created, new(shelf, remaining)) : null;
    }
}

internal sealed class ShopStockBook
{
    private sealed record Entry(NetVersion Creation, int Remaining);
    private readonly Dictionary<string, Entry> known = new(StringComparer.Ordinal);

    public static IEnumerable<(string Key, int Remaining)> Rows(long playerId,
        ImmutableArray<CartSelection> cart, ImmutableArray<string> tools)
    {
        foreach (var item in cart) yield return (ShopStockDelta.CartKey(item.Shelf), item.Remaining);
        foreach (string tool in tools) yield return (ShopStockDelta.ToolKey(playerId, tool), 0);
    }

    public void Install(EntryWorldState state)
    {
        known.Clear();
        foreach (var row in Rows(state.PlayerId, state.Cart, state.PurchasedRanchTools))
            known.Add(row.Key, new(default, row.Remaining));
    }

    // Remember a local prediction only so it can be undone after a refusal.
    public bool Observe(ShopStockDelta edit)
    {
        int remaining = edit.Cart?.Remaining ?? 0;
        if (edit.Edit == NetEdit.Add)
            return known.TryAdd(edit.Key, new(edit.Creation, remaining));
        if (!known.TryGetValue(edit.Key, out var prior) || prior.Creation != edit.Creation) return false;
        known[edit.Key] = prior with { Remaining = remaining };
        return true;
    }

    public Action? Plan(NetChanges fields, PrivatePlayerState state, NetVersion clock)
    {
        if (known.Count == 0 && state.Cart.IsEmpty && state.PurchasedRanchTools.IsEmpty) return null;
        var current = Rows(state.PlayerId, state.Cart, state.PurchasedRanchTools).ToArray();
        var deleted = known.Where(p => !current.Any(item => item.Key == p.Key)).ToArray();
        var added = current.Where(item => !known.ContainsKey(item.Key)).ToArray();
        var changed = current.Where(item => known.TryGetValue(item.Key, out var before) &&
            before.Remaining != item.Remaining).ToArray();
        if (deleted.Length + added.Length + changed.Length == 0) return null;
        fields.Add(35, w =>
        {
            w.Fields(1, 0);
            w.Write7BitEncodedInt(added.Length + deleted.Length);
            foreach (var (slot, entry) in deleted)
            {
                w.Write(true); w.Write(slot); entry.Creation.Write(w);
            }
            foreach (var item in added)
            {
                w.Write(false); w.Write(item.Key); clock.Write(w); w.Write(item.Remaining);
            }
            w.Write7BitEncodedInt(changed.Length);
            foreach (var item in changed)
            {
                w.Write(item.Key); known[item.Key].Creation.Write(w);
                w.Block(b => b.Write(item.Remaining));
            }
        });
        return () =>
        {
            foreach (var (slot, _) in deleted) known.Remove(slot);
            foreach (var item in added) known[item.Key] = new(clock, item.Remaining);
            foreach (var item in changed)
                known[item.Key] = known[item.Key] with { Remaining = item.Remaining };
        };
    }
}
