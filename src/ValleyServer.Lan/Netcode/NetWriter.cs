namespace ValleyServer.Lan;

// A separate two-peer root is created for each viewer. Host here is the root's owner.
// Dictionary entries from a full baseline have the empty version.
internal readonly record struct NetVersion(uint Host, uint Client)
{
    public void Write(BinaryWriter writer, bool root = false)
    {
        if (this == default && !root) { writer.Write((byte)0); return; }
        writer.Write((byte)2);
        writer.Write(Host);
        writer.Write(Client);
    }
}

internal static class NetWriter
{
    public static void Block(this BinaryWriter w, Action<BinaryWriter> write)
    {
        long mark = w.BaseStream.Position;
        w.Write(0);
        write(w);
        long end = w.BaseStream.Position;
        w.BaseStream.Position = mark;
        w.Write(checked((int)(end - mark - sizeof(int))));
        w.BaseStream.Position = end;
    }

    public static void Fields(this BinaryWriter w, int count, params ReadOnlySpan<int> indices)
    {
        // Counts come from a local schema, never a packet.
        if (count is <= 0 or > 4096) throw new ArgumentOutOfRangeException(nameof(count));
        Span<byte> mask = stackalloc byte[(count + 7) / 8];
        mask.Clear();
        int previous = -1;
        foreach (int index in indices)
        {
            if (index <= previous || index >= count)
                throw new ArgumentException("Field indices must be unique, ascending and in range.", nameof(indices));
            mask[index / 8] |= (byte)(1 << (index & 7));
            previous = index;
        }
        w.Write7BitEncodedInt(count);
        w.Write(mask);
    }

    public static void Root(this BinaryWriter w, NetVersion version, Action<BinaryWriter> writeFields)
    {
        version.Write(w, root: true);
        w.Write((byte)0);
        w.Block(writeFields);
    }
}

// Field indices depend on the client build, including fields which are not projected.
internal static class NetSchema
{
    public const int Farmer = 158;
    public const int Farm = 51;
    public const int Building = 27;
    public const int Cabin = 53;
    public const int AnimalHouse = 46;
    public const int FarmAnimal = 47;
    public const int Sign = 44;
    public const int Fence = 47;
    public const int World = 56;
    public const int Team = 77;
    public const int Position = 3;
    public const int LocationRef = 2;
    public const int HoeDirt = 6;
}

// NetFields are positional, so the mask and the encoded values must use the same order.
internal sealed class NetChanges(int count)
{
    private readonly SortedDictionary<int, Action<BinaryWriter>> values = new();
    public bool Empty => values.Count == 0;

    public void Add(int index, Action<BinaryWriter> write) => values.Add(index, write);

    public void Write(BinaryWriter w)
    {
        w.Fields(count, values.Keys.ToArray());
        foreach (var action in values.Values) action(w);
    }
}
