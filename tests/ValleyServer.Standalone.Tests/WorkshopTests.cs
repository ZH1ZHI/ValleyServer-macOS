using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

internal static class WorkshopTests
{
    private static WorldSnapshot World() => StandardBundles.WithDefinitions(InitialWorld.Create());
    private static WorldObjectState Machine(WorldSnapshot w) => w.Entities!.Objects.Single();

    private static async Task<Guid> Place(ServerEngine e, string machine, string input, int count, ItemQuality quality)
    {
        var p = await JoinFarm(e);
        await Grant(e, 2, machine);
        await Grant(e, 3, input, count, quality);
        await Apply(e, new PlaceObject(p, 2, new(2, 1), Backpack(await Snapshot(e)).Version));
        return p;
    }

    private static async Task Finish(ServerEngine e, Guid p)
    {
        for (int i = 0; i < 12; i++)
        {
            await e.DrainOutboundAsync(p);
            if (Machine(await Snapshot(e)).Machine!.Batch!.Ready) return;
            await Morning(e);
        }
        throw new Exception("machine never ready");
    }

    public static Task Bees() => WithDisk(async store =>
    {
        var initial = StandardBundles.WithDefinitions(InitialWorld.Create(new(1, 2, 27, 600)));
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: initial))
        {
            var p = await JoinFarm(e);
            await Travel(e, p, "Farm");
            await Grant(e, 2, "bee-house");
            await Apply(e, new PlaceObject(p, 2, new(2, 1), 1));
            for (int day = 1; day <= 30; day++)
            {
                await e.DrainOutboundAsync(p);
                await Morning(e);
                var w = await Snapshot(e);
                Require(Machine(w).Machine!.Cycle is { Ready: false } cycle && cycle.Progress == Math.Min(day, 2),
                    $"honey winter progress {day}");
            }
        }
        await using var r = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(r);
        var b = await JoinFarm(r, 2);
        await Morning(r);
        await Travel(r, a, "Farm");
        var almost = Machine(await Snapshot(r));
        var id = almost.Machine!.Cycle!.Id;
        await RejectWith(r, new CollectMachineOutput(a, almost.Id, 2, 2, almost.Version, id), ErrorCode.InvalidPhase);
        await Morning(r);
        await Morning(r);
        await Travel(r, a, "Farm");
        await Travel(r, b, "Farm", 3, 1);
        var saved = await Snapshot(r);
        var full = Machine(saved);
        var machine = full.Machine!;
        Require(machine.ReadyOutput == new ItemStack("cc-340", 1) && full.Version == 4, "uncollected honey");
        Invalid(saved with { Entities = saved.Entities! with { Objects = [full with
            { Machine = machine with { Cycle = machine.Cycle! with { Progress = 3 } } }] } });
        Invalid(saved with { Entities = saved.Entities! with { Objects = [full with
            { Machine = machine with { Cycle = null } }] } });
        var epoch = (await Actor(r, a)).MovementEpoch;
        Require(!(await r.RecoverFarmObjectAsync(a, epoch, full.Id, full.Version, 12, false)).Recovered,
            "discarded full bee house");
        Require(!await r.CollectFarmOutputAsync(a, epoch, full.Id, full.Version, id, 1), "granted into hidden slots");
        var second = await Actor(r, b);
        var wins = await Task.WhenAll(r.CollectFarmOutputAsync(a, epoch, full.Id, full.Version, id, 12),
            r.CollectFarmOutputAsync(b, second.MovementEpoch, full.Id, full.Version, id, 12));
        var claimed = await Snapshot(r);
        Require(wins.Count(x => x) == 1 && claimed.ItemFlows!.Single(f => f.OperationId == id).Item == machine.ReadyOutput &&
            Machine(claimed).Machine!.Cycle is { Progress: 0 } next && next.Id != id, "replayed honey");
        InitialWorld.Validate(claimed);
        for (int i = 0; i < 4; i++) await Morning(r);
        await Travel(r, a, "Farm");
        var again = Machine(await Snapshot(r));
        Require(again.Machine!.ReadyOutput != null, "second honey did not mature");
        await RejectWith(r, new CollectMachineOutput(a, again.Id, 3, 3, again.Version, id), ErrorCode.StaleEntity);
    });

    public static async Task Rods()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: World());
        var p = await JoinFarm(e);
        await Travel(e, p, "Farm");
        await Grant(e, 2, "lightning-rod", 2);
        await Apply(e, new PlaceObject(p, 2, new(3, 1), 1));
        await Apply(e, new PlaceObject(p, 2, new(2, 1), 2));
        async Task Weather(WeatherKind kind)
        {
            var weather = (await Snapshot(e)).Conditions.Regions[WeatherRegion.Farm].Today;
            if (weather.Kind != kind)
                await Host(e.SetLocationWeatherAsync(new(WeatherRegion.Farm, kind, weather.DayId, weather.Version)));
        }
        static WorldObjectState[] Charged(WorldSnapshot w) =>
            w.Entities!.Objects.Where(o => o.Machine!.ReadyOutput == new ItemStack("cc-787", 1)).ToArray();
        await Weather(WeatherKind.Rain);
        await Morning(e);
        Require(Charged(await Snapshot(e)).Length == 0, "charging on rain");
        await Weather(WeatherKind.Storm);
        store.Fail = true;
        await e.BeginDayTransitionAsync(new(2));
        var transition = (await e.InspectAsync()).Transition!;
        Require(Charged(await Snapshot(e)).Length == 0, "published a failed storm");
        store.Fail = false;
        await Host(e.RetryDayTransitionAsync(new(transition.TransitionId)));
        var first = Charged(await Snapshot(e)).Single();
        Require(first.Position == new Position(2, 1) && (await e.EventsAsync()).Count(x => x.Payload is MachineOutputReady) == 1,
            "storm charged multiple rods or in random order");
        await Weather(WeatherKind.Storm);
        await Morning(e);
        var w = await Snapshot(e);
        Require(Charged(w).Length == 2 && Charged(w).Contains(first), "full rod replaced");
        InitialWorld.Validate(w);
        var both = w.Entities!.Objects;
        Invalid(w with { Entities = w.Entities with { Objects = [both[0], both[1] with { Machine = both[0].Machine }] } });
        await Travel(e, p, "Farm");
        await Apply(e, new CollectMachineOutput(p, first.Id, 2, 3, first.Version, first.Machine!.Cycle!.Id));
        Require(Charged(await Snapshot(e)).Length == 1 && Backpack(await Snapshot(e)).Slots[2] == new ItemStack("cc-787", 1),
            "missing battery");
        InitialWorld.Validate(await Snapshot(e));

        await using var field = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: World());
        var farmer = await CropTests.Setup(field, weather: WeatherKind.Storm);
        await Apply(field, new PlantCrop(farmer, CropTests.Tile, 5, 5, 1, 0));
        var plant = (await Snapshot(field)).Entities!.Soil.Single();
        await Host(field.ResolveLightningAsync(new(1, plant.Position, plant.Crop!.ConsumptionId, plant.Version)));
        await Grant(field, 5, "lightning-rod");
        await Apply(field, new PlaceObject(farmer, 5, new(2, 1), Backpack(await Snapshot(field)).Version));
        await Morning(field);
        Require(Charged(await Snapshot(field)).Length == 0, "already spent strike charged a new rod");
    }

    public static async Task OutdoorRecipes()
    {
        foreach (var (name, skill, xp, bill) in new[]
        {
            ("bee-house", SkillKind.Farming, 770, new ItemStack[] { new("wood", 40), new("cc-382", 8), new("cc-335", 1), new("cc-724", 1) }),
            ("lightning-rod", SkillKind.Foraging, 3300, new ItemStack[] { new("cc-335", 1), new("cc-338", 1), new("cc-767", 5) })
        })
        {
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: World());
            var p = await JoinFarm(e);
            for (int i = 0; i < bill.Length; i++) await Grant(e, i + 5, bill[i].DefinitionId, bill[i].Quantity);
            var craft = new CraftItem(p, name, 1, bill.Length);
            await RejectWith(e, craft, ErrorCode.SkillLevelTooLow);
            await Host(e.GrantSkillExperienceAsync(new(1, skill, xp, 0, "fixture")));
            await Apply(e, craft);
            var bag = Backpack(await Snapshot(e));
            int slot = Array.IndexOf(bag.Slots.ToArray(), new ItemStack(name, 1));
            Require(slot >= 0 && bill.All(i =>
                bag.Slots.Where(x => x?.DefinitionId == i.DefinitionId).Sum(x => x!.Quantity) == (i.DefinitionId == "wood" ? 10 : 0)), name + " materials");
            var place = new PlaceObject(p, slot, new(2, 1), bag.Version);
            await RejectWith(e, place, ErrorCode.InvalidLocation);
            await Travel(e, p, "Farm");
            await Apply(e, place);
            var obj = Machine(await Snapshot(e));
            await RejectWith(e, new InsertMachineInput(p, obj.Id, 0, bag.Version + 1, 0), ErrorCode.InvalidRecipe);
            await RejectWith(e, new SetMachineEnabled(p, obj.Id, false, 0), ErrorCode.ResourceBusy);
            InitialWorld.Validate(await Snapshot(e));
        }
    }

    public static async Task MoveMachines()
    {
        foreach (var plan in Workshop.Machines)
        {
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: World());
            var p = await JoinFarm(e);
            await Travel(e, p, "Farm");
            await Grant(e, 2, plan.ItemId);
            await Apply(e, new PlaceObject(p, 2, new(2, 1), 1));
            var placed = Machine(await Snapshot(e));
            var epoch = (await Actor(e, p)).MovementEpoch;
            Require(!(await e.RecoverFarmObjectAsync(p, epoch + 1, placed.Id, placed.Version, 12, false)).Recovered,
                "stale recovery");
            Require((await e.RecoverFarmObjectAsync(p, epoch, placed.Id, placed.Version, 12, false)).Recovered,
                "cannot move empty " + plan.ItemId);
            var done = await Snapshot(e);
            Require(done.Entities!.Objects.IsEmpty && Backpack(done).Slots.Contains(new ItemStack(plan.ItemId, 1)),
                "incorrect machine returned");
            InitialWorld.Validate(done);
        }
        await using var engine = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: World());
        var owner = await Place(engine, "furnace", "ore", 5, ItemQuality.Normal);
        await Grant(engine, 2, "cc-382");
        var furnace = Machine(await Snapshot(engine));
        await Apply(engine, new InsertMachineInput(owner, furnace.Id, 3, 4, 0));
        foreach (var ready in new[] { false, true })
        {
            if (ready) await engine.AdvanceClockAsync(TimeSpan.FromSeconds(21));
            var hot = Machine(await Snapshot(engine));
            var rejected = await engine.RecoverFarmObjectAsync(owner, (await Actor(engine, owner)).MovementEpoch,
                hot.Id, hot.Version, 12, false);
            Require(!rejected.Recovered && Machine(await Snapshot(engine)).Machine!.Batch!.Ready == ready,
                "machine contents lost on removal");
        }
    }

    public static async Task Furnace()
    {
        foreach (var product in Workshop.Products.Values)
            if (TravelingCart.ByItem.TryGetValue(product.ItemId, out var cart))
                Require(product.Price == cart.BasePrice && ShippingState.Quote(new(product.ItemId, 1)) == cart.BasePrice,
                    $"workshop and cart base price differ for {product.ItemId}");
        foreach (var (source, quantity, bar, output, steps) in new[]
        {
            ("ore", 5, "cc-334", 1, 3), ("cc-380", 5, "cc-335", 1, 12),
            ("cc-384", 5, "cc-336", 1, 30), ("cc-386", 5, "cc-337", 1, 48),
            ("cc-80", 1, "cc-338", 1, 9), ("cc-82", 1, "cc-338", 3, 9)
        })
        {
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: World());
            var p = await Place(e, "furnace", source, quantity, ItemQuality.Normal);
            var empty = await Snapshot(e);
            string id = Machine(empty).Id;
            await RejectWith(e, new InsertMachineInput(p, id, 3, 3, 0), ErrorCode.InsufficientItems);
            Require(Backpack(await Snapshot(e)) == Backpack(empty), "lost ore without coal");
            await Grant(e, 2, "cc-382", 2);
            var command = new InsertMachineInput(p, id, 3, 4, 0);
            await Apply(e, command);
            await RejectWith(e, command, ErrorCode.StaleEntity);
            var saved = await Snapshot(e);
            var batch = Machine(saved).Machine!.Batch!;
            Require(batch.Output == new ItemStack(bar, output) && batch.FinishStep - batch.StartedStep == steps
                && Backpack(saved).Slots[3] == null && Backpack(saved).Slots[2] == new ItemStack("cc-382", 1), "furnace recipe");
            InitialWorld.Validate(saved);
            var bad = saved with { ItemFlows = saved.ItemFlows!.RemoveAll(f => f.RuleReference.StartsWith("fuel:")) };
            try { InitialWorld.Validate(bad); throw new Exception("missing coal ledger"); }
            catch (InvalidDataException) { }
            await using var loaded = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = saved });
            var q = await JoinFarm(loaded);
            for (int tick = 1; tick < steps; tick++)
            {
                await loaded.DrainOutboundAsync(q);
                await loaded.AdvanceClockAsync(TimeSpan.FromSeconds(7));
            }
            var hot = await Snapshot(loaded);
            var almost = Machine(hot);
            Require(almost.Machine!.Batch!.CompletedSteps == steps - 1 && !almost.Machine.Batch.Ready, $"early ingot {bar}");
            await RejectWith(loaded, new CollectMachineOutput(q, id, 3, Backpack(hot).Version, almost.Version, batch.Id), ErrorCode.InvalidPhase);
            await loaded.AdvanceClockAsync(TimeSpan.FromSeconds(7));
            var ready = await Snapshot(loaded);
            var collect = new CollectMachineOutput(q, id, 3, Backpack(ready).Version, Machine(ready).Version, batch.Id);
            await Apply(loaded, collect);
            await RejectWith(loaded, collect, ErrorCode.StaleEntity);
            var final = await Snapshot(loaded);
            Require(Backpack(final).Slots[3] == batch.Output && final.ItemFlows!.Count(f => f.ClosedOperationId == batch.Id) == 1,
                "missing or duplicated ingot");
            InitialWorld.Validate(final);
        }
    }

    public static async Task Processing()
    {
        foreach (var (device, source, count, target, quality) in new[]
        {
            ("mayo", "cc-176", 1, "cc-306", ItemQuality.Normal),
            ("mayo", "cc-182", 1, "cc-306", ItemQuality.Gold),
            ("mayo", "cc-442", 1, "cc-307", ItemQuality.Normal),
            ("press", "cc-184", 1, "cc-424", ItemQuality.Normal),
            ("press", "cc-186", 1, "cc-424", ItemQuality.Gold),
            ("press", "cc-438", 1, "cc-426", ItemQuality.Gold),
            ("loom", "cc-440", 1, "cc-428", ItemQuality.Normal),
            ("oil-maker", "cc-430", 1, "cc-432", ItemQuality.Normal),
            ("oil-maker", "cc-270", 1, "cc-247", ItemQuality.Normal),
            ("kiln", "wood", 10, "cc-382", ItemQuality.Normal),
            ("keg", "cc-304", 1, "cc-303", ItemQuality.Normal),
            ("keg", "cc-262", 1, "cc-346", ItemQuality.Normal),
            ("keg", "seed-433", 5, "cc-395", ItemQuality.Normal),
            ("seed-maker", "cc-254", 1, "seed-479", ItemQuality.Normal)
        })
        {
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: World());
            var p = await Place(e, device, source, count, ItemQuality.Silver);
            var before = await Snapshot(e);
            string id = Machine(before).Id;
            await Apply(e, new InsertMachineInput(p, id, 3, 3, 0));
            var batch = Machine(await Snapshot(e)).Machine!.Batch!;
            Require(batch.Input == new ItemStack(source, count, ItemQuality.Silver), $"intake {device} {source}");
            Require(batch.Output.Quality == quality && (device == "seed-maker"
                ? batch.Output.Quantity is >= 1 and <= 4 && batch.Output.DefinitionId is "seed-479" or "seed-499" or "cc-770"
                : batch.Output.DefinitionId == target && ShippingState.Quote(batch.Output) > 0), $"result {device} {source}");
            await Finish(e, p);
            var ready = await Snapshot(e);
            var existing = Machine(ready);
            var q = await JoinFarm(e, 2);
            await Travel(e, q, existing.LocationId, 1, 1);
            await Apply(e, new CollectMachineOutput(q, id, 2, Backpack(ready, 2).Version, existing.Version, batch.Id));
            var final = await Snapshot(e);
            Require(Backpack(final, 2).Slots[2] == batch.Output && Machine(final).Machine!.Batch == null, "shared output");
            InitialWorld.Validate(final);
        }
    }

    public static async Task Legacy()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: InitialWorld.Create());
        var p = await Place(e, "preserver", "turnip", 1, ItemQuality.Silver);
        var existing = Machine(await Snapshot(e));
        await Apply(e, new InsertMachineInput(p, existing.Id, 3, 3, existing.Version));
        var upgraded = StandardBundles.WithDefinitions(await Snapshot(e));
        InitialWorld.Validate(upgraded);
        await using var loaded = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = upgraded });
        var q = await JoinFarm(loaded);
        await loaded.AdvanceClockAsync(TimeSpan.FromSeconds(21));
        var ready = await Snapshot(loaded);
        var old = Machine(ready);
        var batch = old.Machine!.Batch!;
        Require(batch.Ready && batch.Output == new ItemStack("pickled-turnip", 1, ItemQuality.Silver),
            "legacy batch lost on upgrade");
        await Apply(loaded, new CollectMachineOutput(q, old.Id, 3, Backpack(ready).Version, old.Version, batch.Id));
        await Grant(loaded, 2, "turnip");
        var modern = await Snapshot(loaded);
        await Apply(loaded, new InsertMachineInput(q, old.Id, 2, Backpack(modern).Version, Machine(modern).Version));
        var next = Machine(await Snapshot(loaded)).Machine!.Batch!;
        Require(next.MinutesLeft == 4000 && next.Output == new ItemStack("pickles-24", 1),
            "upgraded jar still using legacy recipe");
    }

    public static async Task Flavors()
    {
        foreach (var (device, source, target, price, minutes) in new[]
        {
            ("preserver", "turnip", "pickles-24", 120, 4000),
            ("preserver", "cc-613", "jelly-613", 250, 4000),
            ("preserver", "cc-284", "pickles-284", 250, 4000),
            ("keg", "cc-454", "wine-454", 1650, 10000),
            ("keg", "cc-276", "juice-276", 720, 6000),
            ("keg", "cc-Powdermelon", "wine-Powdermelon", 180, 10000),
            ("keg", "cc-Broccoli", "juice-Broccoli", 157, 6000)
        })
        {
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: World());
            var p = await Place(e, device, source, 1, ItemQuality.Gold);
            var before = Machine(await Snapshot(e));
            await Apply(e, new InsertMachineInput(p, before.Id, 3, 3, before.Version));
            var start = Machine(await Snapshot(e)).Machine!.Batch!;
            Require(start.Output == new ItemStack(target, 1) && ShippingState.Quote(start.Output) == price &&
                start.MinutesLeft == minutes, $"flavored {source} identity, sale value or timer");
            await Morning(e);
            var saved = await Snapshot(e);
            var progress = Machine(saved).Machine!.Batch!;
            Require(progress.MinutesLeft == minutes - 1440 && progress.Output == start.Output,
                $"night processing {source} {progress.MinutesLeft}");
            await using var loaded = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = saved });
            var q = await JoinFarm(loaded);
            await Finish(loaded, q);
            var ready = await Snapshot(loaded);
            var machine = Machine(ready);
            await Travel(loaded, q, machine.LocationId, 1, 1);
            await Apply(loaded, new CollectMachineOutput(q, machine.Id, 3, Backpack(ready).Version, machine.Version, start.Id));
            var done = await Snapshot(loaded);
            Require(Backpack(done).Slots[3] == start.Output, "lost preservation identity on reload");
            InitialWorld.Validate(done);
        }
    }

    public static async Task Craft()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: World());
        var p = await JoinFarm(e);
        await RejectWith(e, new CraftItem(p, "mayo", 1, 0), ErrorCode.SkillLevelTooLow);
        await Grant(e, 2, "ore", 20);
        await Grant(e, 3, "stone", 25);
        await Apply(e, new CraftItem(p, "furnace", 1, 2));
        var w = await Snapshot(e);
        Require(Backpack(w).Slots.Any(i => i == new ItemStack("furnace", 1)) && w.Players[0].KnownRecipes.Contains("furnace"),
            "furnace from local resources");
        InitialWorld.Validate(w);
    }
}
