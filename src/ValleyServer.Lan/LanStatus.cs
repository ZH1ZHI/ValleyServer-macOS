using System.Text.Json;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Optional local process protocol, separate from the UDP client protocol. Only
// project the fields the manager needs. No session IDs or inventories leave the engine.
internal static class LanStatus
{
    private static void Write(object message) => Console.WriteLine("@valley " + JsonSerializer.Serialize(message));

    public static void Error(string message) => Write(new { v = 1, @event = "error", message });

    public static void Saved(SaveReceipt receipt) =>
        Write(new { v = 1, @event = "saved", revision = receipt.Revision, saveId = receipt.SaveId });

    public static async Task RunAsync(ServerEngine engine, LobbyServer lobby, LanBinding binding,
        string data, CancellationToken stop, bool managerInput)
    {
        void Publish(string kind, ServerView view)
        {
            var world = view.World;
            var calendar = world.Calendar;
            var farm = world.Conditions.Regions[WeatherRegion.Farm];
            bool shared = world.Wallet.Mode == WalletMode.Shared;
            Write(new
            {
                v = 1, @event = kind, worldId = world.WorldId,
                bind = binding.Address.ToString(), port = lobby.Port, data,
                online = view.OnlinePlayers.Length, maxPlayers = world.Players.Length,
                wallet = shared ? "shared" : "separate",
                sharedGold = shared ? (long?)world.Wallet.Balance(0) : null,
                players = world.Players.Select((player, index) =>
                {
                    var actor = view.OnlinePlayers.FirstOrDefault(p => p.PlayerId == player.Id);
                    return new
                    {
                        slot = index + 1, name = player.Name, online = actor is not null,
                        location = actor?.LocationId,
                        gold = shared ? (long?)null : world.Wallet.Balance(player.Id)
                    };
                }),
                revision = world.Revision, savedRevision = view.Save.LastSavedRevision,
                saving = view.Save.InFlightSaveId.HasValue,
                phase = JsonNamingPolicy.CamelCase.ConvertName(view.Phase.ToString()),
                year = calendar.Year, season = calendar.Season, day = calendar.Day, time = calendar.TimeOfDay,
                weather = farm.Today.Kind.ToString().ToLowerInvariant(),
                forecast = farm.Forecast.Kind.ToString().ToLowerInvariant(),
                luck = world.Conditions.Luck.Value,
                practice = world.TeamFlags.GetValueOrDefault(TravelProgress.Practice)?.Value == TravelProgress.Enabled
            });
        }

        // Only reached after NetServer.Start succeeded. Sample off the packet pump,
        // with no queue of old snapshots for a slow consumer to catch up on.
        Publish("ready", await engine.InspectAsync());
        using var running = CancellationTokenSource.CreateLinkedTokenSource(stop);
        async Task HeartbeatAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try
            {
                while (await timer.WaitForNextTickAsync(running.Token))
                    Publish("status", await engine.InspectAsync());
            }
            catch (OperationCanceledException) when (running.IsCancellationRequested) { }
        }

        var heartbeat = HeartbeatAsync();
        var commands = managerInput ? ReadCommandsAsync(engine, running.Token) : Task.CompletedTask;
        try { await lobby.RunAsync(stop); }
        finally
        {
            running.Cancel();
            await Task.WhenAll(heartbeat, commands);
        }
    }

    // The optional private pipe never accepts paths, shell commands or UDP messages.
    // A blocked read must not prevent SIGTERM shutdown while the writer is open.
    private static async Task ReadCommandsAsync(ServerEngine engine, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var line = await Task.Run(Console.ReadLine, stop).WaitAsync(stop);
                if (line is null) break;
                if (!line.StartsWith("save ", StringComparison.Ordinal) ||
                    !Guid.TryParseExact(line.AsSpan(5), "D", out var requestId)) continue;
                try
                {
                    var receipt = await engine.CheckpointAsync("manager", force: true)
                        ?? throw new InvalidOperationException("World transition in progress. Retry after settlement.");
                    Write(new { v = 1, @event = "manualSaved", requestId, revision = receipt.Revision, saveId = receipt.SaveId });
                }
                catch (Exception ex)
                {
                    Write(new { v = 1, @event = "manualFailed", requestId, message = ex.Message });
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (IOException ex) { Console.Error.WriteLine($"Manager input closed: {ex.Message}"); }
    }
}
