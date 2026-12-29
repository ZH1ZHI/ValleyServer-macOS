using System.Text;
using System.Xml.Linq;
using Lidgren.Network;
using ValleyServer.Lan;
using ValleyServer.Standalone;

using static TestClients;

// Set VALLEY_SERVER_EXECUTABLE to a published host for the full test
// suite, including process recovery and farm reports, without an SDK.
static async Task RunTransport()
{
    await UnavailableTravelTests.Run();
    await TravelAccessTests.Run();
    await CenterIntroTests.Run();
    await TravelTests.Run();
    BundleTests.Run();
    FreshFarmSupply.Run();
    await BundleNetworkTests.Run();
    await BundleNetworkTests.Vault();
    await BusPassengerTests.Run();
    await BoatRepairTests.Run();
    await FerryPassengerTests.Run();
}
if (args is ["--stability-local"])
{
    await StabilityTests.Run();
    return;
}
if (args is ["--perf-local", ..])
{
    await PerformanceClient.Run(args);
    return;
}
if (args is ["--history-restarts"])
{
    await RotationTests.RestartProcesses();
    return;
}
if (args is ["--cut"])
{
    CropSweepTests.Decode();
    await CropProtocolTests.Run();
    await DropProtocolTests.Run();
    return;
}
if (args is ["--smith"])
{
    await BlacksmithTests.Run();
    return;
}
if (args is ["--farm-tools"])
{
    await CompoundTests.Run();
    await RefillTests.Run();
    await RefillTests.Well();
    await ExpansionTests.Run();
    return;
}
if (args is ["--guide"])
{
    await SocialTests.Run();
    return;
}
if (args is ["--residents"])
{
    await NpcProtocolTests.Run();
    await ResidentInteractionTests.Run();
    return;
}
if (args is ["--objectives"])
{
    await TaskBoardTests.Run();
    return;
}
if (args is ["--history"])
{
    await SnapshotHistoryTests.Run();
    return;
}
if (args is ["--persistence"])
{
    await PersistenceTests.Run();
    return;
}
static async Task RunMines()
{
    await ShaftTests.Run();
    await EncounterTests.Run();
    await MineAttackTests.Run();
    await MineDropTests.Run();
}
if (args is ["--mines"])
{
    await RunMines();
    return;
}
if (args is ["--menus"])
{
    await CarpenterTests.Run();
    await AnimalShopTests.Run();
    await RanchLayoutTests.Run();
    await RefillTests.Well();
    return;
}
if (args is ["--p1"])
{
    await BlacksmithTests.Run();
    CropSweepTests.Decode();
    await CropProtocolTests.Run();
    await OrchardTests.Run();
    await GrassStarterTests.Run();
    await PlantSupplyTests.Run();
    await GreenhouseTests.Run();
    await SoilBatchTests.Run();
    await RanchBuildTests.Run();
    await RefillTests.Well();
    await RanchLayoutTests.Run();
    await CarpenterTests.Run();
    await AnimalShopTests.Run();
    await HerdTests.Run();
    await RanchInputTests.Run();
    await RanchStockTests.Run();
    await WorkshopProtocolTests.Run();
    await RunMines();
    return;
}
if (args is ["--supply"])
{
    FreshFarmSupply.Run(print: true);
    return;
}
if (args is ["--transport"])
{
    await RunTransport();
    return;
}

if (args is ["--expand"])
{
    await ExpansionTests.Run();
    return;
}
if (args is ["--capacity"])
{
    await CapacityTests.Run();
    return;
}
if (args is ["--smapi"])
{
    await SmapiJoinTests.Run();
    return;
}
await StatusTests.Run();
if (args is ["--status"]) return;

