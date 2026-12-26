using System.Net;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class BindingTests
{
    public static void Run()
    {
        var local = LanBinding.Resolve("127.0.0.1");
        Check(local == LanBinding.Local && local.Allows(IPAddress.Loopback) &&
            !local.Allows(IPAddress.IPv6Loopback) && !local.Allows(IPAddress.Parse("10.5.1.2")), "default socket");
        foreach (var invalid in new[] { "0.0.0.0", "127.1", ":::1", "localhost", "192.0.2.23", "169.254.0.2",
            "172.15.0.1", "172.32.0.1", "10.0.0.3/24", "3232235777", "192.168.1.255:24642" })
        {
            try { LanBinding.Resolve(invalid); throw new Exception("invalid address accepted"); }
            catch (ArgumentException) { }
        }
        foreach (var (host, prefix, neighbor, foreign) in new[]
        {
            ("192.168.1.9", 24, "192.168.1.10", "192.168.2.10"),
            ("172.30.5.45", 20, "172.30.15.120", "172.30.16.120"),
            ("10.0.0.161", 27, "10.0.0.190", "10.0.0.192")
        })
        {
            var socket = LanBinding.ForInterface(IPAddress.Parse(host), prefix);
            Check(socket.Allows(IPAddress.Parse(neighbor)) && socket.Allows(socket.Address) &&
                !socket.Allows(IPAddress.Parse(foreign)) && !socket.Allows(IPAddress.Loopback) &&
                !socket.Allows(IPAddress.Parse("203.0.113.9")), "wrong subnet");
        }
        Console.WriteLine("PASS loopback default, explicit private IPv4 interface, non-octet prefix and off-subnet filtering");
        foreach (int count in Enumerable.Range(1, 8))
        {
            var world = LobbySnapshot.NewFarm(WalletMode.Separate, count);
            InitialWorld.Validate(world);
            var beds = world.Players.Select(p => p.BedPosition!.Value).ToArray();
            var tools = world.Entities!.Inventories.Where(i => i.Id.StartsWith("player:", StringComparison.Ordinal))
                .SelectMany(i => i.Slots.Skip(2).Take(2)).Select(i => i!.Instance!.Id);
            Check(world.Players.Length == count && tools.Distinct().Count() == 2 * count &&
                beds.Distinct().Count() == count && beds.All(b => beds.All(other =>
                    b == other || Math.Abs(other.X - b.X) >= 2 || Math.Abs(other.Y - b.Y) >= 3)),
                "bed collision or duplicate tool identity");
        }
        Console.WriteLine("PASS one to eight new farmhands, independent tools, non-overlapping beds and validated snapshots");
    }
}
