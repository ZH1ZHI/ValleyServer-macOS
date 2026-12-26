using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class TravelTests
{
    private static void CheckActive(byte[] frame, ClientMap map, uint generation)
    {
        var r = NetReader.Frame(frame, 3, 0, out _);
        Check(r.Boolean() && r.Byte() == 1 && r.Version(root: true) == new NetVersion(generation, 0) && r.Byte() == 0 &&
            r.String(64) == map.Type && r.Boolean() && r.String(64) == @"Maps\" + (map.Asset ?? map.Id) &&
            !r.Boolean() && r.Boolean() && r.String(32) == map.Id && r.Valid, "wrong active location " + map.Id);
    }

    private static async Task BlockedArrival()
    {
        var world = LobbySnapshot.NewFarm();
        var fence = new WorldObjectState("old-fence", "Farm", new(77, 17), new("fence", 1))
            { Fixture = new(FixtureKind.Fence, Durability: FixtureState.Life) };
        world = world with { Entities = world.Entities! with { Objects = [fence] } };
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        lan.Send(1, WorldProtocolTests.Warp(1, "BusStop", 12, 24, 36));
        CheckActive(await lan.Expect(1, 3), ClientMap.Supported["BusStop"], 0);
        lan.Send(1, WorldProtocolTests.Warp(1, "Farm", 77, 17, 32));
        await Until(async () => !(await engine.InspectAsync()).OnlinePlayers.Any(p => p.LocationId == "BusStop"));
        var view = await engine.InspectAsync();
        Check(view.OnlinePlayers is [{ LocationId: "Farm", MovementEpoch: 2 }], "blocked landing disconnected the player");
        var tile = view.OnlinePlayers.Single().Position;
        Check(Math.Abs(tile.X - 77) + Math.Abs(tile.Y - 17.25) == 1 &&
            view.World.Entities!.Objects.Single() == fence, "expected a nearby landing without moving the fence");
        var r = NetReader.Frame(await lan.Expect(1, 0, -2), 0, -2, out _);
        Check(r.Int64() == 1 && r.Root(NetSchema.Farmer, out _).Has(1) &&
            r.Fields(NetSchema.Position).Has(0) && r.Single() == tile.X * 64 && r.Single() == tile.Y * 64,
            "authoritative position not sent to owner");
        Console.WriteLine("PASS UDP return to an obstructed farm entrance preserves the session and corrects the landing");
    }

    private static async Task ReserveArrival()
    {
        var world = LobbySnapshot.NewFarm();
        world = world with { Players = world.Players.SetItem(0, world.Players[0] with { ResumePosition = new(76, 17) }) };
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        var sign = new WorldObjectState("predicted", "Farm", new(77, 17), new("sign", 1));
        var place = LobbyProtocol.Frame(6, w =>
        {
            w.Write(false); w.Write("Farm");
            w.Root(new(0, 12), root =>
            {
                root.Fields(51, 16);
                root.Edit(NetEdit.Add, new(0, 12), key => { key.Write(77f); key.Write(17f); },
                    obj => LobbyProtocol.WriteObjectAt(obj, sign, 1));
            });
        }, 1);
        Check(FarmObjectDelta.Read(place, 1)?.Item == "sign", "bad placement frame");
        lan.Send(1, place);
        await lan.Expect(1, 0, -2, true);
        var result = (await engine.InspectAsync()).World.Entities!;
        Check(result.Objects.IsEmpty && result.Inventories.Single(b => b.Id == InventoryModel.BackpackId(1))
            .Slots[10]?.DefinitionId == "sign", "entrance placement consumed an item or blocked the arrival");
        Console.WriteLine("PASS UDP placement protects farm arrival tiles without consuming the item");
    }

    public static async Task Run()
    {
        await ReserveArrival();
        await BlockedArrival();
        var trial = LobbySnapshot.PracticeWorld(WalletMode.Shared, 2);
        var world = LobbySnapshot.NewFarm() with { Revision = 1, TeamFlags = trial.TeamFlags };
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        var actor = (await engine.InspectAsync()).OnlinePlayers.Single();
        var entry = (await engine.GetActiveMapsAsync(actor.SessionId, 1))!;
        var scenes = ClientMap.Supported;
        var initial = (await engine.InspectAsync()).World;
        foreach (int item in StandardBundles.ObjectIds)
        {
            string id = StandardBundles.ItemId(item);
            Check(initial.Entities!.ItemDefinitions.Any(d => d.Id == id) && LobbyProtocol.Mapped(new(id, 1)),
                "missing offering " + item);
        }
        Check(entry.Locations.Length == 2 && entry.StaticLocations.Length == scenes.Count, "static scene scope");
        // These use the client map's door interaction on the way in. The other
        // destinations are reached by walking onto a server-advertised exit.
        var doors = new Dictionary<string, (string Street, int X, int Y)>
        {
            ["SeedShop"] = ("Town", 6, 29), ["SamHouse"] = ("Town", 4, 23),
            ["HaleyHouse"] = ("Town", 2, 24), ["Saloon"] = ("Town", 14, 24),
            ["Blacksmith"] = ("Town", 5, 19), ["Hospital"] = ("Town", 10, 19),
            ["FishShop"] = ("Beach", 5, 9), ["ScienceHouse"] = ("Mountain", 6, 24),
            ["WizardHouse"] = ("Forest", 8, 24),
            ["BoatTunnel"] = ("FishShop", 6, 12),
            ["Greenhouse"] = ("Farm", 10, 22), ["AnimalShop"] = ("Forest", 13, 19)
        };
        foreach (var (name, map) in scenes)
        {
            var routes = Travel.From(name, entry);
            // Mine shafts leave through an interactive ladder, not a walk trigger.
            if (name is "UndergroundMine1" or "UndergroundMine2")
                Check(routes.Length == 0 && map.Indoors && map.Type == "StardewValley.Locations.MineShaft",
                    "unexpected mine shortcut");
            else Check(routes.Length != 0 && routes.DistinctBy(p => (p.X, p.Y)).Count() == routes.Length, "ambiguous exit");
            foreach (var link in routes)
            {
                var dest = scenes[link.Destination];
                Check(dest.Contains(new(link.ToX, link.ToY + 0.25)) &&
                    link.X >= -1 && link.X <= map.Width && link.Y >= -1 && link.Y <= map.Height, "out-of-range exit");
                if (name == "Cabin") continue; // entered through the building
                if (doors.TryGetValue(name, out var door))
                    Check(door.Street == dest.Id && map.Indoors, "wrong door return " + name);
                else
                    Check(Travel.From(dest.Id, entry).Any(reverse => reverse.Destination == name), "one-way " + dest.Id);
            }
            Check(WarpRequest.Read(WorldProtocolTests.Warp(1, name, map.Width, 0, 32), 1) == null &&
                  WarpRequest.Read(WorldProtocolTests.Warp(1, name, 0, map.Height, 32), 1) == null, "bounds");
        }
        var old = entry with { StaticLocations = InitialWorld.Create().Locations };
        Check(Travel.From("Farm", old).Length == 0, "exit to a missing location in a previous world");
        Check(WarpRequest.Read(WorldProtocolTests.Warp(1, "../Town", 1, 1, 36), 1) == null &&
              WarpRequest.Read(WorldProtocolTests.Warp(1, "busStop", 1, 1, 36), 1) == null, "noncanonical location");
        Console.WriteLine("PASS static travel graph, return paths, legacy maps, canonical IDs and client map bounds");

        string current = "Farm";
        var activations = new Dictionary<string, uint>();
        uint weather = 0;
        string[] route = [
            "Backwoods", "BusStop", "Backwoods", "Mountain", "Town", "Forest", "Farm",
            "BusStop", "Desert", "BusStop", "Town", "SeedShop", "Town", "Hospital", "Town",
            "SamHouse", "Town", "HaleyHouse", "Town", "Blacksmith", "Town", "Saloon", "Town",
            "CommunityCenter", "Town", "Beach", "FishShop", "Beach", "IslandSouth", "Beach", "Town",
            "Mountain", "Mine", "Mountain", "ScienceHouse", "Mountain", "Railroad", "Mountain",
            "Backwoods", "Farm", "Forest", "Woods", "Forest", "AnimalShop", "Forest", "Town", "BusStop", "Farm"
        ];
        foreach (string next in route)
        {
            var link = doors.TryGetValue(next, out var door) && door.Street == current
                ? new TravelLink(0, 0, next, door.X, door.Y)
                : Travel.From(current, entry).First(l => l.Destination == next);
            lan.Send(1, WorldProtocolTests.Warp(1, next, link.ToX, link.ToY, (byte)(next == "Farm" ? 32 : 36)));
            if (next != "Farm")
            {
                uint previous = activations.GetValueOrDefault(next);
                CheckActive(await lan.Expect(1, 3), scenes[next], previous);
                activations[next] = previous + 1;
            }
            if (scenes[next].Region != scenes[current].Region)
                WorldProtocolTests.CheckWeather(await lan.Expect(1, 12), ++weather, world.Conditions.Regions[scenes[next].Region]);
            await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single() is var player &&
                player.LocationId == next && player.Position == new Position(link.ToX, link.ToY + 0.25));
            current = next;
        }
        Check((await engine.InspectAsync()).OnlinePlayers.Single().MovementEpoch == route.Length,
            "travel did not advance the epoch for each map");
        Console.WriteLine($"PASS {route.Length} UDP warps, door entries, special maps, region changes and farm return");
    }
}
