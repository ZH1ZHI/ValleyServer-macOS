using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

static class SeasonalForageTests
{
    private static readonly ForageSite Spring = new(new(1, 2), new("wild-herb", 1, ItemQuality.Silver))
        { Season = 0, ForagingExperience = 7 };
    private static readonly ForageSite Summer = new(new(1, 1), new("wild-herb", 1)) { Season = 1 };
    private static readonly ForageSite Permanent = new(new(3, 1), new("wood", 2));

    private static WorldSnapshot World(params ForageSite[] sites)
    {
        var world = InitialWorld.Create();
        return world with { Locations = world.Locations.Select(l => l.Id == "Farm"
            ? l with { ForageSites = sites.ToImmutableArray() } : l).ToImmutableArray() };
    }

    public static async Task Validate()
    {
        Invalid(World(Spring with { Season = -1 }));
        Invalid(World(Spring with { Season = 4 }));
        Invalid(World(Spring with { Reward = Spring.Reward with { Quality = (ItemQuality)42 } }));
        Invalid(World(Spring with { Season = null }));
        Invalid(World(Spring, Summer with { Tile = Spring.Tile }));
        var world = World(Spring, Summer);
        Invalid(world with { Revision = 1, Entities = world.Entities! with
            { Resources = [new("Farm", Summer.Tile, ResourceNodeKind.Forage, 1, 1)] } });
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
        await Host(e.GenerateForageAsync(new("Farm", Summer.Tile, ResourceNodeKind.Forage, world.Revision)),
            ErrorCode.OutOfSeason);
        Require((await Snapshot(e)).Revision == world.Revision, "inactive site consumed a revision");
    }

    public static async Task Quality() => await WithDisk(async store =>
    {
        long winner;
        long first;
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: World(Spring)))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await Travel(e, a, "Farm");
            await Travel(e, b, "Farm");
            await Host(e.GenerateForageAsync(new("Farm", Spring.Tile, ResourceNodeKind.Forage, (await Snapshot(e)).Revision)));
            var pile = (await e.GetActiveMapsAsync(a, 1))!.Forage.Single();
            first = pile.Node.Version;
            Require(pile.Reward == Spring.Reward, "incorrect item on the map");
            async Task<bool> Claim(Guid session, int slots) => await e.CollectForageAtAsync(session,
                (await Actor(e, session)).MovementEpoch, "Farm", Spring.Tile, first, slots);
            Require(!await Claim(a, 2), "full visible bag consumed a seasonal resource");
            var race = await Task.WhenAll(Claim(a, 12), Claim(b, 12));
            Require(race.Count(won => won) == 1, "duplicate seasonal grant");
            winner = race[0] ? 1 : 2;
            await e.SaveAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var w = await Snapshot(restored);
        Require(w.Entities!.Resources.IsEmpty && w.ItemFlows!.Single().Item == Spring.Reward &&
            Backpack(w, winner).Slots.Count(i => i == Spring.Reward) == 1 &&
            w.Players.Single(p => p.Id == winner).Activity.Entry(CollectionKind.Found, "wild-herb") is
                { Count: 1, BestQuality: ItemQuality.Silver } &&
            w.Players.Sum(p => p.Skills[SkillKind.Foraging].Experience) == 7, "quality, ownership or XP on reload");
        var actor = await JoinFarm(restored, winner);
        await Morning(restored);
        await Travel(restored, actor, "Farm");
        var fresh = (await Snapshot(restored)).Entities!.Resources.Single();
        long epoch = (await Actor(restored, actor)).MovementEpoch;
        Require(fresh.CreatedDayId == 2 && fresh.Version > first &&
            !await restored.CollectForageAtAsync(actor, epoch, "Farm", Spring.Tile, first, 12) &&
            await restored.CollectForageAtAsync(actor, epoch, "Farm", Spring.Tile, fresh.Version, 12) &&
            Backpack(await Snapshot(restored), winner).Slots.Any(s => s == Spring.Reward with { Quantity = 2 }),
            "stale generation or incorrect silver stack");
    });

    public static async Task Rollover()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: World(Spring, Summer, Permanent));
        var player = await JoinFarm(e);
        async Task Advance(int mornings)
        {
            for (int i = 0; i < mornings; i++)
            {
                await Morning(e);
                await e.DrainOutboundAsync(player);
            }
        }
        await Advance(27);
        var before = (await Snapshot(e)).Entities!.Resources;
        var spring = before.Single(n => n.Position == Spring.Tile);
        var wood = before.Single(n => n.Position == Permanent.Tile);
        Require(before.Length == 2 && spring.CreatedDayId == 2 && wood.CreatedDayId == 2, "early rotation");
        store.Fail = true;
        await Host(e.BeginDayTransitionAsync(new(28)), ErrorCode.StorageFailed);
        var pending = await e.InspectAsync();
        Require(pending.World.Entities!.Resources.SequenceEqual(before) &&
            !(await e.EventsAsync()).Any(x => x.Payload is ForageExpired), "expiry before save");
        store.Fail = false;
        await Host(e.RetryDayTransitionAsync(new(pending.Transition!.TransitionId)));
        var w = await Snapshot(e);
        var nodes = w.Entities!.Resources;
        Require(nodes.Length == 2 && nodes.Contains(wood) &&
            nodes.Single(n => n.Position == Summer.Tile).CreatedDayId == 29 &&
            store.Snapshot!.Entities!.Resources.ToHashSet().SetEquals(nodes) &&
            (await e.EventsAsync()).Select(x => x.Payload).OfType<ForageExpired>().Single().Node == spring &&
            w.ItemFlows!.Count == 0, "lost permanent site, duplicate expiration or stale season");
        await Travel(e, player, "Farm");
        var actor = await Actor(e, player);
        Require(!await e.CollectForageAtAsync(player, actor.MovementEpoch, "Farm", Spring.Tile, spring.Version, 12),
            "expired node still collectable");
        await Host(e.GenerateDebrisAsync(new("Farm", Spring.Tile, ResourceNodeKind.Rock, (await Snapshot(e)).Revision)));
        await Advance(84);
        var nextYear = await Snapshot(e);
        var remaining = nextYear.Entities!.Resources;
        Require(remaining.Length == 2 && remaining.Contains(wood) &&
            remaining.Single(n => n.Position == Spring.Tile).Kind == ResourceNodeKind.Rock,
            "blocked site respawned or winter carryover");
    }
}
