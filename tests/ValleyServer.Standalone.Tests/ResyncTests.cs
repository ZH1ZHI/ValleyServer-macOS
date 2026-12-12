using ValleyServer.Standalone;
using static FarmFixture;

static class ResyncTests
{
    private static async Task<JoinBaseline> Recover(ServerEngine e, Guid session)
    {
        var revision = (await Snapshot(e)).Revision;
        await Apply(e, new RequestResync(session, 0));
        var baseline = (JoinBaseline)(await e.DrainOutboundAsync(session)).Single().Payload;
        Require(baseline.World.Revision == revision && (await Snapshot(e)).Revision == revision, "resync mutated world");
        return baseline;
    }

    public static async Task Gift()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        await Host(e.CreatePlayerAsync(new(3, "Ivy", "Cabin", new(4, 2), 0)));
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        var c = await JoinFarm(e, 3);
        await e.DrainOutboundAsync(b);
        await Apply(e, new TransferGiftToPlayer(a, 2, 0, 0, 0, 0));
        await Host(e.BeginReadyCheckAsync(new(1)));

        var lost = await e.DrainOutboundAsync(b);
        var original = lost.Select(m => m.Payload).OfType<SocialInvitation>().Single();
        var started = lost.Single(m => m.Payload is EventUpdate { Event.Payload: ReadyCheckStarted });
        var baseline = await Recover(e, b);
        var gift = baseline.Invitations.Single();
        Require(gift == original && gift is { GiftSlot: null, BagVersion: null, Gift.Quantity: 1 },
            "recipient must recover the same redacted offer");
        Require(started.Payload is EventUpdate { Event.Payload: ReadyCheckStarted start }
            && baseline.ReadyCheck == start.Check && baseline.OnlinePlayers.All(p => p.SleepCheckId == null),
            "host check must be visible before bed entry");
        foreach (var other in new[] { a, c })
        {
            await e.DrainOutboundAsync(other);
            Require((await Recover(e, other)).Invitations.IsEmpty, "private offer escaped the receiving session");
        }
        Require((await Recover(e, b)).Invitations.Single() == gift, "resync changed pending offer");
        var accept = new RespondToProposal(b, gift.Id, true);
        await Apply(e, accept);
        await RejectWith(e, accept, ErrorCode.StaleEntity);
        var w = await Snapshot(e);
        Require(Backpack(w).Slots[0]?.Quantity == 9 && Backpack(w, 2).Slots[0]?.Quantity == 11
            && (await e.EventsAsync()).Count(x => x.Payload is PlayerGiftTransferred) == 1, "exactly one transfer");
        await e.DrainOutboundAsync(b);
        Require((await Recover(e, b)).Invitations.IsEmpty, "resolved offer returned");
    }

    public static async Task Sleep()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await e.DrainOutboundAsync(b);
        await Apply(e, new EnterBed(a, 1, 0));
        await Apply(e, new EnterBed(b, 1, 0));
        var id = (await Actor(e, a)).SleepCheckId!.Value;
        await Apply(e, new SetReady(a, id, true, 1));
        var lost = await e.DrainOutboundAsync(b);
        Require(lost.Any(m => m.Payload is EventUpdate { Event.Payload: ReadyCheckStarted })
            && lost.Any(m => m.Payload is EventUpdate { Event.Payload: PlayerReadyChanged { PlayerId: 1, Ready: true } }),
            "lost both start and vote");

        var baseline = await Recover(e, b);
        var check = baseline.ReadyCheck ?? throw new Exception("missing vote");
        var self = baseline.OnlinePlayers.Single(p => p.SessionId == b);
        Require(check.Id == id && check.DayId == 1 && check.Participants.SetEquals([1L, 2L])
            && check.ReadyPlayers.SetEquals([1L]) && self.SleepCheckId == check.Id, "incorrect partial vote");
        var vote = new SetReady(b, check.Id, true, self.SleepVersion);
        await Apply(e, vote);
        await RejectWith(e, vote, ErrorCode.StaleEntity);
        var updates = await e.DrainOutboundAsync(b);
        Require(updates.Count(m => m.Payload is EventUpdate { Event.Payload: DayStarted }) == 1, "one new day");
        var morning = await Recover(e, b);
        Require(morning.ReadyCheck == null && morning.World.Calendar.DayId == 2, "completed vote returned");
    }

    public static async Task Cleanup()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Apply(e, new TransferGiftToPlayer(a, 2, 0, 0, 0, 0));
        await Host(e.BeginReadyCheckAsync(new(1)));
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(14));
        await e.DrainOutboundAsync(b);
        var pending = await Recover(e, b);
        var gift = pending.Invitations.Single();
        await Host(e.CancelReadyCheckAsync(new(pending.ReadyCheck!.Id)));
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        await e.DrainOutboundAsync(b);
        var cleared = await Recover(e, b);
        Require(cleared.ReadyCheck == null && cleared.Invitations.IsEmpty, "obsolete actions survived resync");
        await RejectWith(e, new RespondToProposal(b, gift.Id, true), ErrorCode.StaleEntity);
    }
}
