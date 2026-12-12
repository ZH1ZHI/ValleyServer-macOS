using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class MineAttackTests
{
    public static void Run()
    {
        const string map = "UndergroundMine1";
        var key = Guid.NewGuid();
        byte[] Hit(bool remove, int damage = -1) => LobbyProtocol.Frame(6, w =>
        {
            w.Write(false);
            w.Write(map);
            w.Root(new(3, 12), f =>
            {
                f.Fields(66, 20);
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
            });
        }, 1);
        var hit = Hit(false);
        Check(MineAttackDelta.Read(hit, 1, map, key) is { Contact: false, Removed: false, Clock.Client: 12 },
            "tool impact");
        Check(MineAttackDelta.Read(Hit(true), 1, map, key) is { Contact: false, Removed: true }, "local defeat hint");
        Check(MineAttackDelta.Read(Hit(false, 1), 1, map, key) == null &&
              MineAttackDelta.Read(Hit(false, -100), 1, map, key) == null &&
              MineAttackDelta.Read(hit, 1, map, Guid.NewGuid()) == null &&
              MineAttackDelta.Read(hit, 1, "UndergroundMine2", key) == null &&
              MineAttackDelta.Read(hit, 2, map, key) == null, "forged monster change");
        for (int i = 0; i < hit.Length; ++i)
            Check(MineAttackDelta.Read(hit.AsSpan(0, i), 1, map, key) == null, "short impact");
        byte[] Contact(int displayed, string sound) => LobbyProtocol.Frame(6, w =>
        {
            w.Write(false);
            w.Write(map);
            w.Root(new(3, 12), f =>
            {
                f.Fields(66, 21, 22);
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
        Check(MineAttackDelta.Read(contact, 1, map, key) is { Contact: true, Cue: { X: 10, Y: 6 } } &&
              MineAttackDelta.Read(Contact(2, "ow"), 1, map, key) == null &&
              MineAttackDelta.Read(Contact(1, "hitEnemy"), 1, map, key) == null,
              "single-point contact requires both damage digits and the hurt cue");
        for (int i = 0; i < contact.Length; ++i)
            Check(MineAttackDelta.Read(contact.AsSpan(0, i), 1, map, key) == null, "short contact");
        Console.WriteLine("PASS bounded mine hit, prediction, defeat and identity checks");
    }
}
