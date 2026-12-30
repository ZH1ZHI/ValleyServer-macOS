using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;
using static RetailTests;

internal static class BlacksmithTests
{
    private static WorldSnapshot Supplies(long money = 2000, int bars = 5, int time = 900, int tier = 1)
    {
        var world = Farm(money, hour: time);
        var bag = Bag(world);
        var tool = bag.Slots[3]!;
        string metal = "cc-" + (333 + tier);
        return WithBag(world, bag with
        {
            ActiveSlot = 3,
            Slots = bag.Slots.SetItem(9, new(metal, 2)).SetItem(8, new(metal, bars - 2))
                .SetItem(3, tool with { Instance = tool.Instance! with { UpgradeLevel = tier - 1, Charge = 17 } })
        });
    }

    private static WorldSnapshot Counter(WorldSnapshot world, int x = 3) => world with
    {
        Players = world.Players.SetItem(0, world.Players[0] with
        {
            ResumeLocationId = "Blacksmith", ResumePosition = new(x, 15.25)
        })
    };

    private static async Task<StartToolUpgrade> OrderFor(ServerEngine engine, int tier)
    {
        var session = Guid.NewGuid();
        await engine.ExecuteAsync(new OpenSession(session));
        Check((await engine.ExecuteAsync(new JoinPlayer(session, 1))).Kind == ResultKind.Applied, "smith join");
        var view = await engine.InspectAsync();
        return new(session, 3, Bag(view.World).Version, view.OnlinePlayers.Single().MovementEpoch, view.World.Wallet.Version)
            { SmithTier = tier, VisibleSlots = 12 };
    }

    private static void Invalid(WorldSnapshot invalid)
    {
        try { InitialWorld.Validate(invalid); }
        catch (InvalidDataException) { return; }
        throw new Exception("invalid smith order loaded");
    }

    private static async Task Rejections()
    {
        foreach (var (sample, code) in new (WorldSnapshot, ErrorCode)[]
        {
            (Counter(Supplies(time: 850)), ErrorCode.InvalidPhase),
            (Counter(Supplies(time: 1600)), ErrorCode.InvalidPhase),
            (Counter(Supplies(), 9), ErrorCode.OutOfReach), (Supplies(), ErrorCode.OutOfReach),
            (Counter(Supplies(1999)), ErrorCode.InsufficientFunds),
            (Counter(Supplies(bars: 4)), ErrorCode.InsufficientItems),
            (Counter(FarmToolTests.LegacyCan(Supplies())), ErrorCode.InvalidTool)
        })
        {
            await using var e = await LobbySnapshot.OpenAsync(new Store(), sample);
            var request = await OrderFor(e, 1);
            var original = (await e.InspectAsync()).World;
            Check((await e.ExecuteAsync(request)).Error == code, "smith rejection " + code);
            var after = (await e.InspectAsync()).World;
            Check(original.Revision == after.Revision && Bag(after) == Bag(original) && original.Wallet == after.Wallet &&
                !after.ItemFlows!.Any() && after.Players[0].Upgrade == null, "partial upgrade payment");
        }
        Console.WriteLine("PASS smith hours, range, wrong shop, legacy capacity, insufficient money and missing bars");
    }

