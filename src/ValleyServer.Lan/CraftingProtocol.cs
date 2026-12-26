using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Clients report an absolute number crafted for an existing dictionary key.
// A key added by a client never teaches a recipe or authorizes an output.
internal sealed record CraftDelta(string Name, NetVersion Creation, NetEdit Edit, int Total)
{
    public static CraftDelta? Read(ref NetReader r, NetVersion clock)
    {
        if (!NetDictionary.Single(ref r, out var edit)) return null;
        string name = r.String(64);
        var created = r.Version();
        if (name.Length == 0 || created.Host > clock.Host || created.Client > clock.Client) return null;
        int count = 0;
        if (edit == NetEdit.Update)
        {
            var entry = r.Block();
            count = entry.Int32();
            if (!entry.End) return null;
        }
        else
        {
            if (edit == NetEdit.Add) count = r.Int32();
            if (r.Count(0) != 0) return null;
        }
        return r.Valid ? new(name, created, edit, count) : null;
    }
}

internal sealed class CraftBook
{
    private static readonly Dictionary<string, RecipeDefinition> Mapped = new(StringComparer.Ordinal)
    {
        ["Wood Fence"] = Recipe("wood-fence"),
        ["Gate"] = Recipe("wood-gate"),
        ["Wood Sign"] = Recipe("wood-sign"),
        ["Chest"] = Recipe("wood-chest")
    };

    private static RecipeDefinition Recipe(string id) => CraftingRecipes.All.Single(r => r.Id == id);
    public static ImmutableArray<string> Defaults { get; } = Mapped.Values.Select(r => r.Id).ToImmutableArray();

    static CraftBook()
    {
        Mapped.Add("Tapper", Recipe("tapper"));
        foreach (var machine in Workshop.Machines) Mapped.Add(machine.Name, Recipe(machine.Key));
    }

    internal static bool Available(PrivatePlayerState state, RecipeDefinition recipe)
    {
        if (state.KnownRecipes.Contains(recipe.Id)) return true;
        if (recipe.Skill is not { } skill || recipe.Id != "tapper" && !Workshop.ByItem.ContainsKey(recipe.Output.DefinitionId)) return false;
        if (recipe.Id == "furnace") return state.Backpack.Slots.Any(s => s?.DefinitionId == "ore");
        return state.Skills[skill].Level >= recipe.Level;
    }

    private sealed record Entry(NetVersion Creation, int Total);
    private readonly Dictionary<string, Entry> sent = new(StringComparer.Ordinal);

    // A refresh updates the values without disturbing the generation of a key
    // that the client still holds. Publish the new versions only after enqueue.
    public Action? Plan(NetChanges fields, PrivatePlayerState state, NetVersion clock, bool refresh)
    {
        List<(string Name, Entry Value)>? add = null, update = null;
        foreach (var (name, recipe) in Mapped)
        {
            if (!Available(state, recipe) && !sent.ContainsKey(name)) continue;
            int total = (int)Math.Min(int.MaxValue, state.Crafted.GetValueOrDefault(recipe.Output.DefinitionId)?.Count ?? 0);
            if (!sent.TryGetValue(name, out var before)) (add ??= []).Add((name, new(clock, total)));
            else if (refresh || before.Total != total) (update ??= []).Add((name, new(before.Creation, total)));
        }
        if (add == null && update == null) return null;
        fields.Add(88, w =>
        {
            w.Write7BitEncodedInt(add?.Count ?? 0);
            if (add != null)
                foreach (var (name, entry) in add)
                {
                    w.Write(false); w.Write(name); entry.Creation.Write(w); w.Write(entry.Total);
                }
            w.Write7BitEncodedInt(update?.Count ?? 0);
            if (update != null)
                foreach (var (name, entry) in update)
                {
                    w.Write(name); entry.Creation.Write(w); w.Block(b => b.Write(entry.Total));
                }
        });
        return () =>
        {
            if (add != null) foreach (var item in add) sent[item.Name] = item.Value;
            if (update != null) foreach (var item in update) sent[item.Name] = item.Value;
        };
    }

    public RecipeDefinition? Request(CraftDelta input, out int count)
    {
        count = 0;
        if (!sent.TryGetValue(input.Name, out var prior)) return null;
        if (input.Edit != NetEdit.Update)
        {
            if (input.Edit == NetEdit.Add || prior.Creation == input.Creation) sent.Remove(input.Name);
            return null;
        }
        long increment = (long)input.Total - prior.Total;
        if (prior.Creation != input.Creation || increment is < 1 or > 99) return null;
        count = (int)increment;
        return Mapped[input.Name];
    }

    // The displayed result can be on the crafting cursor or already packed.
    // Validate any predicted changes, then let the engine allocate real slots.
    public static bool Matches(InventoryState bag, InventoryDelta? input, ItemHint[] costs, ItemHint output, bool paidHint)
    {
        if (input == null) return true;
        if (input.Worn.Count != 0 || input.Size is { } size && size != LobbyProtocol.SlotCount(bag)) return false;
        var spent = costs.ToDictionary(c => c with { Quantity = 1 }, _ => 0L);
        long produced = 0;
        bool Tally(ItemHint? item, int sign)
        {
            if (item == null) return true;
            var unit = item with { Quantity = 1 };
            if (spent.ContainsKey(unit)) spent[unit] -= (long)sign * item.Quantity;
            else if (unit == output with { Quantity = 1 }) produced += (long)sign * item.Quantity;
            else return false;
            return true;
        }
        foreach (int index in input.Replaced.Keys.Concat(input.Counts.Keys))
        {
            if (index < 0 || index >= Math.Min(bag.Slots.Length, LobbyProtocol.SlotCount(bag))) return false;
            var before = ItemHint.From(bag.Slots[index]);
            ItemHint? after;
            if (input.Counts.TryGetValue(index, out var quantity))
            {
                if (before == null || quantity <= 0 || input.Replaced.ContainsKey(index)) return false;
                after = before with { Quantity = quantity };
            }
            else after = input.Replaced[index];
            if (after == before) continue;
            if (!Tally(before, -1) || !Tally(after, 1)) return false;
        }
        return Tally(input.Cursor, 1) && costs.All(cost => spent[cost with { Quantity = 1 }] == (paidHint ? 0 : cost.Quantity)) &&
            (produced == 0 || produced == output.Quantity);
    }
}
