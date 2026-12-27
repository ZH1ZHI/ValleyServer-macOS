using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class ExpansionTests
{
    private static bool Equal<T>(T left, T right) =>
        JsonNode.DeepEquals(JsonSerializer.SerializeToNode(left), JsonSerializer.SerializeToNode(right));

    public static async Task Run()
    {
        foreach (int capacity in new[] { 40, 6 })
        foreach (var mode in new[] { WalletMode.Shared, WalletMode.Separate })
        {
            var root = Directory.CreateTempSubdirectory("LAN expand 农场 ");
            try
            {
                var data = Path.Combine(root.FullName, "test");
                var storage = new FileSnapshotStore(data);
                var seed = LobbySnapshot.PracticeWorld(mode, 2);
                if (capacity == 6) seed = FarmToolTests.LegacyCan(seed);
                var wallet = seed.Wallet;
                var original = seed with
                {
                    Players = seed.Players.SetItem(0, seed.Players[0] with { Name = "星星", ColorRgb = 100, ProfileVersion = 1 }),
                    Wallet = wallet with { Gold = wallet.Gold.SetItem(wallet.GoldOwner(1), 913) }
                };
                await storage.WriteAsync(Guid.NewGuid(), original);
                foreach (int target in new[] { 4, 8 })
                {
                    var before = (await storage.LoadAsync())!;
                    var result = await FarmExpansion.RunAsync(data, target);
                    var backup = await new FileSnapshotStore(result.Backup).LoadWithMetadataAsync();
                    Check(!backup.Recovered && Equal(before, backup.World), "backup did not preserve original farm");
                    var next = (await storage.LoadAsync())!;
                    Check(next.WorldId == before.WorldId && next.Revision == before.Revision + 1 &&
                        next.Players.Length == target && next.Wallet.Mode == mode && next.Wallet.Balance(1) == 913 &&
                        result.Capacity == target && result.Revision == next.Revision, "incorrect expansion receipt");
                    var oldPlayers = next.Players.Take(before.Players.Length).Select((p,i) =>
                        p with { BedPosition = before.Players[i].BedPosition }).ToImmutableArray();
                    var restored = next with
                    {
                        Players = oldPlayers, Revision = before.Revision,
                        Entities = next.Entities! with
                        {
                            Inventories = next.Entities.Inventories.Take(before.Entities!.Inventories.Length).ToImmutableArray()
                        }
                    };
                    Check(Equal(before, restored), "expansion changed existing progress, position or inventory");
                    var newcomers = next.Players.Skip(before.Players.Length);
                    foreach (var player in newcomers)
                    {
                        var bag = next.Entities.Inventories.Single(b => b.Id == InventoryModel.BackpackId(player.Id));
                        Check(bag.Slots[2]?.Instance != null && bag.Slots[3]?.Instance?.Charge == capacity &&
                            player.KnownRecipes.Length == 4 && next.Wallet.Balance(player.Id) == (mode == WalletMode.Shared ? 913 : 0),
                            "unexpected new backpack, recipes or money");
                    }
                    await using var loaded = await LobbySnapshot.OpenAsync(storage, LobbySnapshot.NewFarm(playerCount: 1));
                    Check(loaded.PlayerLimit == target, "creation flag overrode expanded roster");
                    await using var lan = new LanFixture(loaded);
                    await lan.Join(target, scenes: 2);
                    var active = (await loaded.InspectAsync()).OnlinePlayers.Single();
                    var map = await loaded.GetActiveMapsAsync(active.SessionId, active.PlayerId);
                    Check(map != null && LobbyProtocol.VisibleBeds(map).Count == target, "expansion lost a bed");
                }
                Console.WriteLine($"PASS {mode} 2 to 4 to 8, verified backups, existing progress and last new slot");
            }
            finally { root.Delete(recursive: true); }
        }
        await Rejections();
    }

    private static async Task Rejections()
    {
        var root = Directory.CreateTempSubdirectory("LAN invalid expansion ");
        try
        {
            var data = Path.Combine(root.FullName, "farm");
            var manifest = Path.Combine(data, "current.json");
            var store = new FileSnapshotStore(data);
            var world = LobbySnapshot.NewFarm(playerCount: 2);
            async Task Reject(int target, Guid? expected = null)
            {
                var pointer = File.Exists(manifest) ? await File.ReadAllTextAsync(manifest) : null;
                try { await FarmExpansion.RunAsync(data, target, expected); throw new Exception("unsafe expansion succeeded"); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException) { }
                Check(pointer == (File.Exists(manifest) ? await File.ReadAllTextAsync(manifest) : null),
                    "rejected expansion changed manifest");
            }
            await Reject(4);
            Check(!Directory.Exists(data), "missing farm created");
            await store.WriteAsync(Guid.NewGuid(), world);
            foreach (var value in new[] { 1, 2, 3, 5, 8, 9 }) await Reject(value);
            await Reject(4, Guid.NewGuid());
            using (LanDataDirectory.Acquire(data)) await Reject(4);
            if (!OperatingSystem.IsWindows())
            {
                var file = JsonNode.Parse(await File.ReadAllTextAsync(manifest))!["Current"]!["File"]!.GetValue<string>();
                foreach (string path in new[] { manifest, Path.Combine(data, file), Path.Combine(data, ".lan.lock") })
                {
                    File.Move(path, path + ".original");
                    File.CreateSymbolicLink(path, path + ".original");
                    await Reject(4);
                    File.Delete(path);
                    File.Move(path + ".original", path);
                }
            }
            var entities = world.Entities!;
            var blocked = world with { Entities = entities with
                { Chests = [entities.Chests[0] with { Position = new(4, 4) }] } };
            await store.WriteAsync(Guid.NewGuid(), blocked);
            await Reject(4);
            var four = LobbySnapshot.NewFarm(playerCount: 4);
            var blockedPassage = four with { Entities = four.Entities! with
                { Chests = [four.Entities.Chests[0] with { Position = new(3, 8) }] } };
            await store.WriteAsync(Guid.NewGuid(), blockedPassage);
            await Reject(8);
            var current = JsonNode.Parse(await File.ReadAllTextAsync(manifest))!["Current"]!["File"]!.GetValue<string>();
            await File.WriteAllTextAsync(Path.Combine(data, current), "{}");
            Check((await store.LoadWithMetadataAsync()).Recovered, "damaged current fixture");
            await Reject(4);
            Check(root.GetDirectories().Length == 1, "unsafe attempt created a backup");
            Console.WriteLine("PASS missing, locked, mismatched, linked, wrong step, blocked bed and recovery-only farm rejected without replacing the manifest");
        }
        finally { root.Delete(recursive: true); }
    }
}
