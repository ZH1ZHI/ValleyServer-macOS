namespace ValleyServer.Lan;

// Interior objects live inside Farm.buildings[id].indoors. Only the outer root
// owns a clock. The nested references must point to the advertised building.
internal readonly record struct FarmScene(Guid? CabinId = null)
{
    public string Location => CabinId.HasValue ? "Cabin" : "Farm";

    public static Guid BuildingId(Guid world, bool cabin)
    {
        string key = cabin ? "shared-cabin" : "shipping-bin";
        return new Guid(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{world:N}/{key}")).AsSpan(0, 16));
    }

    public bool Read(ReadOnlySpan<byte> frame, long player, out NetReader reader, out NetMask fields, out NetVersion clock)
    {
        reader = NetReader.Frame(frame, 6, player, out _);
        fields = default;
        clock = default;
        if (reader.Boolean() || !reader.Match("Farm"u8)) return false;
        fields = reader.Root(NetSchema.Farm, out clock);
        if (CabinId is not Guid expected) return reader.Valid;
        if (!fields.Has(39) || !fields.Only(39) || !NetDictionary.Single(ref reader, out var operation) ||
            operation != NetEdit.Update || reader.Take(16) is not { Length: 16 } key || new Guid(key) != expected ||
            reader.Version() != default) return false;
        var entry = reader.Block();
        if (!reader.End || entry.Boolean()) return false;
        var building = entry.Block();
        var changed = building.Fields(NetSchema.Building);
        if (!entry.End || !changed.Has(1) || !changed.Only(1) || building.Boolean()) return false;
        reader = building.Block();
        fields = reader.Fields(NetSchema.Cabin);
        return building.End && reader.Valid;
    }

    public void Write(BinaryWriter w, NetVersion clock, Action<BinaryWriter, int> body)
    {
        var id = CabinId;
        w.Write(false);
        w.Write("Farm");
        w.Root(clock, root =>
        {
            if (id is not Guid key)
            {
                body(root, NetSchema.Farm);
                return;
            }
            root.Fields(NetSchema.Farm, 39);
            root.Edit(NetEdit.Update, default, k => k.Write(key.ToByteArray()), entry =>
            {
                entry.Write(false);
                entry.Block(building =>
                {
                    building.Fields(NetSchema.Building, 1);
                    building.Write(false);
                    building.Block(inside => body(inside, NetSchema.Cabin));
                });
            });
        });
    }
}
