namespace ValleyServer.Lan;

internal enum NetEdit { Add, Remove, Update }

// In 1.6.15 the structural changes precede keyed, length-prefixed updates.
// Decode a single operation atomically until a domain opts into multi-operation transactions.
internal static class NetDictionary
{
    public static bool Single(ref NetReader reader, out NetEdit operation)
    {
        operation = default;
        if (reader.Count(1) == 1)
            operation = reader.Boolean() ? NetEdit.Remove : NetEdit.Add;
        else if (reader.Count(1) == 1) operation = NetEdit.Update;
        else return false;
        return reader.Valid;
    }

    public static void Edit(this BinaryWriter w, NetEdit operation, NetVersion version,
        Action<BinaryWriter> key, Action<BinaryWriter>? value = null)
    {
        bool update = operation == NetEdit.Update;
        w.Write7BitEncodedInt(update ? 0 : 1);
        if (update) w.Write7BitEncodedInt(1);
        else w.Write(operation == NetEdit.Remove);
        key(w);
        version.Write(w);
        switch (operation)
        {
            case NetEdit.Update: w.Block(value ?? throw new ArgumentNullException(nameof(value))); break;
            case NetEdit.Add: (value ?? throw new ArgumentNullException(nameof(value)))(w); break;
            case NetEdit.Remove: break;
            default: throw new ArgumentOutOfRangeException(nameof(operation));
        }
        if (!update) w.Write7BitEncodedInt(0);
    }
}
