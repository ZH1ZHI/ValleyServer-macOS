using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace ValleyServer.Lan;

// Never advance past a declared boundary. A failed read poisons the whole cursor,
// including cases where the default value of the requested type would be valid.
internal ref struct NetReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private ReadOnlySpan<byte> remaining;
    public bool Valid { get; private set; }
    public readonly bool End => Valid && remaining.IsEmpty;
    public readonly int Left => remaining.Length;

    public NetReader(ReadOnlySpan<byte> data)
    {
        remaining = data;
        Valid = true;
    }

    public static NetReader Frame(ReadOnlySpan<byte> packet, byte type, long? expectedSender, out long sender)
    {
        var r = new NetReader(packet);
        byte kind = r.Byte();
        sender = r.Int64();
        int length = r.Int32();
        return r.Valid && packet.Length <= LobbyProtocol.MaxPacket && type == kind &&
            (!expectedSender.HasValue || expectedSender.Value == sender) && length == r.Left ? r : default;
    }

    public ReadOnlySpan<byte> Take(int n)
    {
        if (!Valid || (uint)n > (uint)remaining.Length)
        {
            this = default;
            return [];
        }
        var bytes = remaining[..n];
        remaining = remaining[n..];
        return bytes;
    }

    public byte Byte() => Take(1) is [var b] ? b : (byte)0;

    public bool Boolean()
    {
        byte value = Byte();
        if (value > 1) this = default;
        return value == 1;
    }

    public short Int16() => BinaryPrimitives.TryReadInt16LittleEndian(Take(2), out var n) ? n : default;
    public int Int32() => BinaryPrimitives.TryReadInt32LittleEndian(Take(4), out var n) ? n : default;
    public uint UInt32() => BinaryPrimitives.TryReadUInt32LittleEndian(Take(4), out var n) ? n : default;
    public long Int64() => BinaryPrimitives.TryReadInt64LittleEndian(Take(8), out var n) ? n : default;

    public float Single()
    {
        float n = BitConverter.Int32BitsToSingle(Int32());
        if (!float.IsFinite(n)) this = default;
        return n;
    }

    // Canonical nonnegative 7-bit integers only. Bound the value before using it as a size.
    public int Count(int maximum)
    {
        uint value = 0;
        for (int shift = 0; shift <= 28; shift += 7)
        {
            byte b = Byte();
            if (!Valid || (shift != 0 && b == 0) || (shift == 28 && b > 7)) break;
            value |= (uint)(b & 0x7f) << shift;
            if (value > maximum) break;
            if (b < 128) return (int)value;
        }
        this = default;
        return 0;
    }

    public bool Match(ReadOnlySpan<byte> expected)
    {
        var bytes = Take(Count(expected.Length));
        if (!bytes.SequenceEqual(expected)) this = default;
        return Valid;
    }

    public string String(int maxBytes)
    {
        var bytes = Take(Count(maxBytes));
        if (!Valid) return string.Empty;
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { this = default; return string.Empty; }
    }

    public NetReader Block()
    {
        var bytes = Take(Int32());
        return Valid ? new NetReader(bytes) : default;
    }

    public NetVersion Version(bool root = false)
    {
        byte count = Byte();
        if (count == 0 && !root) return default;
        if (count != 2) { this = default; return default; }
        return new(UInt32(), UInt32());
    }

    public NetMask Fields(int count)
    {
        if (Count(count) != count) { this = default; return default; }
        var bytes = Take((count + 7) / 8);
        int bits = count % 8;
        if (!Valid || (bits > 0 && bytes[^1] >> bits != 0))
        {
            this = default;
            return default;
        }
        return new NetMask(bytes);
    }

    // A root delta updates an existing NetRef. Replacing a root from the network is never permitted.
    public NetMask Root(int count, out NetVersion version)
    {
        version = Version(root: true);
        byte replacement = Byte();
        int size = Int32();
        if (replacement != 0 || size != Left) { this = default; return default; }
        return Fields(count);
    }
}

internal readonly ref struct NetMask(ReadOnlySpan<byte> bytes)
{
    private readonly ReadOnlySpan<byte> mask = bytes;
    public bool Has(int index) => (uint)index < (uint)mask.Length * 8 && (mask[index / 8] & 1 << (index & 7)) != 0;

    public bool Only(params ReadOnlySpan<int> allowed)
    {
        if (mask.IsEmpty) return false;
        for (int i = 0; i < mask.Length; i++)
        {
            uint bits = mask[i];
            while (bits != 0)
            {
                if (!allowed.Contains(i * 8 + BitOperations.TrailingZeroCount(bits))) return false;
                bits &= bits - 1;
            }
        }
        return true;
    }
}
