using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class BundleTests
{
    // One coalesced map delta from the last deposit. Use dummy animation
    // bytes. Only the class, room and subsequent lock fields are relevant.
    internal static byte[] Completion(long player, uint tick, int room = 1, int? spriteRoom = null,
        string type = "StardewValley.Characters.Junimo", bool acquire = false, int tail = 58) =>
        LobbyProtocol.Frame(6, w =>
        {
            w.Write(false); w.Write("CommunityCenter");
            var version = new NetVersion(0, tick);
            w.Root(version, f =>
            {
                if (room == 4) f.Fields(60, 20, 53 + room);
                else f.Fields(60, 20, 47, 53 + room);
                f.Write((byte)1); f.Write(false);
                var key = Guid.NewGuid().ToByteArray();
                f.Write(key); version.Write(f); f.Write(false); f.Write(type);
                f.Write(new byte[356]); f.Write(spriteRoom ?? room); f.Write(new byte[tail]);
                f.Write((byte)1); f.Write(key); version.Write(f);
                f.Block(field => field.Write(new byte[67]));
                if (room != 4) f.Write(1u);
                f.Fields(2, acquire ? 1 : 0);
                if (acquire) { f.Write((byte)1); f.Write(0u); }
                f.Write(acquire ? player : -1L);
            });
        }, player);

    private static void CompletionRelease()
    {
        foreach (int room in Enumerable.Range(0, 6))
        {
            var combined = Completion(2, 7, room);
            Check(CenterLock.Read(combined, 2) is { Acquire: false, Clock.Client: 7 } unlock &&
                unlock.Room == room && CenterLock.Read(combined, 1) == null, "completion release owner or room");
            for (int n = 0; n < combined.Length; n++)
                Check(CenterLock.Read(combined.AsSpan(0, n), 2) == null, "truncated combined release");
        }
        foreach (var invalid in new[] { Completion(2, 7, spriteRoom: 3), Completion(2, 7, type: "StardewValley.NPC"),
            Completion(2, 7, acquire: true), Completion(2, 7, room: 4, acquire: true),
            Completion(2, 7, tail: 57), Completion(2, 7, tail: 59) })
            Check(CenterLock.Read(invalid, 2) == null, "invalid animation accepted as a note operation");
        Console.WriteLine("PASS combined bundle animation and lock release, room binding and malformed frames");
    }

    // Signatures constructed with our own writer. The stock client sends a
    // single field for a donation and sets remaining bits on completion.
    public static void Run()
    {
        CompletionRelease();
        string[] keys = ["ccPantry", "ccCraftsRoom", "ccFishTank", "ccBoilerRoom", "ccVault", "ccBulletin"];
        var progress = new RestorationState { Readers = [1], BoatPassengers = [1] };
        Check(LobbyProtocol.SharedTravelMail(progress).Count == 0, "personal progress stays private");
        for (int room = 0; room < keys.Length; room++)
        {
            Check(LobbyProtocol.SharedTravelMail(progress with { RestoredRooms = [room] }).SequenceEqual([keys[room]]),
                $"restored room {room} has its own mail key");
            progress = progress with { RestoredRooms = progress.RestoredRooms.Add(room) };
            Check(LobbyProtocol.SharedTravelMail(progress).Contains("willyBackRoomInvitation") == (room == 5),
                "only the sixth room earns a back room invitation");
        }
        Check(LobbyProtocol.SharedTravelMail(progress).SequenceEqual([..keys, "willyBackRoomInvitation"]),
            "all six rewards survive the invitation");

        var space = StandardBundles.Find(17)!;
        byte[] delta = LobbyProtocol.BundleProgress(new(1, 8), space, new RestorationState
            { Slots = System.Collections.Immutable.ImmutableDictionary<int, System.Collections.Immutable.ImmutableArray<int>>.Empty.Add(17, [0]) });
        Check(CenterOffering.Read(delta, LobbyProtocol.HostId) is { Bundle.Id: 17, Bits: 1 }, "one standard offering");
        Check(CenterOffering.Read(delta, 2) == null, "foreign donation");
        for (int n = 0; n < delta.Length; n++)
            Check(CenterOffering.Read(delta.AsSpan(0, n), LobbyProtocol.HostId) == null, "truncated offering");
        var vault = StandardBundles.Find(23)!;
        byte[] gold = LobbyProtocol.BundleProgress(new(1, 9), vault, new RestorationState
            { Slots = System.Collections.Immutable.ImmutableDictionary<int, System.Collections.Immutable.ImmutableArray<int>>.Empty.Add(23, [0]) });
        Check(CenterOffering.Read(gold, LobbyProtocol.HostId) is { Bundle.Price: 2500, Bits: 1 },
            "one paid vault slot");
        byte[] Lock(int room, long owner) => LobbyProtocol.Frame(6, w =>
        {
            w.Write(false); w.Write("CommunityCenter");
            w.Root(new(0, 1), fields =>
            {
                fields.Fields(60, 53+room); fields.Fields(2, 1);
                fields.Write((byte)1); fields.Write(0u); fields.Write(owner);
            });
        }, 1);
        Check(CenterLock.Read(Lock(1, 1), 1) is { Room: 1, Acquire: true }, "center request");
        Check(CenterLock.Read(Lock(6, 1), 1) == null && CenterLock.Read(Lock(1, 2), 1) == null, "bad center request");
        Check(CenterLock.Read(LobbyProtocol.CenterOwner(new(1, 1), 1, -1), LobbyProtocol.HostId) is { Acquire: false },
            "center release");
        byte[] Combined(string key) => LobbyProtocol.Frame(12, w => w.Root(new(1, 3), fields =>
        {
            fields.Fields(NetSchema.World, 17, 23);
            var created = new NetVersion(1, 2);
            fields.Write((byte)1); fields.Write(false); fields.Write(key); created.Write(fields);
            fields.Write(false); fields.Write("StardewValley.Network.LocationWeather");
            for (int i = 0; i < 2; i++) { fields.Write(true); fields.Write("Sun"); }
            fields.Write(new byte[9]);
            fields.Write((byte)1); fields.Write(key); created.Write(fields);
            fields.Block(entry =>
            {
                entry.Write(false);
                entry.Block(v => { v.Fields(8, 1); v.Write(true); v.Write("Sun"); });
            });
            fields.Edit(NetEdit.Update, default, k => k.Write(17), v =>
            {
                v.Fields(CenterOffering.Length(space), 0); v.Write(true);
            });
        }), 1);
        Check(CenterOffering.Read(Combined("Island"), 1) is { Bundle.Id: 17, Bits: 1 } &&
            CenterOffering.Read(Combined("Default"), 1) == null, "isolate simultaneous Island weather initialization");
        Console.WriteLine("PASS community room locking, donation delta and invalid input");
    }
}