    private static async Task WalletClaims()
    {
        foreach (var mode in new[] { WalletMode.Shared, WalletMode.Separate })
        {
            var template = Farm(2000, mode);
            var farm = template with
            {
                Players = template.Players.Select(p => p with
                {
                    ResumeLocationId = "Blacksmith", ResumePosition = new(3, 15.25)
                }).ToImmutableArray(),
                Entities = template.Entities! with
                {
                    Inventories = template.Entities.Inventories.Select(b => b.Id.StartsWith("player:", StringComparison.Ordinal)
                        ? b with { Slots = b.Slots.SetItem(9, new("cc-334", 5)) } : b).ToImmutableArray()
                }
            };
            await using var engine = await LobbySnapshot.OpenAsync(new Store(), farm);
            var first = await OrderFor(engine, 1);
            var other = Guid.NewGuid();
            await engine.ExecuteAsync(new OpenSession(other));
            Check((await engine.ExecuteAsync(new JoinPlayer(other, 2))).Kind == ResultKind.Applied, "second buyer");
            var view = await engine.InspectAsync();
            var second = first with { SessionId = other,
                ExpectedMovementEpoch = view.OnlinePlayers.Single(p => p.PlayerId == 2).MovementEpoch };
            var replies = await Task.WhenAll(engine.ExecuteAsync(first), engine.ExecuteAsync(second));
            Check(replies.Count(r => r.Kind == ResultKind.Applied) == 1, "shared version lost update");
            var step = (await engine.InspectAsync()).World;
            int unpaid = step.Players[0].Upgrade == null ? 1 : 2;
            Check(Bag(step, unpaid).Slots[3] != null && Bag(step, unpaid).Slots[9]?.Quantity == 5 &&
                step.ItemFlows!.Count == 1, "loser was charged");
            var retry = (unpaid == 1 ? first : second) with { ExpectedWalletVersion = step.Wallet.Version };
            var result = await engine.ExecuteAsync(retry);
            var after = (await engine.InspectAsync()).World;
            bool separate = mode == WalletMode.Separate;
            Check(result.Kind == (separate ? ResultKind.Applied : ResultKind.Rejected) &&
                after.Players.Count(p => p.Upgrade != null) == (separate ? 2 : 1) &&
                after.Wallet.Balance(1) == 0 && after.Wallet.Balance(2) == 0 &&
                after.ItemFlows!.Count == (separate ? 2 : 1), "wallet mode or retry");
            InitialWorld.Validate(after);
        }
        Console.WriteLine("PASS two buyers contest the last 2000g, independent purses retry without losing a tool or bars");
    }

    private static async Task TierProgression()
    {
        long[] fees = [2000, 5000, 10000, 25000];
        foreach (string kind in new[] { "watering-can", "pickaxe", "axe" })
        for (int tier = 1; tier <= fees.Length; tier++)
        {
            var farm = Counter(Supplies(fees[tier - 1], tier: tier));
            if (kind != "watering-can")
            {
                var bag = Bag(farm);
                farm = WithBag(farm, bag with { Slots = bag.Slots.SetItem(3,
                    new(kind, 1, Instance: new(Guid.NewGuid(), tier - 1, Durability: 71))) });
            }
            if (kind != "watering-can" && tier == 1)
            {
                var town = farm with { Players = farm.Players.SetItem(0, farm.Players[0] with
                    { ResumeLocationId = "Town", ResumePosition = new(2, 2) }) };
                await using var demo = await LobbySnapshot.OpenAsync(new Store(), town);
                var request = await OrderFor(demo, tier);
                Check((await demo.ExecuteAsync(request with { SmithTier = null })).Error == ErrorCode.InvalidTool,
                    "new tools must not use the inexpensive demonstration path");
            }
            var tool = Bag(farm).Slots[3]!;
            WorldSnapshot paid;
            await using (var e = await LobbySnapshot.OpenAsync(new Store(), farm))
            {
                var start = await OrderFor(e, tier);
                Check((await e.ExecuteAsync(start with { ExpectedWalletVersion = -1 })).Error == ErrorCode.StaleEntity &&
                    (await e.ExecuteAsync(start with { ExpectedBackpackVersion = -1 })).Error == ErrorCode.StaleInventory &&
                    (await e.ExecuteAsync(start with { VisibleSlots = 9 })).Error == ErrorCode.InsufficientItems &&
                    (await e.ExecuteAsync(start with { SmithTier = tier + 1 })).Kind == ResultKind.Rejected, "stale or skipped upgrade");
                var results = await Task.WhenAll(e.ExecuteAsync(start), e.ExecuteAsync(start));
                Check(results.Count(r => r.Kind == ResultKind.Applied) == 1, "double charge on order");
                paid = (await e.InspectAsync()).World;
                var order = paid.Players[0].Upgrade!;
                Check(order.AtBlacksmith && !order.Ready && order.Price == fees[tier - 1] && paid.Wallet.Balance(1) == 0,
                    "metal cost");
                InitialWorld.Validate(paid);
                Invalid(paid with { ItemFlows = paid.ItemFlows!.RemoveAt(0) });
                Invalid(paid with { Players = paid.Players.SetItem(0, paid.Players[0] with
                    { Upgrade = order with { Id = Guid.NewGuid() } }) });
            }
            for (int day = 1; day <= 2; day++)
            {
                await using var night = await LobbySnapshot.OpenAsync(new Store(), paid);
                await OrderFor(night, tier);
                var transition = await night.BeginDayTransitionAsync(new(day));
                Check(transition.Kind == ResultKind.Applied, "smith morning " + transition);
                paid = (await night.InspectAsync()).World;
                Check(paid.Players[0].Upgrade!.Ready == (day == 2), "smith due date");
                InitialWorld.Validate(paid);
            }
            var morning = Counter(paid with { Calendar = paid.Calendar with { TimeOfDay = 910 } });
            if (tier == 1)
            {
                var pack = Bag(morning);
                var filled = WithBag(morning, pack with
                {
                    Slots = pack.Slots.Select(s => s ?? (ItemStack?)new ItemStack("wood", 1)).ToImmutableArray(),
                    Version = pack.Version + 1
                });
                await using var crowded = await LobbySnapshot.OpenAsync(new Store(), filled);
                await using var lan = new LanFixture(crowded);
                await lan.Join(1, scenes: 2);
                Check((await Order(lan, 1, "!smith take")).Contains("Backpack full"), "full bag response");
                var waiting = (await crowded.InspectAsync()).World;
                Check(waiting.Players[0].Upgrade == filled.Players[0].Upgrade && Bag(waiting) == Bag(filled),
                    "lost item on unsuccessful collection");
                InitialWorld.Validate(waiting);
            }
            await using var restored = await LobbySnapshot.OpenAsync(new Store(), morning);
            var who = await OrderFor(restored, tier);
            var claim = new CollectToolUpgrade(who.SessionId, paid.Players[0].Upgrade!.Id, 3,
                Bag(morning).Version, who.ExpectedMovementEpoch);
            Check((await restored.ExecuteAsync(claim with { TargetSlot = 2 })).Error == ErrorCode.InventoryFull,
                "occupied slot consumed the order");
            Check((await restored.ExecuteAsync(claim)).Kind == ResultKind.Applied &&
                (await restored.ExecuteAsync(claim)).Kind == ResultKind.Rejected, "collect exactly once");
            var final = (await restored.InspectAsync()).World;
            Check(Bag(final).Slots[3] == tool with { Instance = tool.Instance! with { UpgradeLevel = tier } } &&
                final.Players[0].Upgrade == null && final.ItemFlows!.Count == 2, "identity, charge or materials");
            InitialWorld.Validate(final);
        }
        Console.WriteLine("PASS all four tiers for watering can, pickaxe and axe, payment validation, two nights, occupied slots, duplicate order and claim");
    }

