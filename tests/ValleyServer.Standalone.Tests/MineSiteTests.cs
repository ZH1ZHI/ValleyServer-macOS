using ValleyServer.Standalone;
using static FarmFixture;

static class MineSiteTests
{
    private static WorldSnapshot Farm(int players = 2)
    {
        var start = InitialWorld.Create(playerCount: players);
        return start with
        {
            Locations = start.Locations.Add(new(MineSite.First.LocationId, 20, 20, false))
                .Add(new(MineSite.Second.LocationId, 35, 35, false))
        };
    }

    private static async Task<long> Enter(ServerEngine e, Guid session, MineSite site, int offset = 0)
    {
        await Travel(e, session, site.LocationId, (int)site.Target.X + offset, (int)site.Target.Y);
        return (await Actor(e, session)).MovementEpoch;
    }

    public static async Task Contact()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: Farm());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        var site = MineSite.First;
        await Host(e.TouchMineTargetAsync(Guid.Empty, 0, site), ErrorCode.InvalidSession);
        await Host(e.StrikeMineTargetAsync(a, 0, site), ErrorCode.InvalidLocation);
        long far = await Enter(e, a, site, 3);
        await Host(e.StrikeMineTargetAsync(a, far, site), ErrorCode.OutOfReach);
        long epoch = await Enter(e, a, site, 2);
        await Host(e.TouchMineTargetAsync(a, epoch, site), ErrorCode.OutOfReach);
        await Host(e.StrikeMineTargetAsync(a, far, site), ErrorCode.StaleUpdate);
        await Host(e.StrikeMineTargetAsync(a, epoch, site with { Target = new(1, 1) }), ErrorCode.InvalidLocation);
        epoch = await Enter(e, a, site, 1);
        long other = await Enter(e, b, site);
        await Host(e.TouchMineTargetAsync(a, epoch, site));
        await Host(e.TouchMineTargetAsync(a, epoch, site), ErrorCode.InvalidPhase);
        await Host(e.TouchMineTargetAsync(b, other, site));
        var w = await Snapshot(e);
        Require(w.Players.All(p => p.Vitals!.Health == 99), "contact cooldown must be per player");
        Require((await e.GetActiveMapsAsync(a, 1))!.State.Health == 99, "scene health not refreshed");
        await Host(e.StrikeMineTargetAsync(a, epoch, site));
        await Host(e.StrikeMineTargetAsync(a, epoch, site), ErrorCode.InvalidPhase);
        Require((await e.GetActiveMapsAsync(b, 2))!.State.MineTargetHealth == 1, "second viewer missed a strike");
        await Host(e.StrikeMineTargetAsync(b, other, site));
        await Host(e.TouchMineTargetAsync(b, other, site), ErrorCode.StaleEntity);
        await Host(e.StrikeMineTargetAsync(a, epoch, site), ErrorCode.StaleEntity);
        var done = await Snapshot(e);
        Require(site.Health(done) == 0 && MineSite.Second.Health(done) == 2, "cross-floor damage");
        await Travel(e, a, "Town");
        Require((await e.GetActiveMapsAsync(a, 1))!.State.MineTargetHealth == null, "mine state outside a floor");
        InitialWorld.Validate(await Snapshot(e));
        var entry = done.TeamFlags.Single();
        Invalid(done with { TeamFlags = done.TeamFlags.SetItem(entry.Key, entry.Value with { Value = "1/-1" }) });
        Invalid(done with { TeamFlags = done.TeamFlags.SetItem(entry.Key, entry.Value with { Value = "2/1" }) });
        await Host(e.ClearWorldFlagAsync(new(FlagTarget.Team, entry.Key, entry.Value.Version, "fixture")),
            ErrorCode.AccessDenied);
        await Host(e.SetWorldFlagAsync(new(FlagTarget.Team, entry.Key, "1/1", entry.Value.Version, "fixture")),
            ErrorCode.AccessDenied);
    }

    public static async Task Resume()
    {
        var store = new MemoryStore();
        var site = MineSite.First;
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: Farm()))
        {
            var a = await JoinFarm(e);
            long epoch = await Enter(e, a, site, 1);
            await Host(e.ApplyDamageAsync(new(1, 98, 0, "fixture")));
            await Host(e.TouchMineTargetAsync(a, epoch, site));
            await Host(e.StrikeMineTargetAsync(a, epoch, site));
            await e.ShutdownAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var session = await JoinFarm(restored);
        var actor = await Actor(restored, session);
        var maps = await restored.GetActiveMapsAsync(session, 1);
        Require(maps!.State is { Health: 1, MineTargetHealth: 1 } && actor.LocationId == site.LocationId,
            "same-day restart lost the active floor or health");
        Require((await restored.TouchMineTargetAsync(session, actor.MovementEpoch, site)).Kind == ResultKind.NoChange,
            "host must not strand a player at zero health");
        await Travel(restored, session, "Town");
        await Morning(restored);
        Require(site.Health(await Snapshot(restored)) == 2, "new day must restore the target");
    }
}
