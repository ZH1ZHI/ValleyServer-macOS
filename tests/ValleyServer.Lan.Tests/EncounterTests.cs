using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class EncounterTests
{
    private static byte[] Attack(long id) =>
        LobbyProtocol.Frame(10, w => { w.Write(0L); w.Write((short)0); w.Write("!attack"); }, id);

    public static async Task Run()
    {
        var target = new MineEncounter();
        Check(!target.TryHit(1, new Position(67, 17), 0) && target.Health == 2, "out of reach");
        Check(target.TryHit(1, new Position(18, 13.25), 0) && target.Health == 1, "first strike");
        Check(!target.TryHit(1, new Position(18, 13.25), 799) && target.Health == 1, "cooldown");
        Check(target.TryHit(1, new Position(18, 13.25), 800) && target.Health == 0, "final strike");
        Check(!target.TryHit(2, new Position(18, 13.25), 800) && target.Health == 0, "already defeated");

        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: LobbySnapshot.NewFarm());
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        async Task<bool> Enter(int id, int x = 18, int y = 13)
        {
            lan.Send(id, WorldProtocolTests.Warp(id, "Mine", x, y, 36));
            var data = await lan.Expect(id, 3, skipOthers: true);
            return data.AsSpan().IndexOf("StardewValley.Monsters.Monster"u8) >= 0;
        }
        Check(await Enter(1, 67, 17), "missing monster");
        lan.Send(1, Attack(1));
        await lan.Expect(1, 10, LobbyProtocol.HostId, true);
        Check(await Enter(1) && await Enter(2), "monster absent at entrance");
        foreach (int attacker in new[] { 1, 2 })
        {
            lan.Send(attacker, Attack(attacker));
            var expected = LobbyProtocol.EncounterUpdate(2 - attacker);
            foreach (int id in new[] { 1, 2 })
                Check((await lan.Expect(id, 6, LobbyProtocol.HostId, true)).SequenceEqual(expected),
                    "missing encounter update");
        }
        lan.Send(1, WorldProtocolTests.Warp(1, "Mountain", 54, 5, 36));
        await lan.Expect(1, 3, skipOthers: true);
        Check(!await Enter(1), "defeated monster respawned on re-entry");
        Console.WriteLine("PASS LAN two-player mine encounter, range, cooldown, damage, defeat and re-entry");
    }
}
