using System.Runtime.InteropServices;
using ValleyServer.Lan;
using ValleyServer.Standalone;

bool statusJson = args.Contains("--status-json");
string data = "lan-data";
int port = 24642;
bool extendMaps = false;
bool extendFarm = false;
bool newScenes = false;
bool report = false;
bool inventory = false;
string? restoreTo = null, generation = null;
int? expansion = null;
Guid? expectedWorld = null;
bool managerInput = false;
bool serving = false;
int autosaveSeconds = 60;
var newWallet = WalletMode.Shared;
int newPlayers = LobbySnapshot.DefaultPlayers;
string bindAddress = "127.0.0.1";
string usage = "Usage: ValleyServer.Lan [--port PORT] [--data DIRECTORY] [--autosave-seconds 0..86400] " +
    $"[--new-wallet shared|separate] [--new-players 1..{LobbySnapshot.MaxPlayers}] [--bind LOCAL_IPV4] [--extend-maps | --extend-farm] [--new-scenes] [--status-json [--manager-input]]\n" +
    "       ValleyServer.Lan --restore-to NEW_DIRECTORY [--data DIRECTORY] [--generation current|previous] [--expect-world UUID]\n" +
    "       ValleyServer.Lan --snapshot-report [--data DIRECTORY]\n" +
    "       ValleyServer.Lan --farm-report [--data DIRECTORY]\n" +
    "       ValleyServer.Lan --expand-players 4|8 [--data DIRECTORY] [--expect-world UUID]";
for (int i = 0; i < args.Length; i++)
{
    if (args[i] is "--help" or "-h") { Console.WriteLine(usage); return 0; }
    if (args[i] == "--snapshot-report" && !inventory) { inventory = true; continue; }
    if (args[i] == "--farm-report") { report = true; continue; }
    if (args[i] is not ("--data" or "--expand-players" or "--expect-world" or "--restore-to" or "--generation")) serving = true;
    if (args[i] == "--status-json") continue;
    if (args[i] == "--manager-input") { managerInput = true; continue; }
    if (args[i] == "--new-scenes") { newScenes = true; continue; }
    if (args[i] == "--extend-farm") { extendMaps = extendFarm = true; continue; }
    if (args[i] == "--extend-maps") { extendMaps = true; continue; }
    string option = args[i];
    string? value = ++i < args.Length ? args[i] : null;
    switch (option)
    {
        case "--data" when !string.IsNullOrWhiteSpace(value) && !value.StartsWith("--", StringComparison.Ordinal):
            data = value;
            break;
        case "--restore-to" when restoreTo == null && !string.IsNullOrWhiteSpace(value) && !value.StartsWith("--", StringComparison.Ordinal):
            restoreTo = value;
            break;
        case "--generation" when generation == null && value is "current" or "previous":
            generation = value;
            break;
        case "--expand-players" when expansion == null && value is "4" or "8":
            expansion = int.Parse(value);
            break;
        case "--expect-world" when expectedWorld == null && Guid.TryParseExact(value, "D", out var worldId):
            expectedWorld = worldId;
            break;
        case "--bind" when !string.IsNullOrWhiteSpace(value):
            bindAddress = value;
            break;
        case "--new-players" when int.TryParse(value, out int count) && count is >= 1 and <= LobbySnapshot.MaxPlayers:
            newPlayers = count;
            break;
        case "--new-wallet" when value is "shared" or "separate":
            newWallet = value == "separate" ? WalletMode.Separate : WalletMode.Shared;
            break;
        case "--port" when int.TryParse(value, out int n) && n is > 0 and <= 65535:
            port = n;
            break;
        case "--autosave-seconds" when int.TryParse(value, out int seconds) && seconds is >= 0 and <= 86400:
            autosaveSeconds = seconds;
            break;
        default:
            if (statusJson) LanStatus.Error(usage);
            Console.Error.WriteLine(usage);
            return 2;
    }
}

if (inventory || restoreTo != null || generation != null)
{
    if (serving || report || expansion != null || (inventory
        ? restoreTo != null || generation != null || expectedWorld != null : restoreTo == null))
    {
        Console.Error.WriteLine(usage);
        return 2;
    }
    try
    {
        var store = new FileSnapshotStore(data);
        var result = restoreTo == null ? await store.ReportAsync()
            : await store.RestoreToNewAsync(restoreTo, expectedWorld, generation);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Snapshot operation failed: {ex.Message}");
        return 1;
    }
}

if (expansion != null || expectedWorld != null)
{
    if (expansion == null || serving || report) { Console.Error.WriteLine(usage); return 2; }
    try
    {
        var receipt = await FarmExpansion.RunAsync(data, expansion.Value, expectedWorld);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(receipt));
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Expansion failed: {ex.Message}");
        return 1;
    }
}

if (managerInput && (!statusJson || !Console.IsInputRedirected))
{
    Console.Error.WriteLine("--manager-input requires --status-json and redirected stdin.");
    return 2;
}

if (report)
{
    if (serving) { Console.Error.WriteLine(usage); return 2; }
    try
    {
        Console.WriteLine(await FarmReport.ReadAsync(data));
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Farm report failed: {ex.Message}");
        return 1;
    }
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
using var terminate = OperatingSystem.IsWindows() ? null :
    PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => { context.Cancel = true; stop.Cancel(); });
try
{
    var binding = LanBinding.Resolve(bindAddress);
    if (binding != LanBinding.Local)
        Console.Error.WriteLine("LAN clients on this subnet may claim any available character. No account authentication.");
    using var lease = LanDataDirectory.Acquire(data);
    var storage = new FileSnapshotStore(data, retainNewGenerations: 16);
    if (extendMaps) await LobbySnapshot.ExtendMapsAsync(storage, extendFarm);
    var initial = newScenes ? LobbySnapshot.PracticeWorld(newWallet, newPlayers) : LobbySnapshot.NewFarm(newWallet, newPlayers);
    await using var engine = await LobbySnapshot.OpenAsync(storage, initial);
    var recovery = await engine.AdvanceClockAsync(TimeSpan.Zero);
    if (recovery.Kind == ResultKind.Rejected) throw new InvalidOperationException($"World recovery failed: {recovery.Error}");
    await engine.CheckpointAsync("initialize LAN world");
    var lobby = new LobbyServer(engine, port, TimeSpan.FromSeconds(autosaveSeconds), binding);
    Console.WriteLine($"UDP {binding.Address}:{lobby.Port} | {LobbyProtocol.Version} | world clock and scene sync | {Path.GetFullPath(data)}");
    if (statusJson) await LanStatus.RunAsync(engine, lobby, binding, Path.GetFullPath(data), stop.Token, managerInput);
    else await lobby.RunAsync(stop.Token);
    var receipt = await engine.ShutdownAsync();
    if (statusJson) LanStatus.Saved(receipt);
    Console.WriteLine($"Shutdown saved revision {receipt.Revision} ({receipt.SaveId:N})");
    return 0;
}
catch (Exception ex)
{
    if (statusJson) LanStatus.Error(ex.Message);
    Console.Error.WriteLine($"Lobby failed: {ex.Message}");
    return 1;
}
