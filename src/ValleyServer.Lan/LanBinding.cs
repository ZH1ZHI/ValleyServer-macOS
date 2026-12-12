using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ValleyServer.Lan;

// Default to the loopback socket. A network listener is an explicit choice
// of one local interface. The protocol has no platform identity check.
internal sealed class LanBinding
{
    public static LanBinding Local { get; } = new(IPAddress.Loopback, 8);
    public IPAddress Address { get; }
    private readonly uint mask;
    private readonly uint network;

    private LanBinding(IPAddress address, int prefix)
    {
        Address = address;
        mask = uint.MaxValue << (32 - prefix);
        network = Number(address) & mask;
    }

    private static uint Number(IPAddress address)
    {
        Span<byte> bytes = stackalloc byte[4];
        if (!address.TryWriteBytes(bytes, out _)) throw new ArgumentException("Expected IPv4.");
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        uint value = Number(ip);
        return value >> 24 == 10 || value >> 20 == 0xac1 || value >> 16 == 0xc0a8;
    }

    public static LanBinding Resolve(string value)
    {
        if (value == IPAddress.Loopback.ToString()) return Local;
        if (!IPAddress.TryParse(value, out var address) || address.ToString() != value || !IsPrivate(address))
            throw new ArgumentException("Use 127.0.0.1 or a private IPv4 address assigned to this machine.");
        var local = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).FirstOrDefault(u => u.Address.Equals(address));
        if (local == null) throw new ArgumentException($"No active local interface has address {address}.");
        return ForInterface(address, local.PrefixLength);
    }

    internal static LanBinding ForInterface(IPAddress address, int prefix)
    {
        if (!IsPrivate(address) || prefix is < 1 or > 32)
            throw new ArgumentException("Expected a private IPv4 interface and valid prefix.");
        return new(address, prefix);
    }

    public bool Allows(IPAddress peer) => Address.Equals(IPAddress.Loopback)
        ? peer.AddressFamily == AddressFamily.InterNetwork && IPAddress.IsLoopback(peer)
        : IsPrivate(peer) && (Number(peer) & mask) == network;
}
