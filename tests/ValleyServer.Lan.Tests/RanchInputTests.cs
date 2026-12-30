using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class RanchInputTests
{
    private static byte[] Edit(Guid building, NetVersion tick, Action<BinaryWriter> fields,
        NetVersion creation = default, long sender = 1) => LobbyProtocol.Frame(6, w =>
    {
        w.Write(false);
        w.Write("Farm");
        w.Root(tick, root =>
        {
            root.Fields(NetSchema.Farm, 39);
            root.Edit(NetEdit.Update, creation, k => k.Write(building.ToByteArray()), entry =>
            {
                entry.Write(false);
                entry.Block(fields);
            });
        });
    }, sender);

    private static byte[] Door(Guid home, NetVersion tick, bool open, int bit = 16,
        NetVersion creation = default, float? animation = null) => Edit(home, tick, b =>
    {
        b.Fields(NetSchema.Building, animation.HasValue ? [bit, 21] : [bit]);
        b.Write(open);
        if (animation.HasValue) b.Write(animation.Value);
    }, creation);

    private static byte[] Animal(Guid home, long animal, long player, NetVersion clock,
        Action<BinaryWriter> change, NetVersion member = default) => Edit(home, clock, house =>
    {
        house.Fields(NetSchema.Building, 1);
        house.Write(false);
        house.Block(room =>
        {
            room.Fields(NetSchema.AnimalHouse, 40);
            room.Edit(NetEdit.Update, member, key => key.Write(animal), entry =>
            {
                entry.Write(false);
                entry.Block(change);
            });
        });
    }, sender: player);

    private static byte[] Pet(Guid home, long animal, long player, NetVersion clock, bool petted = true,
        int friendship = 15, int mood = 160, NetVersion member = default) => Animal(home, animal, player, clock, body =>
    {
        body.Fields(NetSchema.FarmAnimal, 22, 27, 29);
        body.Write(friendship);
        body.Write(mood);
        body.Write(petted);
    }, member);

    private static byte[] PasturePet(long id, NetVersion clock, NetVersion creation = default,
        string location = "Farm", bool warp = false, bool? instance = null) => LobbyProtocol.Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(clock, root =>
        {
            root.Fields(NetSchema.Farm, 40);
            root.Edit(NetEdit.Update, creation, key => key.Write(id), value =>
            {
                value.Write(false);
                value.Block(animal =>
                {
                    animal.Fields(NetSchema.FarmAnimal, warp ? [1, 7, 29] : [7, 29]);
                    if (warp) { animal.Fields(3, 0); animal.Write(0f); animal.Write(0f); }
                    animal.Fields(2, instance.HasValue ? [0, 1] : [0]);
                    animal.Write(true); animal.Write(location);
                    if (instance.HasValue) animal.Write(instance.Value);
                    animal.Write(true);
                });
            });
        });
    }, 1);

    private static async Task PastureCare(BuildingState coop)
    {
        var hen = new AnimalState(Guid.NewGuid(), AnimalKind.WhiteChicken, coop.Id, 3, 3, 1) { OwnerId = 1, Stall = 0 };
        var id = Ranch.NetworkId(hen.Id);
        var input = PasturePet(id, new(2, 1), new(2, 0));
        Check(RanchCareDelta.Read(input, 1) is { Outside: true, Collect: false } &&
            RanchCareDelta.Read(PasturePet(id, new(2, 1), instance: false), 1) is { Outside: true } &&
            RanchCareDelta.Read(PasturePet(id, new(2, 1), instance: true), 1) == null &&
            RanchCareDelta.Read(PasturePet(id, new(2, 1), warp: true), 1) == null &&
            RanchCareDelta.Read(PasturePet(id, new(2, 1), location: coop.RoomId!), 1) == null &&
            RanchCareDelta.Read(PasturePet(id, new(2, 1), new(3, 0)), 1) == null &&
            RanchCareDelta.Read(PasturePet(id, new(2, 1), new(2, 1)), 1) == null &&
            RanchCareDelta.Read(input, 2) == null, "pasture care identity or location");
        for (int i = 0; i < input.Length; i++)
            Check(RanchCareDelta.Read(input.AsSpan(0, i), 1) == null, "truncated outdoor pet");

        var seed = HerdTests.Setup(coop with { AnimalDoorOpen = true });
        var weather = seed.Conditions.Regions[WeatherRegion.Farm];
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), seed with
        {
            Entities = seed.Entities! with { Animals = [hen] },
            Conditions = seed.Conditions with { Regions = seed.Conditions.Regions.SetItem(WeatherRegion.Farm,
                weather with { Today = weather.Today with { Kind = WeatherKind.Sunny } }) }
        });
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await RetailTests.Enter(lan, 1, "Farm", 61, 43);
        lan.Send(1, PasturePet(id, new(0, 1)));
        await RetailTests.Order(lan, 1, "!ranch");
        Check((await engine.InspectAsync()).World.Entities!.Animals.Single() == hen, "pasture action on indoor resident");
        await engine.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        await Until(async () => (await engine.InspectAsync()).AnimalPositions.Single().LocationId == "Farm");
        await RetailTests.Order(lan, 1, "!ranch");
        lan.Send(1, Pet(coop.Id, id, 1, new(0, 2)));
        lan.Send(1, PasturePet(id, new(0, 3)));
        await RetailTests.Order(lan, 1, "!ranch");
        Check((await engine.InspectAsync()).World.Entities!.Animals.Single() == hen, "stale care survived a map transfer");
        Console.WriteLine("PASS outdoor animal reference, wrong room, stale generation and rejected position edits");
    }

    private static void ToolShape(Guid home)
    {
        var tick = new NetVersion(1, 2);
        byte[] Harvest(string? sprite = null, bool replace = false, bool pet = false, bool quality = false) =>
            Animal(home, 6, 1, tick, body =>
            {
                var mask = new List<int>();
                if (sprite != null) mask.Add(0);
                mask.Add(21);
                mask.Add(22);
                if (quality) mask.Add(25);
                if (pet) mask.Add(29);
                body.Fields(NetSchema.FarmAnimal, mask.ToArray());
                if (sprite != null)
                {
                    body.Write(false);
                    body.Block(animation =>
                    {
                        animation.Fields(3, 0);
                        animation.Write(true);
                        animation.Write(sprite);
                    });
                }
                body.Write(replace);
                if (replace) body.Write("440");
                body.Write(5);
                if (quality) body.Write(4);
                if (pet) body.Write(true);
            });
        var wool = Harvest(@"Animals\ShearedSheep");
        Check(RanchCareDelta.Read(wool, 1) == new RanchCareDelta(new(tick, home, default), 6, default, true, true) &&
            RanchCareDelta.Read(Harvest(), 1) is { Collect: true, Sheared: false } &&
            RanchCareDelta.Read(Harvest(@"Animals\Other"), 1) == null &&
            RanchCareDelta.Read(Harvest(replace: true), 1) == null &&
            RanchCareDelta.Read(Harvest(pet: true), 1) == null &&
            RanchCareDelta.Read(Harvest(quality: true), 1) == null, "invalid harvest accepted");
        for (int i = 0; i < wool.Length; i++)
            Check(RanchCareDelta.Read(wool.AsSpan(0, i), 1) == null, "truncated harvest");
        Console.WriteLine("PASS native milk and shears, texture restriction and immutable product quality");
    }

    private static void IncubatorShape(Guid home)
    {
        var tick = new NetVersion(5, 13);
        var gold = new ItemStack("cc-182", 1, ItemQuality.Gold);
        byte[] Drop(ItemStack? held = null, ItemStack? source = null, float x = 2, string rule = "Default",
            int minutes = 9000, NetVersion created = default, int extra = 0) => Edit(home, tick, house =>
        {
            house.Fields(NetSchema.Building, 1);
            house.Write(false);
            house.Block(room =>
            {
                room.Fields(NetSchema.AnimalHouse, 16);
                room.Edit(NetEdit.Update, created, k => { k.Write(x); k.Write(3f); }, entry =>
                {
                    entry.Write(false);
                    entry.Block(obj =>
                    {
                        obj.Fields(42, 30, 31, 32, 33);
                        obj.Write(true);
                        obj.Block(w => LobbyProtocol.WriteItem(w, held ?? gold, tick));
                        obj.Write(true);
                        obj.Block(w => LobbyProtocol.WriteItem(w, source ?? gold with { Quantity = 2 }, tick));
                        obj.Write(true);
                        obj.Write(rule);
                        obj.Write(minutes);
                        if (extra != 0) obj.Write(extra);
                    });
                });
            });
        });
        var valid = Drop();
        Check(RanchItemDelta.Read(valid, 1) is { Edit: NetEdit.Update, Tile: { X: 2, Y: 3 } },
            "gold egg stack into a fixed incubator");
        for (int i = 0; i < valid.Length; i++)
            Check(RanchItemDelta.Read(valid.AsSpan(0, i), 1) == null, "truncated egg placement");
        var feather = new ItemStack("cc-444", 1);
        foreach (var invalid in new[] { Drop(held: gold with { Quantity = 2 }), Drop(held: gold with { Quality = ItemQuality.Normal }),
            Drop(source: new("cc-442", 1)), Drop(feather, feather), Drop(x: 3), Drop(rule: "Pickle"),
            Drop(minutes: 0), Drop(created: new(6, 0)), Drop(extra: 1) })
            Check(RanchItemDelta.Read(invalid, 1) == null, "incubator accepted a mismatched prediction");
        Console.WriteLine("PASS fixed incubator checks input identity, quantity, tile, age and shape");
    }

    private static void TroughShape(Guid home)
    {
        var tick = new NetVersion(1, 15);
        var position = new Position(6, 3);
        byte[] Place(ItemStack? item = null, bool flip = false, int row = 3, bool extra = false,
            NetVersion? created = null) => Edit(home, tick, house =>
        {
            house.Fields(NetSchema.Building, 1);
            house.Write(false);
            house.Block(room =>
            {
                room.Fields(NetSchema.AnimalHouse, 16);
                room.Edit(NetEdit.Add, created ?? tick, k => { k.Write(6f); k.Write((float)row); },
                    w => LobbyProtocol.WriteRanchItem(w, item ?? RanchItem.Hay, position, flip));
                if (extra) room.Write(0);
            });
        });
        var expected = new RanchItemDelta(new(tick, home, default), position, tick, NetEdit.Add);
        var first = Place();
        Check(RanchItemDelta.Read(first, 1) == expected && RanchItemDelta.Read(Place(flip: true), 1) == expected,
            "hay and mirrored hay");
        for (int i = 0; i < first.Length; i++)
            Check(RanchItemDelta.Read(first.AsSpan(0, i), 1) == null, "truncated hay");
        Check(RanchItemDelta.Read(Place(new("cc-178", 2)), 1) == null &&
            RanchItemDelta.Read(Place(new("cc-178", 1, ItemQuality.Silver)), 1) == null &&
            RanchItemDelta.Read(Place(new("cc-176", 1)), 1) == null &&
            RanchItemDelta.Read(Place(created: new(1, 16)), 1) == null &&
            RanchItemDelta.Read(Place(row: 4), 1) == null && RanchItemDelta.Read(Place(extra: true), 1) == null,
            "forged portion, wrong tile, future creation or extra data");
        Console.WriteLine("PASS native trough variants, exact quantity, tile, version and shape");
    }

    private static async Task SharedPet(BuildingState coop)
    {
        var initial = HerdTests.Setup(coop);
        var hen = new AnimalState(Guid.NewGuid(), AnimalKind.WhiteChicken, coop.Id, 3, 3, 1)
            { OwnerId = 1, Stall = 0 };
        var home = coop.Id;
        long key = Ranch.NetworkId(hen.Id);
        var clock = new NetVersion(1, 1);
        var first = Pet(home, key, 1, clock, friendship: 1000, mood: 255);
        Check(RanchCareDelta.Read(first, 1) == new RanchCareDelta(new(clock, home, default), key, default) &&
            RanchCareDelta.Read(Pet(home, key, 1, clock, false), 1) == null &&
            RanchCareDelta.Read(Pet(home, key, 1, clock, mood: 256), 1) == null &&
            RanchCareDelta.Read(Pet(home, key, 1, clock, member: new(0, 1)), 1) == null &&
            RanchDoorDelta.Read(first, 1) == null, "pet shape and animal identity");
        for (int i = 0; i < first.Length; i++)
            Check(RanchCareDelta.Read(first.AsSpan(0, i), 1) == null, "truncated pet");
        await using var e = await LobbySnapshot.OpenAsync(new Store(), initial with
            { Entities = initial.Entities! with { Animals = [hen] } });
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        await lan.Join(2);
        foreach (long player in new[] { 1L, 2L })
            await RetailTests.Enter(lan, player, "Farm", 61, 43);
        lan.Send(1, first);
        await RetailTests.Order(lan, 1, "!ranch");
        Check((await e.InspectAsync()).World.Entities!.Animals.Single() == hen, "pet from outside");
        foreach (long player in new[] { 1L, 2L })
        {
            lan.Send(player, WorldProtocolTests.Warp(player, coop.RoomId!, 3, 8, 33));
            await Until(async () => (await e.InspectAsync()).OnlinePlayers.Any(p =>
                p.PlayerId == player && p.LocationId == coop.RoomId));
        }
        lan.Send(1, Pet(home, key, 1, new(2, 2), friendship: 1000, mood: 255));
        lan.Send(2, Pet(home, key, 2, clock));
        lan.Send(2, Pet(home, key, 2, clock));
        foreach (long player in new[] { 1L, 2L }) await RetailTests.Order(lan, player, "!animals");
        var saved = (await e.InspectAsync()).World;
        Check(saved.Entities!.Animals.Single() == hen with { Version = 2, Petted = true, Friendship = 5 } &&
            saved.Players.Sum(p => p.Skills[SkillKind.Farming].Experience) == 5, "duplicate friendship or XP");
        InitialWorld.Validate(saved);
        Console.WriteLine("PASS two native pet requests, replay and one daily friendship and experience reward");
    }

    private static async Task Breeding()
    {
        var home = new BuildingState(Guid.NewGuid(), BuildingKind.LivestockBarn, new(60, 40), 2, 1, null);
        var seed = HerdTests.Setup(home);
        var room = seed.Locations.Single(l => l.Id == home.RoomId);
        var date = seed.Calendar with { Day = 10 };
        var cow = new AnimalState(Guid.NewGuid(), AnimalKind.WhiteCow, home.Id, 1, date.DayId, 9)
            { OwnerId = 1, Stall = 0 };
        var world = seed with
        {
            Revision = 20, Calendar = date, Conditions = DailyConditions.Create(seed.WorldId, date.DayId),
            Shop = ShopState.Fresh(date.DayId),
            Locations = seed.Locations.Replace(room, room with { Width = 22, Height = 15 }),
            Entities = seed.Entities! with { Animals = [cow], Resources = LobbySnapshot.InitialForage(seed.Locations, date, 1) }
        };
        byte[] Set(long who, NetVersion version, bool enable, int extra = 31) =>
            Animal(home.Id, Ranch.NetworkId(cow.Id), who, version, data =>
            {
                data.Fields(NetSchema.FarmAnimal, extra == 31 ? [31] : [extra, 31]);
                if (extra != 31) data.Write(true);
                data.Write(enable);
            });
        var first = Set(1, new(1, 1), true);
        Check(RanchCareDelta.Read(first, 1) is { Reproduction: true, Collect: false } &&
            RanchCareDelta.Read(Set(1, new(1, 1), false), 1) is { Reproduction: false } &&
            RanchCareDelta.Read(Set(1, new(1, 1), true, 29), 1) == null &&
            RanchCareDelta.Read(Set(1, new(1, 1), true, 30), 1) == null &&
            RanchCareDelta.Read(first, 2) == null, "only a single owner setting");
        for (int i = 0; i < first.Length; i++)
            Check(RanchCareDelta.Read(first.AsSpan(0, i), 1) == null, "truncated breeding toggle");
        await using var e = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        await lan.Join(2);
        foreach (long player in new[] { 1L, 2L })
        {
            await RetailTests.Enter(lan, player, "Farm", 61, 44);
            lan.Send(player, WorldProtocolTests.Warp(player, home.RoomId!, 7, 13, 33));
            await Until(async () => (await e.InspectAsync()).OnlinePlayers.Any(p =>
                p.PlayerId == player && p.LocationId == home.RoomId));
        }
        lan.Send(2, Set(2, new(1, 1), true));
        Check((await RetailTests.Order(lan, 2, "!animals")).Contains("breeding off"), "unauthorized birth");
        lan.Send(1, first);
        lan.Send(1, first);
        Check((await RetailTests.Order(lan, 1, "!animals")).Contains("breeding on"), "missing setting");
        string token = cow.Id.ToString("N")[..8];
        Check((await RetailTests.Order(lan, 2, $"!breed {token} off")).Contains("AccessDenied") &&
            (await RetailTests.Order(lan, 1, $"!breed {token} off")).Contains("disabled"), "toggle authority");
        lan.Send(1, Set(1, new(1, 2), true));
        await RetailTests.Order(lan, 1, "!animals");
        var saved = (await e.InspectAsync()).World;
        Check(saved.Entities!.Animals.Single() == cow with { Version = 11 } &&
            saved.Players.All(p => p.Skills[SkillKind.Farming].Experience == 0), "replay, extra XP or extra animal");
        Console.WriteLine("PASS native reproduction toggle, invalid edits, owner check, command fallback and stale replay");
    }

    public static async Task Run()
    {
        var coop = new BuildingState(Guid.NewGuid(), BuildingKind.Coop, new(60, 40), 1, 1, null);
        ToolShape(coop.Id);
        TroughShape(coop.Id);
        IncubatorShape(coop.Id);
        await SharedPet(coop);
        await Breeding();
        await PastureCare(coop);
        var home = coop.Id;
        var first = Door(home, new(0, 1), true);
        Check(RanchDoorDelta.Read(first, 1) == new RanchDoorDelta(new(new(0, 1), home, default), true), "door edit");
        for (int i = 0; i < first.Length; i++)
            Check(RanchDoorDelta.Read(first.AsSpan(0, i), 1) == null, "short door edit");
        Check(RanchDoorDelta.Read(first, 2) == null &&
            RanchDoorDelta.Read(Door(home, new(0, 1), true, bit: 14), 1) == null &&
            RanchDoorDelta.Read(Door(home, new(0, 1), true, creation: new(1, 0)), 1) == null &&
            RanchDoorDelta.Read(Door(home, new(0, 1), true, animation: float.NaN), 1) == null &&
            RanchDoorDelta.Read(Door(home, new(0, 1), true, animation: 1.1f), 1) == null &&
            RanchDoorDelta.Read(Door(home, new(0, 1), true, animation: 0.3f), 1) != null, "unrelated or invalid field");
        await using var e = await LobbySnapshot.OpenAsync(new Store(), HerdTests.Setup(coop));
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        // The initial spawn is far away. Undo the local prediction, including its animation.
        lan.Send(1, first);
        var undo = RanchDoorDelta.Read(await lan.Expect(1, 6, LobbyProtocol.HostId, true), LobbyProtocol.HostId);
        Check(undo is { Open: false, Target.Clock.Host: 1 }, "out-of-reach door correction");
        await RetailTests.Enter(lan, 1, "Farm", 61, 43);
        // A new farm root has its own baseline. A stale click must not change the house.
        lan.Send(1, Door(home, new(0, 2), true));
        await RetailTests.Order(lan, 1, "!ranch");
        Check((await e.InspectAsync()).World.Entities!.Buildings.Single() == coop, "stale farm root");
        var valid = Door(home, new(2, 1), true);
        lan.Send(1, valid);
        var changed = RanchDoorDelta.Read(await lan.Expect(1, 6, LobbyProtocol.HostId, true), LobbyProtocol.HostId);
        Check(changed is { Open: true, Target.Clock.Host: 3 }, "opening the door");
        lan.Send(1, Door(home, new(3, 1), false)); // replay
        lan.Send(1, Door(home, new(2, 2), false)); // unseen state
        var stale = RanchDoorDelta.Read(await lan.Expect(1, 6, LobbyProtocol.HostId, true), LobbyProtocol.HostId);
        Check(stale is { Open: true } && (await e.InspectAsync()).World.Entities!.Buildings.Single()
            is { AnimalDoorOpen: true, Version: 2 }, "replayed door closed the coop");
        Console.WriteLine("PASS native animal door, prediction correction, old farm, stale clicks and replay");
    }
}
