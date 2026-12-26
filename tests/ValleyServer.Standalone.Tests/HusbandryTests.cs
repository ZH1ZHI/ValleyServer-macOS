using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

internal static partial class HusbandryTests
{
    private static readonly Guid Coop = Guid.Parse("00000000-0000-0000-0000-000000000171");
    private static readonly Guid Barn = Guid.Parse("00000000-0000-0000-0000-000000000172");

    private static WorldSnapshot Ready(int level, Calendar? calendar = null)
    {
        var w = StandardBundles.WithDefinitions(InitialWorld.Create(calendar ?? new(1, 0, 3, 1200)));
        var coop = new BuildingState(Coop, BuildingKind.Coop, new(5, 6), level, 1, null);
        var barn = new BuildingState(Barn, BuildingKind.LivestockBarn, new(15, 6), level, 1, null);
        LocationDefinition Room(BuildingState b)
        {
            var (x, y) = Ranch.RoomSize(b.Kind, level);
            return new(b.RoomId!, x, y, false, b.Id) { BuildingId = b.Id };
        }
        return w with { Revision = 100, Entities = w.Entities! with { Buildings = [coop, barn] },
            Locations = w.Locations.AddRange(new LocationDefinition[]
            {
                new("AnimalShop", 35, 20, false, Region: WeatherRegion.Farm), Room(coop), Room(barn)
            }) };
    }

    private static async Task<BuyAnimal> Buy(ServerEngine e, Guid p, Guid home, AnimalKind kind)
    {
        var w = await Snapshot(e);
        return new(p, home, w.Entities!.Buildings.Single(b => b.Id == home).Version,
            (await Actor(e, p)).MovementEpoch, kind, w.Wallet.Version);
    }

    private static async Task Visit(ServerEngine e, Guid p, AnimalState a)
    {
        var home = (await Snapshot(e)).Entities!.Buildings.Single(b => b.Id == a.HomeId);
        var tile = Ranch.StallPosition(home.Kind, a.Stall!.Value);
        if ((await Actor(e, p)).LocationId != home.RoomId)
            await Travel(e, p, "Farm", (int)home.Entrance.X, (int)home.Entrance.Y);
        await Travel(e, p, home.RoomId!, (int)tile.X, (int)tile.Y + 1);
    }