    private static async Task NativeOrders()
    {
        var fresh = Counter(Supplies());
        var can = Bag(fresh).Slots[3]!;
        var target = can with { Instance = can.Instance! with { UpgradeLevel = 1, Charge = 55 } };
        foreach (string test in new[] { "price", "buyer", "row", "materials", "tier", "days", "extra", "valid" })
        {
            await using var engine = await LobbySnapshot.OpenAsync(new Store(), fresh);
            await using var lan = new LanFixture(engine);
            await lan.Join(1, scenes: 2);
            var slots = new Dictionary<int, ItemStack?> { [3] = null, [8] = null, [9] = null };
            if (test == "materials") slots.Remove(9);
            if (test == "extra") slots.Add(2, null);
            var offer = test == "tier" ? target with { Instance = target.Instance! with { UpgradeLevel = 2 } } : target;
            var order = BackpackProtocolTests.Layout(1, new(11, 1), slots, upgrade: offer, days: test == "days" ? 0 : 2);
            var payment = LobbyProtocol.Frame(13, w => w.Root(new(0, 1), fields =>
            {
                fields.Fields(NetSchema.Team, 0, 35);
                fields.Write(test == "price" ? -1999 : -2000);
                fields.Fields(1, 0);
                string stock = test switch
                {
                    "row" => "ClintUpgrade/1/ToolUpgrades",
                    "buyer" => "ClintUpgrade/2/ToolUpgrades2",
                    _ => "ClintUpgrade/1/ToolUpgrades2"
                };
                fields.Edit(NetEdit.Add, new(0, 1), k => k.Write(stock), value => value.Write(0));
            }), 1);
            lan.Send(1, order);
            lan.Send(1, payment);
            lan.Send(1, order);
            lan.Send(1, payment);
            await Order(lan, 1, "!smith");
            var world = (await engine.InspectAsync()).World;
            if (test != "valid")
            {
                Check(world.Players[0].Upgrade == null && world.Wallet == fresh.Wallet && Bag(world) == Bag(fresh) &&
                    !world.ItemFlows!.Any(), "invalid smith menu changed world " + test);
                continue;
            }
            Check(world.Players[0].Upgrade?.Tool == can && world.Wallet.Balance(1) == 0 &&
                world.ItemFlows!.Count == 2 && Bag(world).Slots[3] == null, "duplicate or missing smith menu order");
            lan.Send(1, BackpackProtocolTests.Layout(1, new(12, 2), new() { [3] = target }, days: 0));
            await Order(lan, 1, "!smith");
            var early = (await engine.InspectAsync()).World;
            Check(Bag(early) == Bag(world) && early.Players[0].Upgrade == world.Players[0].Upgrade,
                "client shortened the wait or changed the saved charge");
        }
        Console.WriteLine("PASS smith menu binds owner, row, grade, deadline, split bars and price without trusting charge or replay");
    }

