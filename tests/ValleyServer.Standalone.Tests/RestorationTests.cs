using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

static partial class RestorationTests
{
    private static WorldSnapshot Farm()
    {
        var farm = InitialWorld.Create();
        return StandardBundles.WithDefinitions(farm with
        {
            Revision = 1,
            TeamFlags = farm.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "fixture")),
            Locations = farm.Locations.Add(new("CommunityCenter", 70, 30, false))
                .Add(new("Forest", 120, 120, false)).Add(new("WizardHouse", 14, 25, false))
                .Add(new("FishShop", 12, 10, false)).Add(new("BoatTunnel", 16, 14, false))
        });
    }

    private static async Task<long> Enter(ServerEngine e, Guid id, int room = 1)
    {
        var spot = StandardBundles.Note(room);
        if ((await Actor(e, id)).LocationId != "CommunityCenter") await Travel(e, id, "Town");
        await Travel(e, id, "CommunityCenter", (int)spot.X, (int)spot.Y + 1);
        return (await Actor(e, id)).MovementEpoch;
    }

    public static Task Scroll() => WithDisk(async store =>
    {
        Require(StandardBundles.All.Length == 30 && StandardBundles.All.Sum(b => b.Price) == 42500, "standard rules");
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: Farm()))
        {
            var a = await JoinFarm(e);
            long epoch = await Enter(e, a);
            await Host(e.DonateAsync(a, epoch, 13, 0, 0, 0, 0), ErrorCode.MissingPrerequisite);
            await Host(e.InspectScrollAsync(a, epoch));
            await Travel(e, a, "Forest");
            await RejectWith(e, new ChangePlayerLocation(a, "WizardHouse", new(8, 24), 0,
                (await Actor(e, a)).MovementEpoch), ErrorCode.MissingPrerequisite);
            await Morning(e);
            await e.ShutdownAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var session = await JoinFarm(restored);
        await Travel(restored, session, "Forest");
        await Travel(restored, session, "WizardHouse", 8, 24);
        await Host(restored.LearnScrollAsync(session, (await Actor(restored, session)).MovementEpoch));
        var state = (await Snapshot(restored)).Restoration;
        Require(state.ScrollDay(1) == 1 && state.CanRead(1) && !state.CanRead(2), "invitation lost or shared");
    });

    private static WorldSnapshot Readable()
    {
        var w = Farm();
        return w with
        {
            Calendar = new(1, 0, 2, 1100), Revision = 4,
            Shop = ShopState.Fresh(2), Conditions = DailyConditions.Create(w.WorldId, 2),
            Restoration = new()
            {
                Version = 4, Readers = [1, 2], ScrollDays = ImmutableDictionary<long, long>.Empty.Add(1, 1).Add(2, 1)
            }
        };
    }

    private static async Task Deposit(ServerEngine e, Guid s, int id, int index, long epoch, int slot = 8)
    {
        var ingredient = StandardBundles.Find(id)!.Items[index];
        await Grant(e, slot, StandardBundles.ItemId(ingredient.ObjectId), ingredient.Count, ingredient.Minimum);
        var before = await Snapshot(e);
        await Host(e.DonateAsync(s, epoch, id, index, slot, Backpack(before).Version, before.Restoration.Version));
        Require(Backpack(await Snapshot(e)).Slots[slot] == null, "material not consumed");
    }

    public static Task Contributions() => WithDisk(async store =>
    {
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: Readable()))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            long x = await Enter(e, a), y = await Enter(e, b);
            var shortStack = await Snapshot(e);
            await Host(e.DonateAsync(a, x, 17, 0, 0, Backpack(shortStack).Version, shortStack.Restoration.Version),
                ErrorCode.InsufficientItems);
            var unchanged = await Snapshot(e);
            Require(unchanged.Revision == shortStack.Revision && unchanged.Restoration.Slots.Count == 0 &&
                Backpack(unchanged).Slots[0] == Backpack(shortStack).Slots[0], "insufficient wood spent");
            await Grant(e, 8, "cc-16");
            await Grant(e, 8, "cc-16", id: 2);
            var w = await Snapshot(e);
            var results = await Task.WhenAll(e.DonateAsync(a, x, 13, 0, 8, Backpack(w).Version, 4),
                e.DonateAsync(b, y, 13, 0, 8, Backpack(w, 2).Version, 4));
            Require(results.Count(r => r.Kind == ResultKind.Applied) == 1 &&
                results.Count(r => r.Error == ErrorCode.StaleEntity) == 1, "concurrent donation");
            w = await Snapshot(e);
            Require(new[] { Backpack(w), Backpack(w, 2) }.Count(bag => bag.Slots[8] == null) == 1, "double charge");
            await Host(e.DonateAsync(a, x, 3, 0, 8, Backpack(w).Version, 5), ErrorCode.MissingPrerequisite);
            for (int i = 1; i < 4; i++) await Deposit(e, a, 13, i, x, 9);
            w = await Snapshot(e);
            Require(w.Restoration.Completed(13) && w.Restoration.RoomUnlocked(0) && w.Restoration.RoomUnlocked(2)
                && !w.Restoration.RoomUnlocked(3), "room progression");
            await Host(e.DonateAsync(a, x, 3, 0, 8, Backpack(w).Version, 8), ErrorCode.OutOfReach);
            x = await Enter(e, a, 0);
            await Grant(e, 9, "turnip", 5, ItemQuality.Silver);
            w = await Snapshot(e);
            await Host(e.DonateAsync(a, x, 3, 0, 9, Backpack(w).Version, 8), ErrorCode.IncompatibleStack);
            Require((await Snapshot(e)).Revision == w.Revision, "wrong quality spent");
            for (int i = 0; i < 3; i++) await Deposit(e, a, 3, i, x, 10);
            w = await Snapshot(e);
            await Host(e.DonateAsync(a, x, 3, 3, 10, Backpack(w).Version, 11), ErrorCode.StaleEntity);
            Require(w.Restoration.RoomUnlocked(3) && !w.Restoration.RoomUnlocked(5), "boiler threshold");
            Invalid(w with { Restoration = w.Restoration with { Slots = w.Restoration.Slots.SetItem(3, [0, 0, 1]) } });
            await e.ShutdownAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var farm = await Snapshot(restored);
        Require(farm.Restoration.Completed(13) && farm.Restoration.Completed(3) &&
            farm.Restoration.CompletedCount == 2, "bundle progress after restart");
    });
}