    public static Task Troughs() => WithDisk(async store =>
    {
        var initial = Ready(1);
        var home = initial.Entities!.Buildings.Single(b => b.Id == Coop);
        var hen = new AnimalState(Guid.NewGuid(), AnimalKind.WhiteChicken, Coop, 2, 3, 1) { OwnerId = 1, Stall = 0 };
        var chick = hen with { Id = Guid.NewGuid(), Stall = 1 };
        var seed = initial with { Entities = initial.Entities with { Animals = [hen, chick] } };
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: seed))
        {
            var p = await JoinFarm(e);
            var q = await JoinFarm(e, 2);
            await Grant(e, 5, "cc-178", 3);
            await Grant(e, 5, "cc-178", 1, id: 2);
            async Task<FeedAnimal> Feed(Guid player, AnimalState a, int slot)
            {
                var actor = await Actor(e, player);
                return new FeedAnimal(player, a.Id, a.Version, actor.MovementEpoch, 5,
                    Backpack(await Snapshot(e), actor.PlayerId).Version) { TroughSlot = slot };
            }
            await Visit(e, p, hen);
            await RejectWith(e, await Feed(p, hen, 0), ErrorCode.OutOfReach);
            await Travel(e, p, home.RoomId!, 9, 4);
            await RejectWith(e, await Feed(p, hen, 4), ErrorCode.InvalidPayload);
            await RejectWith(e, await Feed(p, hen, -1), ErrorCode.InvalidPayload);
            await Visit(e, q, chick);
            await Travel(e, q, home.RoomId!, 9, 4);
            var order = await Feed(p, hen, 3);
            await Apply(e, order);
            await RejectWith(e, order, ErrorCode.StaleEntity);
            await RejectWith(e, await Feed(q, chick, 3), ErrorCode.ResourceBusy);
            var after = await Snapshot(e);
            var fed = after.Entities!.Animals.Single(a => a.Id == hen.Id);
            Require(fed.Fed && fed.TroughSlot == 3 && Backpack(after).Slots[5]?.Quantity == 2 &&
                Backpack(after, 2).Slots[5]?.Quantity == 1, "one trough, one portion");
            foreach (var invalid in new[] { chick with { TroughSlot = 1 }, chick with { Fed = true, TroughSlot = 3 },
                chick with { Fed = true, TroughSlot = 4 } })
                Invalid(after with { Entities = after.Entities with { Animals = [fed, invalid] } });
            await e.CheckpointAsync("trough before restart");
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var saved = await Snapshot(restored);
        Require(saved.Entities!.Animals.Single(a => a.Id == hen.Id) is { Fed: true, TroughSlot: 3 },
            "lost the occupied trough on restart");
        await JoinFarm(restored);
        await Morning(restored);
        var next = await Snapshot(restored);
        Require(next.Entities!.Animals.All(a => !a.Fed && a.TroughSlot == null) &&
            next.Entities.Animals.Single(a => a.Id == hen.Id).Mood == 56 &&
            Backpack(next).Slots[5]?.Quantity == 2, "dawn should clear slots without charging again");
    });

    public static Task NamesAndCapacity() => WithDisk(async store =>
    {
        var start = Ready(1);
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: start))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await Credit(e, 20000);
            await Travel(e, a, "AnimalShop", 12, 16);
            await Travel(e, b, "AnimalShop", 13, 16);
            foreach (string bad in new[] { "", "  ", " [egg]", "A\nB", "[123]", "X\u202eY", new string('x', 25) })
                await RejectWith(e, (await Buy(e, a, Coop, AnimalKind.WhiteChicken)) with { Name = bad },
                    ErrorCode.InvalidPayload);
            foreach (string name in new[] { "春芽", "Pip", "豆-豆" })
                await Apply(e, (await Buy(e, a, Coop, AnimalKind.WhiteChicken)) with { Name = name });
            await RejectWith(e, (await Buy(e, b, Coop, AnimalKind.BrownChicken)) with { Name = "PIP" },
                ErrorCode.InvalidPayload);
            var left = (await Buy(e, a, Coop, AnimalKind.BrownChicken)) with { Name = "Ochre" };
            var right = (await Buy(e, b, Coop, AnimalKind.WhiteChicken)) with { Name = "Snow" };
            var orders = await Task.WhenAll(e.ExecuteAsync(left), e.ExecuteAsync(right));
            Require(orders.Count(r => r.Kind == ResultKind.Applied) == 1 &&
                orders.Count(r => r.Error == ErrorCode.CapacityExceeded) == 1, "last stall race");
            var w = await Snapshot(e);
            var herd = w.Entities!.Animals;
            Require(herd.Length == 4 && herd.Select(x => x.Stall).Distinct().Count() == 4 &&
                herd.Count(x => x.Name is "Snow" or "Ochre") == 1 && w.Wallet.Balance(1) == 16800, "last stall billed twice");
            foreach (string bad in new[] { "[1]", "bad\tname", herd[1].Name! })
                Invalid(w with { Entities = w.Entities with { Animals = herd.SetItem(0, herd[0] with { Name = bad }) } });
            await e.CheckpointAsync("ranch names");
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var loaded = (await Snapshot(restored)).Entities!.Animals;
        Require(loaded.All(a => a.Name != null) && loaded.Any(a => a.Name == "春芽"), "name after restart");
    });

    public static async Task Purchases()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: Ready(1));
        var p = await JoinFarm(e);
        await Credit(e, 20000);
        await RejectWith(e, await Buy(e, p, Coop, AnimalKind.WhiteChicken), ErrorCode.OutOfReach);
        await Travel(e, p, "AnimalShop", 12, 16);
        await RejectWith(e, await Buy(e, p, Coop, AnimalKind.WhiteCow), ErrorCode.InvalidObject);
        await RejectWith(e, await Buy(e, p, Barn, AnimalKind.Hen), ErrorCode.InvalidObject);
        await RejectWith(e, await Buy(e, p, Barn, AnimalKind.Goat), ErrorCode.InvalidObject);
        await RejectWith(e, await Buy(e, p, Coop, AnimalKind.Duck), ErrorCode.InvalidObject);
        var before = (await Snapshot(e)).Wallet.Balance(1);
        for (int i = 0; i < 4; i++)
        {
            var order = await Buy(e, p, Coop, AnimalKind.WhiteChicken);
            await Apply(e, order);
            if (i == 0) await RejectWith(e, order, ErrorCode.StaleEntity);
        }
        await RejectWith(e, await Buy(e, p, Coop, AnimalKind.WhiteChicken), ErrorCode.CapacityExceeded);
        var w = await Snapshot(e);
        Require(w.Wallet.Balance(1) == before - 3200 &&
            w.Entities!.Animals.Select(a => a.Stall).Distinct().Count() == 4, "capacity or payment");
        InitialWorld.Validate(w);
        var first = w.Entities!.Animals.First();
        await RejectWith(e, new PetAnimal(p, first.Id, first.Version, (await Actor(e, p)).MovementEpoch), ErrorCode.OutOfReach);
        await Visit(e, p, first);
        await Apply(e, new PetAnimal(p, first.Id, first.Version, (await Actor(e, p)).MovementEpoch));
        await RejectWith(e, new PetAnimal(p, first.Id, first.Version, (await Actor(e, p)).MovementEpoch), ErrorCode.StaleEntity);
        await Morning(e);
        Require((await Snapshot(e)).Entities!.Animals.All(a => a.Mood < 50 && a.Produce == null), "hungry juveniles");
    }

    private static async Task Supply(ServerEngine e, Guid p, string key)
    {
        await Travel(e, p, "AnimalShop", 12, 16);
        await Apply(e, new RetailOrder(p, key, false, 1, ItemQuality.Normal, [],
            Backpack(await Snapshot(e)).Version, (await Actor(e, p)).MovementEpoch));
    }

    public static async Task ActiveTools()
    {
        var w = Ready(3, new(1, 0, 14, 1200)); // Sunday, while the ranch counter is open
        var day = w.Calendar.DayId;
        var wool = new ItemStack("cc-440", 1, ItemQuality.Silver);
        var sheep = new AnimalState(Guid.NewGuid(), AnimalKind.Sheep, Barn, 1, day, 15,
            Produce: new(day, wool)) { OwnerId = 1, Stall = 0, LastProducedDayId = day };
        w = w with { Entities = w.Entities! with { Animals = [sheep] } };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: w);
        var p = await JoinFarm(e);
        await Credit(e, 4000);
        await Supply(e, p, "milk-pail");
        await Supply(e, p, "shears");
        async Task Equip(string tool)
        {
            var bag = Backpack(await Snapshot(e));
            int slot = Array.FindIndex(bag.Slots.ToArray(), i => i?.DefinitionId == tool);
            await Apply(e, new SelectActiveItem(p, slot, bag.Version));
        }
        async Task<CommandResult> Gather(AnimalCollection method = AnimalCollection.Tool, int visible = 12) =>
            await e.GatherProduceAsync(p, (await Actor(e, p)).MovementEpoch, sheep.Id, 15,
                Backpack(await Snapshot(e)).Version, visible, method);
        await Equip("shears");
        Require((await Gather()).Error == ErrorCode.OutOfReach, "harvest from outside the barn");
        await Visit(e, p, sheep);
        await Equip("milk-pail");
        Require((await Gather()).Error == ErrorCode.InvalidTool, "shears in backpack but pail selected");
        await Equip("shears");
        Require((await Gather(AnimalCollection.Ground)).Error == ErrorCode.OutOfReach &&
            (await Gather((AnimalCollection)999)).Error == ErrorCode.InvalidPayload &&
            (await Gather(visible: 0)).Error == ErrorCode.InventoryFull, "wrong method or no space");
        Require((await Snapshot(e)).Entities!.Animals.Single() == sheep, "failed request consumed wool");
        Require((await Gather()).Kind == ResultKind.Applied && (await Gather()).Error == ErrorCode.StaleEntity,
            "tool collection and replay");
        var saved = await Snapshot(e);
        Require(saved.Entities!.Animals.Single().Produce == null && Backpack(saved).Slots.Count(i => i == wool) == 1 &&
            saved.ItemFlows!.Count(f => f.RuleReference == "animal:produce") == 1, "wrong wool quality or grant");
    }

    public static async Task Ground()
    {
        var initial = Ready(3, new(1, 0, 15, 1200));
        var day = initial.Calendar.DayId;
        foreach (var home in initial.Entities!.Buildings)
        {
            var room = initial.Locations.Single(m => m.Id == home.RoomId);
            var taken = new HashSet<Position>();
            var kinds = Ranch.Species.Where(s => s.House == home.Kind).ToArray();
            foreach (int i in Enumerable.Range(0, home.Capacity))
            {
                var species = kinds[i % kinds.Length];
                var a = new AnimalState(Guid.NewGuid(), species.Kind, home.Id, 1, day, 15,
                    Produce: new(day, new($"cc-{species.Product}", 1))) { OwnerId = 1, Stall = i, LastProducedDayId = day };
                Require(taken.Add(Ranch.StallPosition(home.Kind, i)) &&
                    taken.Add(Ranch.TroughPosition(home.Kind, i)), "overlapping stalls");
                if (Ranch.GroundTile(a) is { } tile)
                    Require(species.Tool == null && room.Contains(tile) && taken.Add(tile), "overlapping ground item");
                else Require(species.Tool != null, "missing ground item");
            }
        }
        var egg = new ItemStack("cc-182", 1, ItemQuality.Iridium);
        var bird = new AnimalState(Guid.NewGuid(), AnimalKind.BrownChicken, Coop, 1, day, 15,
            Produce: new(day, egg)) { OwnerId = 1, Stall = 0, LastProducedDayId = day };
        var w = initial with { Entities = initial.Entities with { Animals = [bird] } };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: w);
        var p = await JoinFarm(e);
        await Visit(e, p, bird);
        var roomName = (await Actor(e, p)).LocationId;
        var bag = Backpack(w);
        async Task<CommandResult> Gather(int visible) => await e.GatherProduceAsync(p,
            (await Actor(e, p)).MovementEpoch, bird.Id, 15, bag.Version, visible, AnimalCollection.Ground);
        await Travel(e, p, roomName, 2, 7); // next to the bird, too far from its egg
        Require((await Gather(12)).Error == ErrorCode.OutOfReach, "pickup checked the stall instead of its product");
        await Travel(e, p, roomName, 5, 7);
        Require((await Gather(0)).Error == ErrorCode.InventoryFull && (await Gather(12)).Kind == ResultKind.Applied &&
            (await Gather(12)).Error == ErrorCode.StaleEntity, "pickup capacity, position or replay");
        var saved = await Snapshot(e);
        Require(saved.Entities!.Animals.Single().Produce == null && Backpack(saved).Slots.Count(i => i == egg) == 1,
            "pickup changed quality or duplicated a claim");
    }

    public static async Task Conflicts()
    {
        var w = Ready(3, new(1, 3, 8, 1200));
        long now = w.Calendar.DayId;
        AnimalState Born(AnimalKind kind, Guid home, int stall) =>
            new(Guid.NewGuid(), kind, home, now - 10, now, 15, 100, 100, Fed: true, Petted: true) { OwnerId = 1, Stall = stall };
        var pig = Born(AnimalKind.Pig, Barn, 0);
        var cow = Born(AnimalKind.WhiteCow, Barn, 1);
        var bird = Born(AnimalKind.BrownChicken, Coop, 0);
        var buildings = w.Entities!.Buildings.Select(b => b with { AnimalDoorOpen = true }).ToImmutableArray();
        w = w with { Entities = w.Entities with { Buildings = buildings, Animals = [cow, pig, bird] } };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: w);
        var p = await JoinFarm(e);
        var q = await JoinFarm(e, 2);
        await Morning(e);
        var dawn = await Snapshot(e);
        var all = dawn.Entities!.Animals.ToDictionary(a => a.Id);
        Require(all[pig.Id].Produce == null &&
            all[cow.Id].Produce?.Item == new ItemStack("cc-186", 1, ItemQuality.Iridium) &&
            all[bird.Id].Produce?.Item == new ItemStack("cc-182", 1, ItemQuality.Iridium),
            "winter foraging, high quality milk or brown egg");
        await Visit(e, p, cow);
        var bag = Backpack(dawn);
        int target = Array.IndexOf(bag.Slots.ToArray(), null);
        await RejectWith(e, new CollectAnimalProduce(p, cow.Id, all[cow.Id].Version, (await Actor(e, p)).MovementEpoch,
            target, bag.Version), ErrorCode.InvalidTool);
        foreach (var session in new[] { p, q }) await Visit(e, session, bird);
        var a = all[bird.Id];
        long ep = (await Actor(e, p)).MovementEpoch;
        long eq = (await Actor(e, q)).MovementEpoch;
        Require((await e.GatherProduceAsync(p, ep, a.Id, a.Version, bag.Version, 0)).Error == ErrorCode.InventoryFull,
            "invisible slots accepted an egg");
        var claims = await Task.WhenAll(e.GatherProduceAsync(p, ep, a.Id, a.Version, bag.Version, 12),
            e.GatherProduceAsync(q, eq, a.Id, a.Version, Backpack(dawn, 2).Version, 12));
        var saved = await Snapshot(e);
        Require(claims.Count(r => r.Kind == ResultKind.Applied) == 1 && claims.Count(r => r.Error == ErrorCode.StaleEntity) == 1
            && saved.ItemFlows!.Count(f => f.RuleReference == "animal:produce") == 1,
            "contested egg created multiple grants");
        await Morning(e);
        Require((await Snapshot(e)).Entities!.Animals.Single(a => a.Id == cow.Id).Produce == all[cow.Id].Produce,
            "uncollected milk overwritten");
        void Invalid(AnimalState invalid)
        {
            try { InitialWorld.Validate(dawn with { Entities = dawn.Entities with { Animals = [all[cow.Id], invalid] } }); }
            catch (InvalidDataException) { return; }
            throw new Exception("bad animal accepted");
        }
        Invalid(all[pig.Id] with { Stall = 1 });
        Invalid(a with { Stall = 14 });
        Invalid(a with { Produce = all[cow.Id].Produce });
        Invalid(a with { LastProducedDayId = now + 3 });
    }

    public static async Task Products()
    {
        foreach (var (kind, home, days, interval, item, tool) in new[]
        {
            (AnimalKind.WhiteChicken, Coop, 3, 1, "cc-176", ""),
            (AnimalKind.BrownChicken, Coop, 3, 1, "cc-180", ""),
            (AnimalKind.Duck, Coop, 5, 2, "cc-442", ""),
            (AnimalKind.Rabbit, Coop, 6, 4, "cc-440", ""),
            (AnimalKind.WhiteCow, Barn, 5, 1, "cc-184", "milk-pail"),
            (AnimalKind.BrownCow, Barn, 5, 1, "cc-184", "milk-pail"),
            (AnimalKind.Goat, Barn, 5, 2, "cc-436", "milk-pail"),
            (AnimalKind.Sheep, Barn, 4, 3, "cc-440", "shears"),
            (AnimalKind.Pig, Barn, 10, 1, "cc-430", "")
        })
        {
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: Ready(3));
            var p = await JoinFarm(e);
            await Credit(e, 40000);
            if (tool != "") await Supply(e, p, tool);
            await Travel(e, p, "AnimalShop", 12, 16);
            await Apply(e, await Buy(e, p, home, kind));
            if (kind == AnimalKind.Pig)
            {
                await Travel(e, p, "Farm", 16, 10);
                await Apply(e, new SetAnimalDoor(p, home, 1, (await Actor(e, p)).MovementEpoch, true));
            }
            var slot = Array.IndexOf(Backpack(await Snapshot(e)).Slots.ToArray(), null);
            await Grant(e, slot, "cc-178", days + interval + 12);
            long first = 0;
            for (int i = 1; i <= days + interval + 10; i++)
            {
                await e.DrainOutboundAsync(p);
                var w = await Snapshot(e);
                var animal = w.Entities!.Animals.Single();
                await Visit(e, p, animal);
                long epoch = (await Actor(e, p)).MovementEpoch;
                var feed = new FeedAnimal(p, animal.Id, animal.Version, epoch, slot, Backpack(w).Version);
                await Apply(e, feed);
                await RejectWith(e, feed, ErrorCode.StaleEntity);
                if (kind == AnimalKind.Pig) await Apply(e, new PetAnimal(p, animal.Id, animal.Version + 1, epoch));
                await Morning(e);
                var morning = await Snapshot(e);
                var next = morning.Entities!.Animals.Single();
                bool dry = morning.Conditions!.Regions[WeatherRegion.Farm].Today.Kind is WeatherKind.Sunny or WeatherKind.Wind;
                bool due = i >= days && (first == 0 || i - first >= interval) && (kind != AnimalKind.Pig || dry);
                Require(next.Adult == (i >= days) && due == (next.Produce != null) && !next.Fed && !next.Petted,
                    $"growth or product timing {kind} at {i}");
                if (!due) continue;
                Require(next.Produce!.Item.DefinitionId == item && next.Produce.DayId == morning.Calendar.DayId &&
                    ShippingState.Quote(next.Produce.Item) > 0, $"incorrect product {kind}");
                if (first > 0) break;
                first = i;
                await using var check = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = morning });
                Require((await Snapshot(check)).Entities!.Animals.Single() == next, "uncollected item was lost");
                await Visit(e, p, next);
                var bag = Backpack(morning);
                int target = Array.IndexOf(bag.Slots.ToArray(), null);
                var command = new CollectAnimalProduce(p, next.Id, next.Version, (await Actor(e, p)).MovementEpoch, target, bag.Version);
                await RejectWith(e, command with { TargetSlot = slot }, ErrorCode.IncompatibleStack);
                await Apply(e, command);
                await RejectWith(e, command, ErrorCode.StaleEntity);
                var done = await Snapshot(e);
                Require(Backpack(done).Slots[target] == next.Produce.Item &&
                    done.Entities!.Animals.Single().Produce == null, "duplicate or lost item");
                InitialWorld.Validate(done);
            }
            Require(first > 0 && (await Snapshot(e)).Entities!.Animals.Single().Produce != null, $"repeat produce {kind}");
        }
    }
}
