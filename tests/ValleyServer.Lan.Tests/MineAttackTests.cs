using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class MineAttackTests
{
    public static async Task Run()
    {
        const string map = "UndergroundMine1";
        var key = LobbyProtocol.MineKey(MineSite.First);
        void WriteImpact(BinaryWriter f, bool remove, int damage) =>
            f.Edit(remove ? NetEdit.Remove : NetEdit.Update, default, k => k.Write(key.ToByteArray()), entry =>
            {
                entry.Write(false);
                entry.Block(v =>
                {
                    v.Fields(77, 56, 72);
                    v.Write(damage);
                    v.Write((byte)1); v.Write(0u); v.Write(0f); v.Write(12f);
                });
            });

        byte[] Hit(bool remove, int damage = -1) => LobbyProtocol.Frame(6, w =>
        {
            w.Write(false);
            w.Write(map);
            w.Root(new(0, 12), f =>
            {
                f.Fields(66, 20);
                WriteImpact(f, remove, damage);
            });
        }, 1);
        var hit = Hit(false);
        Check(MineAttackDelta.Read(hit, 1, map, key) is { Attack: true, Contact: false, Removed: false, Clock.Client: 12 },
            "tool impact");
        Check(MineAttackDelta.Read(Hit(true), 1, map, key) is { Attack: true, Contact: false, Removed: true }, "local defeat hint");
        Check(MineAttackDelta.Read(Hit(false, 1), 1, map, key) == null &&
              MineAttackDelta.Read(Hit(false, -100), 1, map, key) == null &&
              MineAttackDelta.Read(hit, 1, map, Guid.NewGuid()) == null &&
              MineAttackDelta.Read(hit, 1, "UndergroundMine2", key) == null &&
              MineAttackDelta.Read(hit, 2, map, key) == null, "forged monster change");
        for (int i = 0; i < hit.Length; ++i)
            Check(MineAttackDelta.Read(hit.AsSpan(0, i), 1, map, key) == null, "short impact");
        byte[] Contact(int displayed, string sound, bool? remove = null, string room = map) => LobbyProtocol.Frame(6, w =>
        {
            w.Write(false);
            w.Write(room);
            w.Root(new(0, 12), f =>
            {
                if (remove is bool defeat)
                {
                    f.Fields(66, 20, 21, 22);
                    WriteImpact(f, defeat, -1);
                }
                else f.Fields(66, 21, 22);
                f.Edit(NetEdit.Add, new(0, 10), k => k.Write(Guid.NewGuid().ToByteArray()), v =>
                {
                    v.Write((byte)0); v.Write("StardewValley.Debris"); v.Write(1);
                    v.Write((byte)0); v.Write("StardewValley.Chunk");
                    v.Write(672f); v.Write(400f); v.Write(false); v.Write(0f); v.Write(0f);
                    v.Write(new byte[16]); v.Write(1f); v.Write(1f); v.Write(true);
                    v.Write(displayed); v.Write(new byte[16]); v.Write(1f); v.Write(false);
                    v.Write((short)7); v.Write(false); v.Write(true); v.Write("");
                    v.Write(0xff0000ffu); v.Write(0u); v.Write(false);
                    v.Write((short)0); v.Write(false); v.Write(0L); v.Write(0L); v.Write(false);
                    v.Write(false);
                });
                f.Fields(2, 0);
                f.Write((byte)1); f.Write(0u);
                f.Block(v =>
                {
                    v.Write(sound); v.Write(10f); v.Write(6f); v.Write(int.MinValue); v.Write(0);
                });
            });
        }, 1);
        var contact = Contact(1, "ow");
        const string deep = "UndergroundMine82";
        Check(MineAttackDelta.Read(Contact(6, "ow", room: deep), 1, deep, key) is { Contact: true } &&
            MineAttackDelta.Read(Contact(7, "ow", room: deep), 1, deep, key) == null &&
            MineAttackDelta.Read(Contact(0, "ow", room: deep), 1, deep, key) == null,
            "recognize deep contact only within this enemy's damage range");
        Check(MineAttackDelta.Read(contact, 1, map, key) is { Attack: false, Contact: true, Cue: { X: 10, Y: 6 } } &&
              MineAttackDelta.Read(Contact(2, "ow"), 1, map, key) == null &&
              MineAttackDelta.Read(Contact(1, "hitEnemy"), 1, map, key) == null,
              "single-point contact requires both damage digits and the hurt cue");
        for (int i = 0; i < contact.Length; ++i)
            Check(MineAttackDelta.Read(contact.AsSpan(0, i), 1, map, key) == null, "short contact");
        var combined = Contact(1, "ow", false);
        Check(MineAttackDelta.Read(combined, 1, map, key) is
                  { Attack: true, Contact: true, Removed: false, Cue: { X: 10, Y: 6 } } &&
              MineAttackDelta.Read(Contact(1, "ow", true), 1, map, key) is
                  { Attack: true, Contact: true, Removed: true },
              "one location frame can contain both an attack and contact damage");
        Check(MineAttackDelta.Read(Contact(2, "ow", false), 1, map, key) is { Attack: true, Contact: false } &&
              MineAttackDelta.Read(Contact(1, "hitEnemy", true), 1, map, key) is { Attack: true, Contact: false },
              "an attack alone never proves contact");
        for (int i = 0; i < combined.Length; ++i)
            Check(MineAttackDelta.Read(combined.AsSpan(0, i), 1, map, key) == null, "short combined frame");
        var site = MineSite.First;
        var farm = LobbySnapshot.PracticeWorld(WalletMode.Shared, 2);
        var initial = farm with { Players = farm.Players.Select(p => p with
        {
            ResumeLocationId = site.LocationId, ResumePosition = site.Target,
            Mine = p.Mine with { Deepest = 1, Version = 1 }
        }).ToImmutableArray() };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), initial);
        await using var lan = new LanFixture(engine);
        await lan.Join(1, scenes: 2);
        await lan.Join(2, scenes: 2);
        var health = (await engine.InspectAsync()).World.Players[0].Vitals!;
        Check((await engine.ApplyDamageAsync(new(1, health.Health - 1, health.Version, "fixture"))).Kind == ResultKind.Applied,
            "prepare one remaining HP");
        lan.Send(1, combined);
        lan.Send(1, combined);
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1).LocationId == "Cabin");
        await lan.Expect(1, 3, skipOthers: true);
        var self = await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        var peer = await lan.Expect(2, 0, 1, true);
        Check(self.AsSpan().IndexOf("Cabin"u8) > 0 && peer.AsSpan().IndexOf("Cabin"u8) > 0,
            "client and peer must both switch the rescued farmer's location");
        var notice = await RetailTests.Reply(lan, 1);
        // Money is replicated on the next tick. An immediate attack or leave
        // can otherwise overtake it, leaving a team packet queued at rejoin.
        foreach (long viewer in new long[] { 1, 2 })
        {
            var wallet = NetReader.Frame(await lan.Expect(viewer, 13, LobbyProtocol.HostId, true), 13, LobbyProtocol.HostId, out _);
            var fields = wallet.Root(NetSchema.Team, out _);
            Check(fields.Has(0) && fields.Only(0) && wallet.Int32() == -10 && wallet.End, "shared rescue wallet delta");
        }
        var rescued = await engine.InspectAsync();
        Check(rescued.World.Wallet.Balance(1) == 90 && site.Health(rescued.World) == site.StartingHealth &&
            rescued.OnlinePlayers.Single(p => p.PlayerId == 2).LocationId == map,
            "late contact or swing after rescue");
        Check(notice.Contains("10g") && (await RetailTests.Order(lan, 2, "!attack")).Contains("1/2"),
            "session or teammate stuck after mine rescue " + notice);
        await lan.Drop(1);
        await lan.Expect(2, 19, 1, true);
        await lan.Join(1);
        Check((await engine.InspectAsync()).World.Wallet.Balance(1) == 90, "reconnect charged another fee");
        Console.WriteLine("PASS bounded mine hit, combined contact, prediction, defeat and identity checks");
    }
}
