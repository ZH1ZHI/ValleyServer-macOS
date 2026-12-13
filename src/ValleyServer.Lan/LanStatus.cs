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
        string data, CancellationToken stop)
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
        try { await lobby.RunAsync(stop); }
        finally
        {
            running.Cancel();
            await heartbeat;
        }
    }
}