await SmapiJoinTests.Run();
await CapacityTests.Run();
await ExpansionTests.Run();
await AnglingTests.Run();
await CartTests.Run();
const string name = "小雨 & <A>";
var preview = new FarmhandPreview(42, name, "Cabin", 2);
var encoded = LobbyProtocol.Encode(new(new(2, 3, 21, 600), [preview]));
using (var reader = new BinaryReader(new MemoryStream(encoded)))
{
    Check(reader.ReadByte() == 9 && reader.ReadInt64() == 0 && reader.ReadInt32() == encoded.Length - 13, "bad frame");
    Check(reader.ReadInt32() == 2 && reader.ReadInt32() == 3 && reader.ReadInt32() == 21, "bad calendar");
    Check(reader.ReadByte() == 1 && reader.ReadByte() == 0, "bad list or ref version");
    var xml = XElement.Parse(Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32())));
    Check(xml.Element("name")?.Value == name && (long?)xml.Element("UniqueMultiplayerID") == 42, "profile mismatch");
    // Verified 1.6.15 positional layout, excluding the variable UTF-8 name, home and farm strings.
    Check(reader.BaseStream.Length - reader.BaseStream.Position == 1891 + Encoding.UTF8.GetByteCount(name)
        + "Cabin".Length + "ValleyServer".Length, "unexpected full-field size");
    reader.BaseStream.Position += 58;
    Check(reader.ReadBoolean() && reader.ReadString() == name, "binary name mismatch");
    reader.BaseStream.Position += 36;
    Check(reader.ReadInt64() == 42, "binary id mismatch");
}
Console.WriteLine("PASS calendar, frame boundaries, UTF-8 XML and binary identity");

byte[] selection = [2, 1,0,0,0,0,0,0,0, 1,0,0,0, 1];
Check(LobbyProtocol.IsSelection(selection) && !LobbyProtocol.IsSelection(selection.AsSpan(0, 13))
    && !LobbyProtocol.IsSelection([..selection, 0]) && !LobbyProtocol.IsSelection(encoded), "invalid frame lengths");
Console.WriteLine("PASS selection framing");