    private static async Task StarterAxe()
    {
        var world = Farm(2000);
        var definitions = world.Entities!.ItemDefinitions;
        var legacy = world with { Entities = world.Entities with
            { ItemDefinitions = definitions.Remove(definitions.Single(d => d.Id == "axe")) } };
        InitialWorld.Validate(legacy);
        var updated = StandardBundles.WithDefinitions(legacy);
        Check(ReferenceEquals(updated, StandardBundles.WithDefinitions(updated)) &&
            updated.Entities!.ItemDefinitions.Count(d => d.Id == "axe") == 1 &&
            Bag(updated) == Bag(legacy), "old farm definitions are additive and idempotent");
        await using var server = await LobbySnapshot.OpenAsync(new Store(), updated);
        await using var lan = new LanFixture(server);
        await lan.Join(1);
        Check((await Order(lan, 1, "!axe")).Contains("Issued axe"), "starter axe at farm");
        Check((await Order(lan, 1, "!axe")).Contains("Already issued"), "duplicate axe");
        var issued = (await server.InspectAsync()).World;
        var tool = Bag(issued).Slots.Single(t => t?.DefinitionId == "axe");
        Check(tool?.Instance is { UpgradeLevel: 0, Charge: null } &&
            issued.ItemFlows!.Count(f => f.RuleReference == "farm:axe") == 1, "one grade-zero instance");
        InitialWorld.Validate(issued);
        await using var reopened = await LobbySnapshot.OpenAsync(new Store(), issued);
        await using var retry = new LanFixture(reopened);
        await retry.Join(1);
        Check((await Order(retry, 1, "!axe")).Contains("Already issued") &&
            (await reopened.InspectAsync()).World.ItemFlows!.Count == 1, "axe replay after restart");
        Console.WriteLine("PASS starter axe, migration, duplicate request and rejoin");
    }

    public static async Task Run()
    {
        await StarterAxe();
        await NativeOrders();
        await TierProgression();
        await Rejections();
        await WalletClaims();
        var fresh = Supplies();
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), fresh);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        Check((await Order(lan, 1, "!smith 4")).Contains("2000g"), "show a quote before placing an order");
        await Enter(lan, 1, "Blacksmith", 3, 15);
        foreach (var bad in new[] { "!smith 4 steel", "!smith -1 copper", "!smith 0 copper",
            "!smith 12 copper", "!smith 13 copper", "!smith 1 copper", "!smith 4 copper 2", "!smith take" })
        {
            await Order(lan, 1, bad);
            var state = (await engine.InspectAsync()).World;
            Check(state.Players[0].Upgrade == null && Bag(state) == Bag(fresh) && state.Wallet == fresh.Wallet,
                "invalid order mutated state " + bad);
        }
        Check((await Order(lan, 1, "!SMITH 4 COPPER")).Contains("D3"), "start upgrade");
        Check((await Order(lan, 1, "!smith 4 copper")).Contains("D3"), "pending duplicate");
        Check((await Order(lan, 1, "!smith take")).Contains("D3"), "early collection");
        var save = (await engine.InspectAsync()).World;
        var pending = save.Players[0].Upgrade;
        Check(pending is { Price: 2000, Ready: false, TargetLevel: 1 } && pending.Tool == Bag(fresh).Slots[3] &&
            Bag(save).ActiveSlot == null && new[] { 3, 8, 9 }.All(i => Bag(save).Slots[i] == null) &&
            save.Wallet.Balance(1) == 0 && save.ItemFlows!.Count == 2 &&
            save.ItemFlows.Sum(flow => flow.Item.Quantity) == 5, "partial or duplicate payment");
        InitialWorld.Validate(save);
        Console.WriteLine("PASS smith counter quote, exact payment from two stacks, escrow and replay protection");
    }
}
