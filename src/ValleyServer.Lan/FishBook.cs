using System.Globalization;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Farmer.caughtFish may send a dialogue timer (89) and a personal count (124)
// before the actual inventory edit. Parse them without accepting either value.
internal sealed record FishRecordDelta(int Number, NetVersion Creation, NetEdit Edit)
{
    public static FishRecordDelta? Read(ref NetReader reader, NetVersion clock)
    {
        if (!NetDictionary.Single(ref reader, out var edit) || edit == NetEdit.Remove) return null;
        string key = reader.String(6);
        var created = reader.Version();
        if (key.Length != 6 || !key.StartsWith("(O)", StringComparison.Ordinal) ||
            !int.TryParse(key.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
            !FishSpecies.ByNumber.ContainsKey(number) || created == default ||
            created.Host > clock.Host || created.Client > clock.Client) return null;
        if (edit == NetEdit.Add)
        {
            if (reader.Int32() != 2 || reader.Int32() != 1 || reader.Int32() is < 0 or > 200 ||
                reader.Count(0) != 0) return null;
        }
        else
        {
            var delta = reader.Block();
            var changed = delta.Fields(2);
            if (!changed.Has(0) || !changed.Only(0, 1) || delta.Int32() < 1 ||
                changed.Has(1) && delta.Int32() is < 0 or > 200 || !delta.End) return null;
        }
        return reader.Valid ? new(number, created, edit) : null;
    }
}

internal sealed class FishBook
{
    private sealed record Entry(NetVersion Creation, CollectionEntry? Value);
    private readonly Dictionary<int, Entry> known = [];

    // Remember the generation of a locally-created dictionary key, never its
    // predicted amount. A failed cast must remove the local key on correction.
    public bool Observe(FishRecordDelta edit) => edit.Edit == NetEdit.Add
        ? known.TryAdd(edit.Number, new(edit.Creation, null))
        : known.TryGetValue(edit.Number, out var entry) && entry.Creation == edit.Creation;

    public Action? Plan(NetChanges fields, PrivatePlayerState state, NetVersion clock, bool refresh, bool casting)
    {
        if (known.Count == 0 && state.Caught.IsEmpty) return null;
        List<(int Number, Entry Entry)>? structure = null, updates = null;
        foreach (var fish in FishSpecies.All)
        {
            var value = state.Caught.GetValueOrDefault(fish.ItemId);
            if (!known.TryGetValue(fish.Number, out var old))
            {
                if (value != null) (structure ??= []).Add((fish.Number, new(clock, value)));
            }
            else if (value == null)
            {
                if (!casting) (structure ??= []).Add((fish.Number, old with { Value = null }));
            }
            else if (refresh || old.Value != value)
                (updates ??= []).Add((fish.Number, old with { Value = value }));
        }
        if (structure == null && updates == null) return null;
        static void Record(BinaryWriter w, CollectionEntry value)
        {
            w.Write((int)Math.Min(int.MaxValue, value.Count));
            w.Write(value.BestFishSize);
        }
        fields.Add(124, w =>
        {
            w.Write7BitEncodedInt(structure?.Count ?? 0);
            if (structure != null)
                foreach (var (number, entry) in structure)
                {
                    w.Write(entry.Value == null);
                    w.Write(FormattableString.Invariant($"(O){number}"));
                    entry.Creation.Write(w);
                    if (entry.Value == null) continue;
                    w.Write(2);
                    Record(w, entry.Value);
                }
            w.Write7BitEncodedInt(updates?.Count ?? 0);
            if (updates != null)
                foreach (var (number, entry) in updates)
                {
                    w.Write(FormattableString.Invariant($"(O){number}"));
                    entry.Creation.Write(w);
                    w.Block(b => { b.Fields(2, 0, 1); Record(b, entry.Value!); });
                }
        });
        return () =>
        {
            if (structure != null)
                foreach (var (number, entry) in structure)
                    if (entry.Value == null) known.Remove(number);
                    else known[number] = entry;
            if (updates != null) foreach (var (number, entry) in updates) known[number] = entry;
        };
    }
}