NetcodeTests.Run();
BindingTests.Run();
PlayerProtocolTests.Run();
BackpackProtocolTests.Run();
await CraftingProtocolTests.Run();
CropSweepTests.Decode();
await CropProtocolTests.Run();
await OrchardTests.Run();
await GrassStarterTests.Run();
await PlantSupplyTests.Run();
await GreenhouseTests.Run();
await RanchBuildTests.Run();
await RanchLayoutTests.Run();
await CarpenterTests.Run();
await AnimalShopTests.Run();
await HerdTests.Run();
await RanchInputTests.Run();
await RanchStockTests.Run();
await WorkshopProtocolTests.Run();
await ShaftTests.Run();
ChestBatchTests.Run();
await ChestProtocolTests.Run();
await CabinTests.Run();
await DropProtocolTests.Run();
await MineDropTests.Run();
SelectionTests.Decode();
await SelectionTests.Claims();
await MapTests.Scope();
await IntroductionTests.World();
MovementTests.Decode();
await MovementTests.Recovery();
WorldProtocolTests.Decode();
await RunTransport();
await WorldProtocolTests.Conditions();
await NpcProtocolTests.Run();
await ShopProtocolTests.Run();
await RetailTests.Run();
await MineAttackTests.Run();
await EncounterTests.Run();
await FarmObjectTests.Run();
await SignTests.Run();
await ForageTests.Run();
await ForageTests.Outdoors();
await ForageTests.SeasonalRace();
await ForageTests.HardwoodRace();
await SocialTests.Run();
await PresenceTests.Run();
await GiftTests.Run();
await TaskBoardTests.Run();
await ResidentInteractionTests.Run();
await RefillTests.Run();
await RefillTests.Well();
await BlacksmithTests.Run();
await MealTests.Run();
await ShippingTests.Run();
await CompoundTests.Run();
await ImpactTests.Run();
await PersistenceTests.Run();
await OvernightTests.Run();
LocationDeltaTests.Decode();
await SoilBatchTests.Run();
await FieldTests.Run();
var farm = LobbySnapshot.NewFarm(playerCount: 2);
await using (var moving = await ServerEngine.CreateAsync(new Store(), initialWorld: farm))
{
    await moving.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
    var transport = new LobbyServer(moving, 0);
    using var cancel = new CancellationTokenSource();
    var run = transport.RunAsync(cancel.Token);
    var clients = new[] { Client(), Client() };
    try
    {
        foreach (var player in farm.Players.OrderBy(p => p.Id))
        {
            var client = clients[player.Id - 1];
            var roster = await Connect(client, transport.Port);
            Check(!Encoding.UTF8.GetString(roster).Contains("WateringCan"), "lobby leaked private tools");
            var request = client.CreateMessage();
            request.Write(SelectionTests.Request(new(player.Id, player.Name, player.HomeLocationId, player.Facing,
                Resume: LobbySnapshot.Resume("Farm", player.ResumePosition, farm.Calendar))));
            client.SendMessage(request, NetDeliveryMethod.ReliableOrdered);
            client.Recycle(await Receive(client, NetIncomingMessageType.Data));
            client.Recycle(await Receive(client, NetIncomingMessageType.Data));
        }
        async Task<byte[]> ReadFrame(NetClient client, byte type, long source)
        {
            var msg = await Receive(client, NetIncomingMessageType.Data);
            Check(msg.DeliveryMethod == NetDeliveryMethod.ReliableOrdered, "unordered peer packet");
            var bytes = msg.ReadBytes(msg.LengthBytes);
            client.Recycle(msg);
            Check(bytes[0] == type && BitConverter.ToInt64(bytes, 1) == source &&
                BitConverter.ToInt32(bytes, 9) == bytes.Length - 13, $"expected frame {type}/{source} received {bytes[0]}/{BitConverter.ToInt64(bytes, 1)}");
            return bytes;
        }
        async Task CheckPeer(NetClient client, long source, Position position)
        {
            var bytes = await ReadFrame(client, 2, source);
            using var reader = new BinaryReader(new MemoryStream(bytes));
            reader.BaseStream.Position = 13;
            Check(reader.ReadString() == farm.Players.Single(p => p.Id == source).Name &&
                reader.ReadByte() == 1 && reader.ReadInt64() == 2 && reader.ReadByte() == 0 &&
                reader.ReadByte() == 0, "peer name or root");
            var xml = XElement.Parse(Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32())));
            Check((long?)xml.Element("UniqueMultiplayerID") == source, "wrong peer");
            reader.BaseStream.Position += 37;
            Check(reader.ReadSingle() == (float)(position.X * 64) &&
                reader.ReadSingle() == (float)(position.Y * 64), "stale peer position");
        }
        async Task<byte[]> PrivateFrame(int index, uint tick)
        {
            var packet = await ReadFrame(clients[index], 0, LobbyProtocol.HostId);
            Check(BitConverter.ToInt64(packet, 13) == index + 1 && BitConverter.ToUInt32(packet, 26) == tick,
                "wrong recipient or private clock");
            return packet;
        }
        for (int i = 0; i < clients.Length; i++)
            PlayerProtocolTests.CheckBag(await PrivateFrame(i, 1), i + 1, 40);
        Console.WriteLine("PASS private backpacks follow the server root and never appear on the roster");
        await CheckPeer(clients[0], 2, new(61, 17));
        await CheckPeer(clients[1], 1, new(60, 17));
        Console.WriteLine("PASS mutual peer introduction after scene and server roots");
        void SendStep(NetClient client, byte[] frame)
        {
            var packet = client.CreateMessage();
            packet.Write(frame);
            client.SendMessage(packet, NetDeliveryMethod.ReliableOrdered);
        }
        var till = LocationDeltaTests.Till();
        SendStep(clients[1], till); // impersonation
        SendStep(clients[0], SelectionTests.Compress(till));
        SendStep(clients[0], till); // replay
        var created = await ReadFrame(clients[1], 6, LobbyProtocol.HostId);
        Check(created.AsSpan().IndexOf("hoeHit"u8) >= 0 && created.AsSpan().IndexOf("woodyHit"u8) < 0,
            "expected one server-selected impact");
        Check(created[41] == 1 && BitConverter.ToUInt32(created, 52) == 1 &&
            BitConverter.ToSingle(created, 43) == 60 && created[105] == 0, "missing dry tile");
        await PrivateFrame(0, 2);
        var water = LocationDeltaTests.Water();
        BitConverter.GetBytes(2L).CopyTo(water, 1);
        BitConverter.GetBytes(1u).CopyTo(water, 20);
        SendStep(clients[1], water); // not this viewer's creation version
        BitConverter.GetBytes(1u).CopyTo(water, 52);
        BitConverter.GetBytes(0u).CopyTo(water, 56);
        BitConverter.GetBytes(700u).CopyTo(water, 24);
        SendStep(clients[1], water);
        SendStep(clients[1], water);
        var waterFrame = await ReadFrame(clients[0], 6, LobbyProtocol.HostId);
        Check(waterFrame.AsSpan().IndexOf("slosh"u8) >= 0, "missing watering cue");
        var watered = LocationDelta.Read(waterFrame, LobbyProtocol.HostId);
        Check(watered is { Wet: true, Add: false, Version.Client: 489 }, "sender creation clock not preserved");
        PlayerProtocolTests.CheckBag(await PrivateFrame(1, 2), 2, 39);
        var hand = await ReadFrame(clients[0], 0, 2);
        Check(Encoding.UTF8.GetString(hand).Contains("WateringCan") && !Encoding.UTF8.GetString(hand).Contains("Wood"),
            "expected held item only");
        var soilView = (await moving.InspectAsync()).World;
        Check(soilView.Entities!.Soil is [{ IsWet: true, Version: 1 }] &&
            soilView.Players.All(p => p.Vitals!.Stamina == 268) &&
            soilView.Entities.Inventories.Single(b => b.Id == InventoryModel.BackpackId(2)).Slots[3]!.Instance!.Charge == 39,
            "soil authority or duplicate costs");
        Console.WriteLine("PASS UDP till and cross-player water, per-client versions, tool costs and replay");
        BitConverter.GetBytes(54f).CopyTo(till, 43);
        BitConverter.GetBytes(800u).CopyTo(till, 24);
        SendStep(clients[0], till);
        var refresh = await ReadFrame(clients[0], 3, 0);
        Check(refresh[13] == 0 && (await moving.InspectAsync()).World.Entities!.Soil.Length == 1,
            "out-of-reach till changed the world or warped the player");
        Console.WriteLine("PASS rejected local till restores the farm root without a warp");
        PlayerProtocolTests.CheckBag(await PrivateFrame(0, 3), 1, 40);
        var serverActor = (await moving.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1);
        var fresh = await moving.ApplyFarmToolAsync(serverActor.SessionId, 0, new(59, 18), null);
        Check(fresh is { IsWet: false }, "server till failed");
        foreach (var viewer in clients)
            Check((await ReadFrame(viewer, 6, LobbyProtocol.HostId))[41] == 1, "server addition not broadcast");
        await PrivateFrame(0, 4);
        var state = (await moving.InspectAsync()).World;
        await moving.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Rain, 1,
            state.Conditions.Regions[WeatherRegion.Farm].Today.Version));
        foreach (var viewer in clients)
            Check(LocationDelta.Read(await ReadFrame(viewer, 6, LobbyProtocol.HostId), LobbyProtocol.HostId)
                is { Add: false, Wet: true, Tile.X: 59 }, "missing server moisture delta");
        var conditions = (await moving.InspectAsync()).World.Conditions;
        var rain = conditions.Regions[WeatherRegion.Farm];
        foreach (var viewer in clients)
            WorldProtocolTests.CheckWeather(await ReadFrame(viewer, 12, LobbyProtocol.HostId), 1, rain);
        Console.WriteLine("PASS server-side till and rainfall replicate to both clients");
        SendStep(clients[0], MovementTests.Frame(1, 3968));
        SendStep(clients[1], SelectionTests.Compress(MovementTests.Frame(28, 3968)));
        SendStep(clients[1], MovementTests.Frame(28, 3904));
        SendStep(clients[1], MovementTests.Frame(27, 3904));
        SendStep(clients[1], MovementTests.Frame(29, 4608));
        var stopStep = Convert.FromHexString("0002000000000000003F0000000200000000000000024C0000000000000000290000009E0102000000000000000004000000000000000000000305FC3F82450000884400C004000000000000");
        SendStep(clients[1], stopStep);
        await Until(async () => (await moving.InspectAsync()).OnlinePlayers.Any(p => p.PlayerId == 2 && p.LastMovementSequence == 76));
        var positions = (await moving.EventsAsync()).Select(e => e.Payload).OfType<PlayerPositionChanged>().ToArray();
        Check(positions is [{ PlayerId: 2, Position.X: 62 }, { PlayerId: 2, Facing: 1, Position.X: > 65 and < 66 }],
            "unexpected delta, replay, teleport or identity mismatch");
        for (int i = 0; i < positions.Length; i++)
        {
            var step = FarmerDelta.Read(await ReadFrame(clients[0], 0, 2), 2);
            Check(step == new FarmerDelta((uint)i + 2, positions[i].Position, 1), "unconfirmed or stale peer delta");
        }
        clients[1].Disconnect("save position");
        Check((await ReadFrame(clients[0], 19, 2)).Length == 13, "missing peer removal");
        Console.WriteLine("PASS confirmed movement only, per-viewer ticks and disconnect");
        await Until(async () => (await moving.InspectAsync()).OnlinePlayers.Length == 1);
        var saved = (await moving.InspectAsync()).World.Players.Single(p => p.Id == 2);
        Check(saved.ResumePosition == positions[1].Position && saved.Facing == 1, "movement lost on leave");
        Console.WriteLine("PASS two UDP clients, isolated movement, stale ticks, facing and resume position");
        clients[1].Shutdown("reconnect");
        clients[1] = Client();
        await Connect(clients[1], transport.Port);
        SendStep(clients[1], SelectionTests.Request(new(saved.Id, saved.Name, saved.HomeLocationId, saved.Facing,
            Resume: LobbySnapshot.Resume("Farm", saved.ResumePosition, farm.Calendar))));
        await ReadFrame(clients[1], 3, 0);
        await ReadFrame(clients[1], 1, LobbyProtocol.HostId);
        PlayerProtocolTests.CheckBag(await PrivateFrame(1, 1), 2, 39);
        await CheckPeer(clients[1], 1, new(60, 17));
        await CheckPeer(clients[0], 2, saved.ResumePosition);
        SendStep(clients[1], MovementTests.Frame(1, 4096));
        Check(FarmerDelta.Read(await ReadFrame(clients[0], 0, 2), 2) is { Tick: 1, Tile.X: 64 },
            "old clock carried into next connection");
        async Task CheckLocation(NetClient client, long id, string name, float x, float y)
        {
            var frame = await ReadFrame(client, 0, id);
            using var r = new BinaryReader(new MemoryStream(frame));
            r.BaseStream.Position = 31;
            Check(r.ReadInt32() == frame.Length - 35 && r.ReadByte() == 158 && r.ReadByte() == 1 &&
                r.ReadByte() == 0x86, "expected position, facing and location mask");
            r.BaseStream.Position = 59;
            Check(r.ReadSingle() == x && r.ReadSingle() == y, "warp pixel alignment");
            r.BaseStream.Position = 72;
            Check(r.ReadByte() == 2 && r.ReadByte() == 3 && r.ReadBoolean() && r.ReadString() == name &&
                r.ReadBoolean() == (name == "Cabin") && r.BaseStream.Position == frame.Length, "wrong NetLocationRef");
        }
        SendStep(clients[1], WorldProtocolTests.Warp(2, "Town", 43, 60, 36));
        var town = await ReadFrame(clients[1], 3, 0);
        Check(town[13] == 1 && Encoding.UTF8.GetString(town).Contains(@"Maps\Town"), "missing active town");
        await CheckLocation(clients[0], 2, "Town", 2752, 3856);
        WorldProtocolTests.CheckWeather(await ReadFrame(clients[1], 12, LobbyProtocol.HostId), 1,
            conditions.Regions[WeatherRegion.Town]);
        var townStep = MovementTests.Frame(2, 2816);
        BitConverter.GetBytes(3856f).CopyTo(townStep, 63);
        SendStep(clients[1], townStep);
        await Until(async () => (await moving.InspectAsync()).OnlinePlayers.Any(p => p.PlayerId == 2 && p.Position.X == 44));
        await moving.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        foreach (var client in clients)
        {
            var world = await ReadFrame(client, 12, LobbyProtocol.HostId);
            Check(world.AsSpan(13).SequenceEqual(Convert.FromHexString("020200000000000000000C000000380010000000000062020000")),
                "wrong 1.6.15 clock delta");
        }
        Console.WriteLine("PASS world time reaches both scenes with independent clocks");
        SendStep(clients[0], WorldProtocolTests.Warp(1, "Town", 42, 60, 36));
        await ReadFrame(clients[0], 3, 0);
        WorldProtocolTests.CheckWeather(await ReadFrame(clients[0], 12, LobbyProtocol.HostId), 3,
            conditions.Regions[WeatherRegion.Town]);
        await CheckLocation(clients[0], 2, "Town", 2816, 3856);
        await CheckLocation(clients[1], 1, "Town", 2688, 3856);
        SendStep(clients[1], WorldProtocolTests.Warp(2, "Farm", 61, 17, 32));
        await CheckLocation(clients[0], 2, "Farm", 3904, 1104);
        WorldProtocolTests.CheckWeather(await ReadFrame(clients[1], 12, LobbyProtocol.HostId), 3, rain);
        SendStep(clients[1], WorldProtocolTests.Warp(2, "Cabin", 4, 8, 33));
        await CheckLocation(clients[0], 2, "Cabin", 192, 704);
        var active = (await moving.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 2);
        Check(active is { LocationId: "Cabin", MovementEpoch: 3, Position: { X: 3, Y: 11 } }, "warp epoch or position");
        Console.WriteLine("PASS map activation, cross-map movement filtering, reunion and cabin landing");
        Check((await moving.ExecuteAsync(new RequestResync(active.SessionId, 0))).Kind == ResultKind.Applied, "resync");
        // A new Farm root would orphan the Cabin's cached exit. No replacement frame is expected.
        var recoveredTime = await ReadFrame(clients[1], 12, LobbyProtocol.HostId);
        WorldProtocolTests.CheckWeather(recoveredTime, 4, rain, (await moving.InspectAsync()).World.Calendar);
        WorldProtocolTests.CheckLuck(await ReadFrame(clients[1], 13, LobbyProtocol.HostId), 1, conditions.Luck.Value);
        PlayerProtocolTests.CheckBag(await PrivateFrame(1, 2), 2, 39, active);
        Console.WriteLine("PASS active resync keeps the cabin parent and restores position, facing, clock and private state");
        await moving.SetPlayerBanAsync(new(2, true, 0));
        await ReadFrame(clients[0], 19, 2);
        Console.WriteLine("PASS rejoin creates fresh clock, live ban removes peer");
    }
    finally
    {
        cancel.Cancel();
        await run;
        foreach (var client in clients) client.Shutdown("done");
    }
}

