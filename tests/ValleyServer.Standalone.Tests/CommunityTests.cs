using ValleyServer.Standalone;
using static FarmFixture;

static class CommunityTests
{
    public static async Task Restoration()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await RejectWith(e, new ContributeBundle(a, 0, 0, 0, BundleKind.Supplies, 0), ErrorCode.OutOfReach);
        await Travel(e, a, "Town");
        await Travel(e, b, "Town");
        await Apply(e, new ContributeBundle(a, 0, 0, 1, BundleKind.Supplies, 0));
        await RejectWith(e, new BuyJojaMembership(b, 1, 0, 1, 0), ErrorCode.MissingPrerequisite);
        await RejectWith(e, new ContributeBundle(b, 0, 0, 1, BundleKind.Supplies, 0), ErrorCode.StaleEntity);
        await RejectWith(e, new ContributeBundle(b, 1, 0, 1, BundleKind.Supplies, 0), ErrorCode.InvalidPayload);
        await Apply(e, new ContributeBundle(b, 1, 0, 1, BundleKind.Supplies, 1));
        await Apply(e, new ClaimBundleReward(a, 2, 1, 1, BundleKind.Supplies, 2));
        await RejectWith(e, new ClaimBundleReward(b, 3, 1, 1, BundleKind.Supplies, 2), ErrorCode.MissingPrerequisite);
        await Grant(e, 3, "turnip");
        await Grant(e, 5, "bean");
        await Apply(e, new ContributeBundle(a, 3, 4, 1, BundleKind.Harvest, 3));
        await Apply(e, new ContributeBundle(a, 4, 5, 1, BundleKind.Harvest, 5));
        var w = await Snapshot(e);
        var state = w.Community;
        Require(Backpack(w).Slots[0]!.Quantity == 5 && Backpack(w, 2).Slots[1]!.Quantity == 2
            && state.Ferry && state.BundleRewards.Count == 1 && state.Bundles.Length == 4, "shared contributions");
        var facts = (await e.EventsAsync()).Select(x => x.Payload).ToArray();
        Require(facts.OfType<BundleCompleted>().Count() == 2 && facts.OfType<CommunityCenterRestored>().Count() == 1
            && facts.OfType<WorldAreaUnlocked>().Count() == 1, "once per project");
        InitialWorld.Validate(w);
        Invalid(w with { Community = state with { Island = null } });
        Invalid(w with { Community = state with { Bundles = state.Bundles.SetItem(0, state.Bundles[0] with { PlayerId = 2 }) } });
        await Host(e.RetireLocationAsync(new(state.IslandId!, state.Island!.Value)), ErrorCode.LocationBusy);
        await Host(e.UpdateRouteAsync(new(false, 5)));
        await RejectWith(e, new ChangePlayerLocation(a, state.IslandId!, new(2, 2), 2, 1), ErrorCode.AccessDenied);
        await Host(e.UpdateRouteAsync(new(true, 6)));
        await Travel(e, a, state.IslandId!);
        await Host(e.UpdateRouteAsync(new(false, 7)));
        await Travel(e, a, "Town");
    }

    public static async Task Membership()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Travel(e, a, "Town");
        await Travel(e, b, "Town");
        await RejectWith(e, new BuyJojaMembership(a, 0, 0, 1, 0), ErrorCode.InsufficientFunds);
        await Credit(e, 400);
        await Apply(e, new BuyJojaMembership(a, 0, 0, 1, 1));
        await RejectWith(e, new ContributeBundle(b, 1, 0, 1, BundleKind.Supplies, 1), ErrorCode.InvalidPhase);
        await RejectWith(e, new PurchaseCommunityUpgrade(a, 1, 0, 1, 1), ErrorCode.StaleEntity);
        var results = await Task.WhenAll(e.ExecuteAsync(new PurchaseCommunityUpgrade(a, 1, 0, 1, 2)),
            e.ExecuteAsync(new PurchaseCommunityUpgrade(b, 1, 0, 1, 2)));
        var w = await Snapshot(e);
        Require(results.Count(r => r.Kind == ResultKind.Applied) == 1 && w.Wallet.Balance(1) == 0
            && w.Community.Ferry && w.Community.Path == DevelopmentPath.Membership, "one upgrade");
        InitialWorld.Validate(w);
        await Travel(e, b, "Farm");
        await RejectWith(e, new ChangePlayerLocation(b, w.Community.IslandId!, new(3, 3), 2, 2), ErrorCode.AccessDenied);
    }

    public static Task Museum() => WithDisk(async store =>
    {
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Travel(e, a, "Town");
            await Grant(e, 2, "ore", 2);
            await Grant(e, 3, "relic");
            await Apply(e, new DonateMuseumItem(a, 0, 2, 1, 2, 0));
            await RejectWith(e, new DonateMuseumItem(a, 1, 3, 1, 2, 1), ErrorCode.InvalidPayload);
            await RejectWith(e, new DonateMuseumItem(a, 1, 3, 1, 3, 0), ErrorCode.InvalidPayload);
            await RejectWith(e, new ClaimMuseumReward(a, 1, 3, 1, 5), ErrorCode.MissingPrerequisite);
            await Apply(e, new DonateMuseumItem(a, 1, 3, 1, 3, 1));
            await Apply(e, new RearrangeMuseum(a, 2, 4, 1, 0, 1));
            await RejectWith(e, new ClaimMuseumReward(a, 3, 4, 1, 0), ErrorCode.IncompatibleStack);
            await Apply(e, new ClaimMuseumReward(a, 3, 4, 1, 3));
            await e.SaveAsync();
        }
        await using var loaded = await ServerEngine.CreateAsync(store);
        var b = await JoinFarm(loaded, 2);
        await Travel(loaded, b, "Town");
        await RejectWith(loaded, new ClaimMuseumReward(b, 4, 0, 1, 3), ErrorCode.MissingPrerequisite);
        var w = await Snapshot(loaded);
        var state = w.Community;
        Require(state.Exhibits[0].DisplaySlot == 1 && state.Exhibits[1].DisplaySlot == 0
            && Backpack(w).Slots[3]?.DefinitionId == "field-guide", "restored exhibits");
        Invalid(w with { Community = state with { MuseumReward = new(Guid.NewGuid(), 1) } });
        Invalid(w with { Community = state with { Exhibits = state.Exhibits.SetItem(0, state.Exhibits[0] with { DisplaySlot = 0 }) } });
    });
}
