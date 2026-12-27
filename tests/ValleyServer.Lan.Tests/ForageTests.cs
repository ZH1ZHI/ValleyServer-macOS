using System.Buffers.Binary;
using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class ForageTests
{
    private static readonly Position Wood = new(56, 20);
    private static readonly Position Stone = new(57, 20);

    private static byte[] Request(long sender, Position tile, NetVersion clock, NetVersion creation = default,
        string location = "Farm")
    {
        var item = new MapForage(new(location, tile, ResourceNodeKind.Forage, 1, 1), new("wood", 5));
        var frame = LobbyProtocol.ForageEdit(item, NetEdit.Remove, clock, creation);
        BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(1), sender);
        return frame;
    }

    private static async Task Minerals()
    {
        var world = LobbySnapshot.NewFarm();
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        var mine = MineSite.First.LocationId;
        foreach (long id in new[] { 1L, 2L })
        {
            lan.Send(id, WorldProtocolTests.Warp(id, "Mine", 23, 10, 36));
            await lan.Expect(id, 3, skipOthers: true);
            lan.Send(id, WorldProtocolTests.Warp(id, mine, 6, 6, 36));
            await lan.Expect(id, 3, skipOthers: true);
        }
        // The second floor has the same schema. Sending a deletion for
        // that floor from upstairs must not advance the active root clock.
        lan.Send(1, Request(1, new(7, 6), new(0, 50), location: MineSite.Second.LocationId));
        var deposit = new Position(9, 5);
        var claim = Request(1, deposit, new(0, 1), location: mine);
        lan.Send(1, claim);
        lan.Send(1, claim);
        var removed = FarmObjectDelta.ReadOutdoor(await lan.Expect(2, 6, -2, true), -2, mine);
        Check(removed is { Clock.Host: 1 } && removed.Tile == deposit, "wrong mineral removal");
        lan.Send(2, Request(2, deposit, new(0, 1), location: mine));
        lan.Send(2, LobbyProtocol.Frame(10, w => { w.Write(0L); w.Write((short)0); w.Write("next"); }, 2));
        await lan.Expect(1, 10, 2, true);
        var state = (await engine.InspectAsync()).World;
        Check(state.ItemFlows!.Single().Item == new ItemStack("cc-80", 1) &&
            state.Entities!.Resources.Count(r => r.LocationId == mine) == 1 &&
            state.Entities.Resources.Count(r => r.LocationId == MineSite.Second.LocationId) == 4 &&
            state.Entities.Drops.IsEmpty && MineSite.First.Health(state) == MineSite.MaxHealth,
            "same-key mineral race, cross-floor claim or encounter interference");
        InitialWorld.Validate(state);
        Console.WriteLine("PASS two miners see one quartz award without mutating the lower floor or encounter");
    }

    public static async Task Outdoors()
    {
        await Minerals();
        var world = LobbySnapshot.NewFarm();
        var sites = world.Locations.Where(l => l.Id != "Farm" && !l.ForageSites.IsDefaultOrEmpty)
            .SelectMany(l => l.ForageSites.Select(site => (l.Id, Site: site))).ToArray();
        Position Permanent(string id) => sites.Single(s => s.Id == id && s.Site.Season == null).Site.Tile;
        Check(sites.Select(s => s.Id).Distinct().Count() == 13 && sites.Length == 48 &&
            world.Entities!.Resources.Length == 37, "new outdoor sites");
        foreach (var (id, site) in sites)
        {
            var request = Request(1, site.Tile, new(0, 9), location: id);
            Check(FarmObjectDelta.ReadOutdoor(request, 1, id) is { Action: ObjectAction.Remove } parsed &&
                parsed.Tile == site.Tile && FarmObjectDelta.ReadOutdoor(request, 2, id) == null &&
                ClientMap.Supported.Keys.Where(k => k != id).All(k => FarmObjectDelta.ReadOutdoor(request, 1, k) == null)
                && FarmObjectDelta.Read(request, 1) == null, "map scope " + id);
            for (int i = 0; i < request.Length; i++)
                Check(FarmObjectDelta.ReadOutdoor(request.AsSpan(0, i), 1, id) == null, "truncated outdoor edit");
            var future = Request(1, site.Tile, new(0, 9), new(1, 0), id);
            var add = LobbyProtocol.ForageEdit(new(new(id, site.Tile, ResourceNodeKind.Forage, 1, 1), site.Reward),
                NetEdit.Add, new(0, 9), new(0, 9));
            Check(FarmObjectDelta.ReadOutdoor(future, 1, id) == null &&
                FarmObjectDelta.ReadOutdoor(add, -2, id) == null, "future key or unauthorised placement");
        }
        Console.WriteLine("PASS thirteen forage maps, identity binding, truncation, future reference and wrong-map rejection");

        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        foreach (long id in new long[] { 1, 2 })
        {
            lan.Send(id, WorldProtocolTests.Warp(id, "BusStop", 12, 24, 36));
            await lan.Expect(id, 3, 0);
            if (id == 2) await lan.Expect(2, 0, 1);
            await lan.Expect(3 - id, 0, id);
        }
        lan.Send(2, WorldProtocolTests.Warp(2, "Farm", 77, 17, 32));
        await lan.Expect(1, 0, 2);
        Position pile = Permanent("BusStop");
        var pickup = Request(1, pile, new(0, 1), location: "BusStop");
        // Same schema and in-range tile, but a different active map.
        lan.Send(1, Request(1, pile, new(0, 800), location: "Backwoods"));
        lan.Send(1, SelectionTests.Compress(pickup));
        lan.Send(1, pickup);
        await lan.Expect(1, 0, -2);
        lan.Send(1, LobbyProtocol.Frame(10, w => { w.Write(0L); w.Write((short)0); w.Write("away"); }, 1));
        await lan.Expect(2, 10, 1);
        lan.Send(2, WorldProtocolTests.Warp(2, "BusStop", 12, 24, 32));
        var removal = FarmObjectDelta.ReadOutdoor(await lan.Expect(2, 6, -2), -2, "BusStop");
        Check(removal is { Clock.Host: 1, Clock.Client: 0, Creation: { Host: 0, Client: 0 } } && removal.Tile == pile,
            "cached location did not reconcile");
        await lan.Expect(2, 0, 1);
        await lan.Expect(1, 0, 2);
        var state = await engine.InspectAsync();
        Check(state.World.ItemFlows!.Single().RuleReference == "forage:BusStop:13:23" &&
            state.World.Entities!.Resources.Length == world.Entities!.Resources.Length - 1, "off-map claim, replay or missing award");
        Console.WriteLine("PASS independent outdoor clocks, no remote pickup broadcast and cached removal on return");

        lan.Send(1, WorldProtocolTests.Warp(1, "Town", 2, 54, 36));
        await lan.Expect(1, 3, 0);
        await lan.Expect(1, 12, -2);
        await lan.Expect(2, 0, 1);
        var player = (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1);
        var town = Permanent("Town");
        Check(!await engine.CollectForageAtAsync(player.SessionId, player.MovementEpoch, "Farm", town, 1, 12) &&
            !await engine.CollectForageAtAsync(player.SessionId, player.MovementEpoch - 1, "Town", town, 1, 12),
            "collection accepted an old scene");
        await engine.ExecuteAsync(new RequestResync(player.SessionId, 0));
        var farmFrame = await lan.Expect(1, 3, 0);
        var townFrame = await lan.Expect(1, 3, 0);
        Check(farmFrame.AsSpan().IndexOf(@"Maps\Farm"u8) > 0 && townFrame.AsSpan().IndexOf(@"Maps\Town"u8) > 0 &&
            new NetReader(townFrame.AsSpan(15)).Version(root: true) == new NetVersion(1, 0),
            "resync omitted the active outdoor scene");
        await lan.Expect(1, 12, -2);
        await lan.Expect(1, 13, -2);
        await lan.Expect(1, 0, -2);
        lan.Send(1, Request(1, town, new(0, 400), location: "Town"));
        lan.Send(1, LobbyProtocol.Frame(10, w => { w.Write(0L); w.Write((short)0); w.Write("old"); }, 1));
        await lan.Expect(2, 10, 1);
        Check((await engine.InspectAsync()).World.ItemFlows!.Count == 1, "stale town pickup");
        lan.Send(1, Request(1, town, new(1, 1), location: "Town"));
        await lan.Expect(1, 0, -2);
        state = await engine.InspectAsync();
        Check(state.World.ItemFlows!.Count == 2 && state.World.ItemFlows.Last().RuleReference == "forage:Town:3:53" &&
            state.World.Players.Single(p => p.Id == 1).Skills[SkillKind.Foraging].Experience == 7 &&
            state.World.Entities!.Resources.Count(n => n.LocationId == "Farm") == 4, "resync lost a pickup");
        InitialWorld.Validate(state.World);
        Console.WriteLine("PASS outdoor resync restores both roots and rejects old epochs without suppressing a fresh pickup");
    }

    public static async Task SeasonalRace()
    {
        const string location = "Mountain";
        var world = LobbySnapshot.NewFarm();
        var site = world.Locations.Single(l => l.Id == location).ForageSites.Single(s => s.Season == 0);
        Check(site.Reward == new ItemStack("cc-20", 1, ItemQuality.Silver), "spring leek");
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        byte[] Hint(int count = 1, int index = 0, int skill = 2, int level = 3, bool replace = false, bool extra = false) =>
            LobbyProtocol.Frame(0, w =>
            {
                w.Write(1L);
                w.Root(new(1, 1), root =>
                {
                    root.Fields(NetSchema.Farmer, 84, 85, 97);
                    root.Write(count);
                    root.Write(replace);
                    root.Block(points =>
                    {
                        points.Fields(10, index);
                        points.Write(skill);
                        points.Write(level);
                        if (extra) points.Write(false);
                    });
                    root.Fields(6, 2);
                    root.Write(770);
                    root.Write(level);
                });
            }, 1);
        var prediction = Hint();
        Check(FarmerDelta.ReadFrame(prediction, 1, 1) is { CheckState: true, Items: null } &&
            new[] { Hint(-1), Hint(11), Hint(index: 1), Hint(skill: 6), Hint(level: 0), Hint(level: 11),
                Hint(replace: true), Hint(extra: true) }.All(bytes => FarmerDelta.ReadFrame(bytes, 1, 1) == null),
            "bounded pending level-up hints");
        for (int n = 0; n < prediction.Length; n++)
            Check(FarmerDelta.ReadFrame(prediction.AsSpan(0, n), 1, 1) == null, "truncated level-up");
        lan.Send(1, prediction);
        PlayerProtocolTests.CheckBag(await lan.Expect(1, 0, -2), 1, 40);
        Check((await engine.InspectAsync()).World.Players.All(p => p.Skills[SkillKind.Foraging].Experience == 0),
            "predicted skill gain credited before the map edit");
        Console.WriteLine("PASS level-up predictions correct the owner's state without granting XP");
        foreach (int id in new[] { 1, 2 })
        {
            lan.Send(id, WorldProtocolTests.Warp(id, location, 15, 38, 36));
            await lan.Expect(id, 3, 0);
            await lan.Expect(id, 12, -2);
            if (id == 2) await lan.Expect(2, 0, 1);
            await lan.Expect(3 - id, 0, id);
        }
        await RaceFor(engine, lan, location, site);
        Console.WriteLine("PASS two UDP peers race for a silver leek, duplicate claims, unique XP and reconnect");
    }

    public static async Task HardwoodRace()
    {
        const string location = "Woods";
        var world = LobbySnapshot.NewFarm();
        var site = world.Locations.Single(l => l.Id == location).ForageSites.Single(s => s.Season == null);
        Check(site.Reward == new ItemStack("cc-709", 2), "loose hardwood pile");
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        foreach (int id in new[] { 1, 2 })
        {
            lan.Send(id, WorldProtocolTests.Warp(id, location, 54, 15, 36));
            await lan.Expect(id, 3, 0, true);
            await lan.Expect(3 - id, 0, id, true);
        }
        await RaceFor(engine, lan, location, site);
        Console.WriteLine("PASS hardwood double claims grant two units and one XP award across a reconnect");
    }

    private static async Task RaceFor(ServerEngine engine, LanFixture lan, string location, ForageSite site)
    {
        foreach (int id in new[] { 1, 2 })
        {
            var claim = Request(id, site.Tile, new(0, 1), location: location);
            lan.Send(id, claim);
            lan.Send(id, SelectionTests.Compress(claim));
            // Drain each ordered stream through a message following both copies.
            lan.Send(id, LobbyProtocol.Frame(10, w => { w.Write(0L); w.Write((short)0); w.Write("done"); }, id));
        }
        await lan.Expect(1, 10, 2, true);
        await lan.Expect(2, 10, 1, true);
        var view = await engine.InspectAsync();
        var grant = view.World.ItemFlows!.Single();
        var pickup = (ForageCollected)(await engine.EventsAsync()).Single(e => e.Payload is ForageCollected).Payload;
        Check(pickup.GrantId == grant.OperationId && grant.Item == site.Reward &&
            grant.Change.InventoryId == InventoryModel.BackpackId(pickup.PlayerId) &&
            view.World.Entities!.Inventories.SelectMany(i => i.Slots).Count(item => item == site.Reward) == 1 &&
            view.World.Players.All(p => p.Skills[SkillKind.Foraging].Experience == (p.Id == pickup.PlayerId ? 7 : 0)),
            "two claims and retries must credit exactly one owner");
        await lan.Drop(2);
        await lan.Expect(1, 19, 2, true);
        await lan.Join(2, scenes: 2);
        foreach (var player in (await engine.InspectAsync()).OnlinePlayers)
        {
            var maps = await engine.GetActiveMapsAsync(player.SessionId, player.PlayerId);
            Check(maps!.Forage.All(f => f.Node.LocationId != location || f.Node.Position != site.Tile),
                "rejoined player saw an already claimed forage item");
        }
        InitialWorld.Validate(view.World);
    }

    public static async Task Run()
    {
        var world = LobbySnapshot.NewFarm();
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        var player = (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1);
        var maps = (await engine.GetActiveMapsAsync(player.SessionId, 1))!;
        var wood = maps.Forage.Single(f => f.Node.Position == Wood);
        var prediction = Request(1, Wood, new(0, 5));
        Check(FarmObjectDelta.Read(prediction, 1) is { Action: ObjectAction.Remove, Dirt: null, Debris: null } &&
            FarmObjectDelta.Read(prediction, 2) == null, "forage identity");
        lan.Send(1, prediction);
        Check((await lan.Expect(1, 6)).SequenceEqual(LobbyProtocol.ForageEdit(wood, NetEdit.Add, new(1, 5), new(1, 0))),
            "out-of-reach prediction not restored");
        await lan.Expect(1, 0, -2);
        lan.Send(1, WorldProtocolTests.Warp(1, "Farm", 56, 21, 32));
        await lan.Expect(2, 0, 1);
        await lan.Expect(1, 0, 2);
        lan.Send(1, Request(1, Wood, new(1, 6))); // retired creation
        lan.Send(1, Request(1, Wood, new(1, 7), new(1, 0)));
        lan.Send(1, Request(1, Wood, new(1, 7), new(1, 0)));
        await lan.Expect(1, 0, -2);
        Check(FarmObjectDelta.Read(await lan.Expect(2, 6, -2), -2) is { Tile.X: 56, Creation: { Host: 0, Client: 0 } },
            "other client got the origin's creation version");
        var after = (await engine.InspectAsync()).World;
        Check(after.Entities!.Resources.Count(n => n.LocationId == "Farm") == 3 && after.ItemFlows!.Single().Item == new ItemStack("wood", 5) &&
            (await engine.EventsAsync()).Count(e => e.Payload is ForageCollected) == 1, "replayed pickup");
        Console.WriteLine("PASS forage rollback at distance, per-client replacement, stale reference and duplicate pickup");

        lan.Send(2, WorldProtocolTests.Warp(2, "Farm", 57, 21, 32));
        await lan.Expect(1, 0, 2);
        await lan.Expect(2, 0, 1);
        lan.Send(1, Request(1, Stone, new(1, 8)));
        lan.Send(2, Request(2, Stone, new(1, 9)));
        await Until(async () => (await engine.InspectAsync()).World.Entities!.Resources.Count(n => n.LocationId == "Farm") == 2);
        // The winning grant can commit before its inventory frame is flushed.
        // Drain through a transport resync before replacing the second peer.
        await engine.ExecuteAsync(new RequestResync(player.SessionId, 0));
        await lan.Expect(1, 3, 0, true);
        await lan.Expect(1, 12, -2);
        await lan.Expect(1, 13, -2);
        await lan.Expect(1, 0, -2);
        await lan.Expect(1, 0, 2);
        await lan.Drop(2);
        await lan.Expect(1, 19, 2);
        await lan.Join(2);
        var view = await engine.InspectAsync();
        var resumed = view.OnlinePlayers.Single(p => p.PlayerId == 2);
        var newMap = (await engine.GetActiveMapsAsync(resumed.SessionId, 2))!;
        Check(newMap.Forage.Length == 2 && newMap.Forage.All(p => p.Reward.DefinitionId.EndsWith("-seed")) &&
            view.World.Entities!.Inventories.Where(i => i.Id.StartsWith("player:")).Sum(i => i.Slots[1]!.Quantity) == 5 * world.Players.Length + 3 &&
            view.World.ItemFlows!.Count == 2, "racing pickup changed inventory twice or reappeared");
        Console.WriteLine("PASS concurrent forage claims, one grant and no respawn on rejoin");

        var entities = world.Entities!;
        var full = entities.Inventories.Select(bag => bag.Id == "player:1" ? bag with
        {
            Slots = bag.Slots.SetItem(0, new("wood", 98)).SetItem(9, new("stone", 1))
        } : bag).ToImmutableArray();
        await using var limited = await ServerEngine.CreateAsync(new Store(), initialWorld: world with
            { Entities = entities with { Inventories = full } });
        await using var locked = new LanFixture(limited);
        await locked.Join(1);
        locked.Send(1, WorldProtocolTests.Warp(1, "Farm", 56, 21, 32));
        locked.Send(1, prediction);
        Check((await locked.Expect(1, 6, -2)).SequenceEqual(LobbyProtocol.ForageEdit(wood, NetEdit.Add, new(1, 5), new(1, 0))),
            "full bag prediction not restored");
        await locked.Expect(1, 0, -2);
        var unchanged = (await limited.InspectAsync()).World;
        Check(unchanged.Entities!.Resources.Count(n => n.LocationId == "Farm") == 4 && unchanged.ItemFlows!.Count == 0 &&
            unchanged.Entities.Inventories.Single(i => i.Id == "player:1").Slots[0]!.Quantity == 98, "partial pickup");
        Console.WriteLine("PASS full bag restores the whole pile without partial credit");
    }
}