var lateWorld = farm with { Calendar = farm.Calendar with { TimeOfDay = 2540 } };
await using (var clock = await ServerEngine.CreateAsync(new Store(),
    new ServerOptions { TimePerTenMinutes = TimeSpan.FromMilliseconds(450) }, initialWorld: lateWorld))
{
    var transport = new LobbyServer(clock, 0);
    using var cancel = new CancellationTokenSource();
    var run = transport.RunAsync(cancel.Token);
    var client = Client();
    try
    {
        await Connect(client, transport.Port);
        await Task.Delay(550);
        Check((await clock.InspectAsync()).World.Calendar == lateWorld.Calendar, "lobby advanced the world");
        var p = lateWorld.Players[0];
        var request = client.CreateMessage();
        request.Write(SelectionTests.Request(new(p.Id, p.Name, p.HomeLocationId, p.Facing,
            Resume: LobbySnapshot.Resume("Farm", p.ResumePosition, lateWorld.Calendar))));
        client.SendMessage(request, NetDeliveryMethod.ReliableOrdered);
        client.Recycle(await Receive(client, NetIncomingMessageType.Data));
        client.Recycle(await Receive(client, NetIncomingMessageType.Data));
        var state = await Receive(client, NetIncomingMessageType.Data);
        PlayerProtocolTests.CheckBag(state.ReadBytes(state.LengthBytes), 1, 40);
        client.Recycle(state);
        var update = await Receive(client, NetIncomingMessageType.Data);
        Check(update.Data[0] == 12 && BitConverter.ToInt32(update.Data, 35) == 2550, "automatic clock");
        client.Recycle(update);
        await Until(async () => (await clock.InspectAsync()).World.Calendar.DayId == 2);
        Check((await clock.InspectAsync()).OnlinePlayers.Length == 1, "day boundary disconnected client");
        var nextDay = (await clock.InspectAsync()).World.Calendar;
        Check(nextDay.DayId == lateWorld.Calendar.DayId + 1 && nextDay.TimeOfDay == 600, "overnight settlement");
        var boundary = await Receive(client, NetIncomingMessageType.Data);
        Check(boundary.Data[0] == 12 && BitConverter.ToInt32(boundary.Data, 35) == 2600, "02:00 time signal");
        client.Recycle(boundary);
        var forced = await Receive(client, NetIncomingMessageType.Data);
        using (var passoutReader = new BinaryReader(new MemoryStream(forced.ReadBytes(forced.LengthBytes))))
        {
            Check(passoutReader.ReadByte() == 29 && passoutReader.ReadInt64() == -2 && passoutReader.ReadInt32() == 15 && passoutReader.ReadString() == "Cabin" &&
                passoutReader.ReadInt32() == 5 && passoutReader.ReadInt32() == 7 && passoutReader.ReadBoolean() && passoutReader.BaseStream.Position == passoutReader.BaseStream.Length,
                "passout did not target assigned bed");
        }
        client.Recycle(forced);
        Console.WriteLine("PASS lobby pause, real-time world delta, forced recovery and overnight session retention");
    }
    finally
    {
        cancel.Cancel();
        await run;
        client.Shutdown("done");
    }
}

