using System.Runtime.InteropServices;
using ValleyServer.Lan;
using ValleyServer.Standalone;

// MP-2 admission probe only. This entry point is never shipped in the host or manager.
internal static class NinthHost
{
    private const int Count = 9;

    private static WorldSnapshot Seed()
    {
        var farm = LobbySnapshot.NewFarm(playerCount: 8);
        // A separate starter supplies fresh instance IDs for the private tools.
        var starter = LobbySnapshot.NewFarm(playerCount: 1);
        var player = starter.Players.Single() with
        {
            Id = Count, Name = "Farmhand 9", ResumePosition = new(68, 17),
            // The schema needs a home coordinate. Reserve an unused location outside
            // the furnished area. The probe tests joining, not sleeping in a ninth bed.
            BedPosition = new(8, 2)
        };
        var bag = starter.Entities!.Inventories.Single(b => b.Id == InventoryModel.BackpackId(1))
            with { Id = InventoryModel.BackpackId(Count) };
        return farm with
        {
            Players = farm.Players.Add(player),
            Entities = farm.Entities! with { Inventories = farm.Entities.Inventories.Add(bag) }
        };
    }

    // Callers hold the normal directory lock. A restart must name the exact world,
    // and a recovered generation cannot count as a successful persistence test.
    internal static async Task<ServerEngine> OpenAsync(ISnapshotStore store, Guid? resume)
    {
        var load = await store.LoadWithMetadataAsync();
        if (load.Recovered || load.World?.WorldId != resume ||
            load.World is { } saved && (saved.Players.Length != Count || saved.Players[^1].Id != Count))
            throw new InvalidDataException("Use a new test directory or the exact nine-player probe world.");
        return await ServerEngine.CreateAsync(store, new ServerOptions
        {
            ReusableFarmTools = true, UseRosterCapacity = true, MaxPlayers = Count
        }, load.World ?? Seed());
    }

    public static async Task RunAsync(string[] args)
    {
        if (args is not ["--ninth-host", var directory, var address, var value, ..] ||
            !int.TryParse(value, out int port) || port is < 1 or > 65535 ||
            !(args.Length == 4 || args.Length == 5 && Guid.TryParseExact(args[4], "D", out _)))
            throw new ArgumentException("Usage: --ninth-host NEW_DIRECTORY LOCAL_IPV4 PORT [RESUME_WORLD_ID]");
        var binding = LanBinding.Resolve(address);
        Guid? resume = args.Length == 5 ? Guid.Parse(args[4]) : null;
        var path = Path.GetFullPath(directory);
        if (Directory.Exists(path) != resume.HasValue || new DirectoryInfo(path).LinkTarget != null)
            throw new IOException("Create a fresh directory, or resume an existing unlinked test directory.");
        using var lease = LanDataDirectory.Acquire(path);
        await using var engine = await OpenAsync(new FileSnapshotStore(path), resume);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        using var signal = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(
            PosixSignal.SIGTERM, context => { context.Cancel = true; stop.Cancel(); });
        Console.Error.WriteLine("MP-2 join probe only. Unauthenticated LAN, nine roles, eight playable beds.");
        await engine.CheckpointAsync("initialize ninth-player test");
        var lobby = new LobbyServer(engine, port, TimeSpan.FromMinutes(1), binding);
        await LanStatus.RunAsync(engine, lobby, binding, path, stop.Token, managerInput: false);
        LanStatus.Saved(await engine.ShutdownAsync());
    }
}
