using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class ContractFixtures
{
    public static async Task Create(string path, WorldSnapshot world)
    {
        Directory.CreateDirectory(path);
        // Only the independent host's own numeric contract goes into this
        // temporary file. The game compares it against its installed menu.
        File.WriteAllLines(Path.Combine(path, "suggested-gifts"), ResidentProfile.All.Select(profile =>
        {
            var gift = LobbyProtocol.SuggestedGift(profile);
            return $"{profile.Name}/{gift.Id}/{profile.PreferredPoints}";
        }));
        File.WriteAllLines(Path.Combine(path, "standard-bundles"), StandardBundles.All.Select(b =>
        {
            string slots = b.Price > 0 ? $"-1 {b.Price} {b.Price}" :
                string.Join(" ", b.Items.Select(i => $"{i.ObjectId} {i.Count} {(int)i.Minimum}"));
            return $"{b.Id}/{b.Room}/{b.Needed}/{slots}";
        }));
        void Write(string name, byte[] data) => File.WriteAllBytes(Path.Combine(path, name), data);
        await using var server = await ServerEngine.CreateAsync(new FileSnapshotStore(Path.Combine(path, "store")), initialWorld: world);
        var session = Guid.NewGuid();
        await server.ExecuteAsync(new OpenSession(session));
        await server.ExecuteAsync(new ReservePlayer(session, 1, 0));
        var maps = await server.GetEntryMapsAsync(session, 1) ?? throw new InvalidOperationException("Reservation");
        Write("farm", LobbyProtocol.IntroduceLocations(maps).Single());
        // A returning player receives the saved location before the host is known.
        var center = maps.StaticLocations.Single(l => l.Id == "CommunityCenter");
        Write("preload-cc", LobbyProtocol.IntroduceLocations(maps with
        {
            ResumeLocationId = center.Id,
            Locations = [center]
        }).Single());
        Write("host", LobbyProtocol.IntroduceServer(maps with
        {
            State = maps.State with { DeepestMineFloor = 1 }
        }, worldMineDepth: 2));
        Write("world-depth", LobbyProtocol.WorldMineDepth(2, 3));
        foreach (var location in maps.StaticLocations.Where(l => l.Id is not ("Farm" or "Cabin")))
            Write("scene-" + location.Id, LobbyProtocol.ActivateMap(maps with
            {
                ResumeLocationId = location.Id,
                Locations = [location],
                State = maps.State with { MineTargetHealth = MineSite.At(location.Id)?.StartingHealth }
            }, mineHealth: MineEncounter.MaxHealth));
        foreach (var location in maps.StaticLocations)
        {
            var date = maps.State.Calendar with { TimeOfDay = 900 };
            if (ResidentSchedule.ResidentAt(location.Id, date, maps.State.Conditions) is { } resident)
                Write("resident-" + location.Id, LobbyProtocol.ResidentMove(location.Id, resident, 1));
        }
        foreach (int hour in new[] { 900, 1600 })
        {
            var ranch = ResidentSchedule.ResidentsAt("AnimalShop", new Calendar(1, 0, 3, hour), maps.State.Conditions);
            Write("ranch-" + hour, LobbyProtocol.ResidentMove("AnimalShop", ranch.Single(r => r.Name == "Marnie"),
                hour == 900 ? 2u : 3u));
        }
        foreach (int hour in new[] { 900, 1700 })
        {
            var workers = ResidentSchedule.ResidentsAt("ScienceHouse", new Calendar(1, 0, 3, hour), maps.State.Conditions);
            Write("carpenter-" + hour, LobbyProtocol.ResidentMove("ScienceHouse", workers.Single(r => r.Name == "Robin"),
                hour == 900 ? 2u : 3u));
        }
        var shaft = maps.StaticLocations.Single(l => l.Id == "UndergroundMine1");
        Write("open-shaft", LobbyProtocol.ActivateMap(maps with
        {
            ResumeLocationId = shaft.Id,
            Locations = [shaft],
            State = maps.State with { MineTargetHealth = 0 }
        }));
        Write("open-ladder", LobbyProtocol.MineLadder(MineSite.First, 1));
        File.WriteAllLines(Path.Combine(path, "mine-enemies"), MineSite.Floors.Select(s => s.Enemy?.Name ?? ""));
        File.WriteAllLines(Path.Combine(path, "mine-routes"), MineSite.Floors.Select(s =>
            FormattableString.Invariant($"{s.Floor} {s.Width} {s.Height} {s.Entrance.X} {s.Entrance.Y} {s.Target.X} {s.Target.Y} {s.Ladder.X} {s.Ladder.Y} {s.Elevator?.X ?? 0} {s.Elevator?.Y ?? 0} {s.StartingHealth}")));
        Write("mine-hit", LobbyProtocol.EncounterUpdate(1));
        Write("mine-defeat", LobbyProtocol.EncounterUpdate(0));
        Write("clock", LobbyProtocol.WorldTime(1, 610));
        await server.ExecuteAsync(new JoinPlayer(session, 1));
        var state = (await server.GetPrivatePlayerStateAsync(session, 1))!;
        var version = new NetVersion(0, 1);
        state = state with { DeepestMineFloor = 1 };
        Write("bag", LobbyProtocol.PrivateUpdate(1, version, LobbyProtocol.PlayerChanges(null, state, version)));
        void UpgradedTools(string fixture, string first, string second)
        {
            var tools = state.Backpack.Slots.ToBuilder();
            for (int i = 0; i < 4; i++)
            {
                tools[i] = new(first, 1, Instance: new(Guid.NewGuid(), i + 1));
                tools[i + 4] = new(second, 1, Instance: new(Guid.NewGuid(), i + 1,
                    Charge: second == "watering-can" ? 7 : null));
            }
            var graded = state with { Backpack = state.Backpack with { Slots = tools.ToImmutable() } };
            Write(fixture, LobbyProtocol.PrivateUpdate(1, version, LobbyProtocol.PlayerChanges(null, graded, version)));
        }
        UpgradedTools("upgraded-tools", "tool", "watering-can");
        UpgradedTools("upgraded-axes", "axe", "pickaxe");
        Write("owner-depth", LobbyProtocol.PrivateUpdate(1, new(0, 2),
            LobbyProtocol.PlayerChanges(state, state with { DeepestMineFloor = 2 }, new(0, 2))));
        var tile = new SoilTile("Farm", new(60, 18), 1, false, 1);
        Write("till", LobbyProtocol.SoilUpdate(tile, true, 1, new(1, 0)));
        Write("water", LobbyProtocol.SoilUpdate(tile with { IsWet = true, Version = 2 }, false, 2, new(1, 0), tile));
        Write("chest", LobbyProtocol.ChestUpdate(new("Farm", new(60, 19), 0x077bbe), NetEdit.Add, new(3, 0), new(3, 0)));
        Write("jar", LobbyProtocol.FarmObjectUpdate(new("jar", "Farm", new(61, 18), new("preserver", 1)),
            NetEdit.Add, new(4, 0), new(4, 0)));
        var id = Guid.NewGuid();
        Write("drop", LobbyProtocol.DropUpdate(id, new(id.ToString("N"), "Farm", new(60, 17), new("wood", 2), 1),
            new(5, 0), new(5, 0)));
        var shipped = new ShippingEntry(Guid.NewGuid(), 1, 1, new("wood", 4), 2);
        Write("sold", LobbyProtocol.ShippingUpdate(new(1, [shipped]), new(7, 0)));
        Write("empty", LobbyProtocol.ShippingUpdate(new(2, []), new(8, 0)));
        Write("pickup", LobbyProtocol.DropUpdate(id, null, new(5, 0), new(6, 0)));
    }

    public static void Validate(string path)
    {
        byte[] Read(string name) => File.ReadAllBytes(Path.Combine(path, name));
        using (var crops = new BinaryReader(File.OpenRead(Path.Combine(path, "plantings"))))
        {
            int count = 0;
            var unsupported = new List<string>();
            while (crops.BaseStream.Position < crops.BaseStream.Length)
            {
                string seed = crops.ReadString();
                var payload = crops.ReadBytes(crops.ReadInt32());
                using var wire = new MemoryStream();
                using var w = new BinaryWriter(wire);
                var version = new NetVersion(0, 19);
                version.Write(w);
                w.Write("StardewValley.Crop");
                w.Write(payload);
                var reader = new NetReader(wire.ToArray());
                var expected = seed switch { "472" => "turnip-seed", "473" => "bean-seed", _ => "seed-" + seed };
                if (!LobbyProtocol.ReadPlanting(ref reader, version, out string? actual) || actual != expected)
                    unsupported.Add(seed);
                count++;
            }
            if (unsupported.Count != 0 || count < 50)
                throw new InvalidDataException($"Client crop profiles {count}, mismatches {string.Join(", ", unsupported)}");
            Console.WriteLine($"PASS {count} installed client planting profiles, including wild and named seeds");
        }
        FarmerDelta? Input(string key) => FarmerDelta.ReadFrame(LobbyProtocol.Frame(0, w =>
            { w.Write(1L); w.Write(Read(key)); }, 1), 1, 1);
        if (Input("npc-talk") is not { Resident: { Name: "Pierre", GiftDay: null, Insert: true } } ||
            Input("npc-gift") is not { Resident: { Name: "Pierre", GiftDay: 1, Insert: false }, Items.Counts.Count: 1 })
            throw new InvalidDataException("Missing resident interactions");
        Console.WriteLine("PASS independent reader accepts original NPC dialogue and a one-item gift");
        var prediction = LobbyProtocol.Frame(0, w => { w.Write(1L); w.Write(Read("predict-depth")); }, 1);
        if (FarmerDelta.ReadFrame(prediction, 1, 2) is not { Tile: { X: 4, Y: 6 }, CheckState: true })
            throw new InvalidDataException("Dropped movement or trusted client mine depth");
        Console.WriteLine("PASS depth predictions from the original client preserve concurrent movement");
        var bag = LobbyProtocol.Frame(0, w => { w.Write(1L); w.Write(Read("refill")); }, 1);
        if (FarmerDelta.ReadFrame(bag, 1, 1) is not { RefillSlot: 3 }) throw new InvalidDataException("Refill request");
        InventoryDelta? Inventory(string name)
        {
            var edit = LobbyProtocol.Frame(0, w => { w.Write(1L); w.Write(Read(name)); }, 1);
            return FarmerDelta.ReadFrame(edit, 1, 1)?.Items;
        }
        using (var checks = new BinaryReader(new MemoryStream(Read("smith-offers"))))
        {
            for (int i = 0; i < 16; i++)
            {
                var plan = SmithUpgrade.At(checks.ReadInt32());
                if (plan == null || plan.BarId != "cc-" + checks.ReadString() ||
                    SmithUpgrade.BarCount != checks.ReadInt32() || plan.Gold != checks.ReadInt32())
                    throw new InvalidDataException("Tool upgrade price or material mismatch");
            }
            Console.WriteLine("PASS sixteen smith prices and materials from the installed shop");
        }
        var graded = Inventory("tool-replacements");
        var axes = Inventory("axe-replacements");
        for (int i = 0; i < 4; i++)
        {
            if (axes?.Replaced.GetValueOrDefault(i) != new ItemHint("axe", ItemQuality.Normal, 1, i + 1) ||
                axes.Replaced.GetValueOrDefault(i + 4) != new ItemHint("pickaxe", ItemQuality.Normal, 1, i + 1) ||
                graded?.Replaced.GetValueOrDefault(i) != new ItemHint("tool", ItemQuality.Normal, 1, i + 1) ||
                graded.Replaced.GetValueOrDefault(i + 4) != new ItemHint("watering-can", ItemQuality.Normal, 1,
                    i + 1, 55 + 15 * i)) throw new InvalidDataException("Tool grade " + (i + 1));
        }
        Console.WriteLine("PASS original client item identities for sixteen upgraded tools");
        var purchase = Inventory("retail-items");
        if (purchase?.Replaced.GetValueOrDefault(9) is not { Id: "ore", Quantity: 2 } ||
            purchase.Replaced.GetValueOrDefault(11) is not { Id: "bait", Quantity: 3 })
            throw new InvalidDataException("Retail items");
        var sale = Inventory("retail-sale");
        if (sale?.Counts.GetValueOrDefault(9) != 1 || !sale.Replaced.TryGetValue(11, out var empty) || empty != null)
            throw new InvalidDataException("Retail decreases");
        Console.WriteLine("PASS independent reader accepts original ore, bait, partial and full stack changes");
        var mixed = LobbyProtocol.Frame(6, w => { w.Write(false); w.Write("Farm"); w.Write(Read("dig")); }, 1);
        if (LocationDelta.Read(mixed, 1) is not { Add: true, Tile: { X: 62, Y: 19 }, Effects.Length: 1 })
            throw new InvalidDataException("Combined till and local debris request");
        Console.WriteLine("PASS independent reader accepts combined client till and dig prediction");
        ShippingDelta? Shipment(string name)
        {
            var edit = LobbyProtocol.Frame(6, w => { w.Write(false); w.Write("Farm"); w.Write(Read(name)); }, 1);
            return ShippingDelta.Read(edit, 1);
        }
        if (Shipment("deposit") is not { Index: 0, Deposit: { Id: "wood", Quantity: 3 } } ||
            Shipment("undo") is not { Index: 0, Deposit: null }) throw new InvalidDataException("Bin requests");
        Console.WriteLine("PASS independent reader accepts the client's deposit and undo");
        Console.WriteLine("PASS independent reader accepts the client's refill request");
    }
}