await using var engine = await ServerEngine.CreateAsync(new Store());
var owner = Guid.NewGuid();
await engine.ExecuteAsync(new OpenSession(owner));
await engine.ExecuteAsync(new JoinPlayer(owner, 1));
await engine.CustomizePlayerAsync(new(2, name, 0, 0));
var initial = await engine.InspectAsync();
var server = new LobbyServer(engine, 0);
using var stop = new CancellationTokenSource();
var loop = server.RunAsync(stop.Token);
var a = Client();
var b = Client();
var c = Client();
var rival = Client();
var late = Client();
var pending = Client();
try
{
    var first = await Connect(a, server.Port);
    Check(first.SequenceEqual(LobbyProtocol.Encode(new(initial.World.Calendar, [preview with { Id = 2 }]))),
        "occupied player visible or stale profile");
    Console.WriteLine("PASS UDP discovery, handshake, fragmented roster and occupied player filtering");
    await Connect(rival, server.Port);
    var selected = SelectionTests.Compress(SelectionTests.Request(preview with { Id = 2 }));
    void SendSelection(NetClient client)
    {
        var msg = client.CreateMessage();
        msg.Write(selected);
        client.SendMessage(msg, NetDeliveryMethod.ReliableOrdered);
    }
    SendSelection(a);
    var map = await Receive(a, NetIncomingMessageType.Data);
    Check(map.DeliveryMethod == NetDeliveryMethod.ReliableOrdered, "unreliable scene");
    MapTests.Farm(map.ReadBytes(map.LengthBytes));
    a.Recycle(map);
    var intro = await Receive(a, NetIncomingMessageType.Data);
    Check(intro.DeliveryMethod == NetDeliveryMethod.ReliableOrdered, "unreliable introduction");
    IntroductionTests.Read(intro.ReadBytes(intro.LengthBytes), initial.World.Calendar, 0, initial.World.Conditions.Luck.Value);
    a.Recycle(intro);
    var own = await Receive(a, NetIncomingMessageType.Data);
    Check(own.Data[0] == 0 && BitConverter.ToInt64(own.Data, 13) == 2, "private state ordering");
    a.Recycle(own);
    Console.WriteLine("PASS ordered UDP map then host, team and world introduction");
    SendSelection(a);
    SendSelection(rival);
    await Until(async () => (await engine.InspectAsync()).Sessions.Count(s => s.Phase == SessionPhase.Closed) == 1);
    var joined = await engine.InspectAsync();
    Check(joined.Sessions.Count(s => s.Phase == SessionPhase.Active && s.PlayerId == 2) == 1 &&
        joined.World.Revision == initial.World.Revision + 1 && joined.OnlinePlayers.Length == 2, "racing selections");
    Check((await Connect(late, server.Port))[25] == 0, "reserved role was advertised");
    while (a.ReadMessage(out var afterReplay))
    {
        Check(afterReplay.MessageType != NetIncomingMessageType.Data, "duplicate scene on replay");
        a.Recycle(afterReplay);
    }
    late.Disconnect("done");
    a.Disconnect("done");
    await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Length == 1);
    Console.WriteLine("PASS competing selections, replay, filtered roster and release");
    await Until(async () => (await engine.InspectAsync()).Sessions.Count(s => s.Phase == SessionPhase.Lobby) == 0);
    await engine.SetPlayerBanAsync(new(2, true, 0));
    var empty = await Connect(b, server.Port);
    Check(empty.Length == 26 && empty[25] == 0, "banned player visible");
    Console.WriteLine("PASS reconnect and ban filtering");
    var request = b.CreateMessage();
    request.Write(selection);
    b.SendMessage(request, NetDeliveryMethod.ReliableOrdered);
    await Until(async () => (await engine.InspectAsync()).Sessions.All(s => s.Phase != SessionPhase.Lobby));
    var view = await engine.InspectAsync();
    Check(view.OnlinePlayers is [{ PlayerId: 1 }] && view.OnlinePlayers[0].SessionId == owner, "untrusted selection claimed a player");
    Console.WriteLine("PASS malformed selection closes lobby without claiming a role");
    await engine.SetPlayerBanAsync(new(2, false, 1));
    Check((await Connect(c, server.Port))[25] == 1, "role not released");
    SendSelection(c);
    await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Length == 2);
    await engine.SetPlayerBanAsync(new(2, true, 2));
    await Until(() =>
    {
        while (c.ReadMessage(out var message)) c.Recycle(message);
        return Task.FromResult(c.ConnectionStatus == NetConnectionStatus.Disconnected);
    });
    await engine.SetPlayerBanAsync(new(2, false, 3));
    await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Length == 1);
    Console.WriteLine("PASS rejoin and live ban revoke transport and active role");
    await Connect(pending, server.Port);
    SendSelection(pending);
    await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Length == 2);
}
finally
{
    stop.Cancel();
    await loop;
    foreach (var client in new[] { a, b, c, rival, late, pending }) client.Shutdown("done");
}
var final = await engine.InspectAsync();
Check(final.Sessions.All(s => s.Id == owner || s.Phase == SessionPhase.Closed) && final.OnlinePlayers.Length == 1, "shutdown leaked session");
Check((await engine.EventsAsync()).Count(e => e.Payload is SessionClosed) == 6, "expected one close per connection");
Console.WriteLine("PASS lobby cleanup on disconnect and shutdown");

sealed class Store : ISnapshotStore
{
    public Task<WorldSnapshot?> LoadAsync() => Task.FromResult<WorldSnapshot?>(null);
    public Task WriteAsync(Guid saveId, WorldSnapshot snapshot) => Task.CompletedTask;
}
