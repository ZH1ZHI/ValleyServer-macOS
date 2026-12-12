using ValleyServer.Standalone;
using static FarmFixture;

static class SocialTests
{
    private static async Task<Guid> Invitation(ServerEngine e) => (await e.InspectAsync()).Invitations.Single().Id;

    public static async Task Gifts()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Grant(e, 2, "ring");
        var ring = Backpack(await Snapshot(e)).Slots[2]!;
        await Grant(e, 2, "hat", id: 2);
        await Grant(e, 3, "boots", id: 2);
        await Host(e.ResizeInventoryAsync(new(2, 5, 2)));
        await Apply(e, new TransferGiftToPlayer(a, 2, 0, 2, 1, 0));
        var response = new RespondToProposal(b, await Invitation(e), true);
        await RejectWith(e, response with { SessionId = a }, ErrorCode.StaleEntity);
        await RejectWith(e, response, ErrorCode.InventoryFull);
        Require(Backpack(await Snapshot(e)).Slots[2] == ring, "no premature deduction");
        await Host(e.ResizeInventoryAsync(new(2, 6, 3)));
        await Apply(e, response);
        await RejectWith(e, response, ErrorCode.StaleEntity);
        var w = await Snapshot(e);
        Require(Backpack(w, 2).Slots[5] == ring && Backpack(w).Slots[2] == null && w.Bonds.Single().Points == 10, "exact gift");
        await RejectWith(e, new TransferGiftToPlayer(b, 1, 1, 0, 5, 0), ErrorCode.PurchaseLimit);
        await Apply(e, new ProposeRelationship(a, Partner.Player(2), 1, 0));
        await Apply(e, new LeavePlayer(b));
        Require((await e.InspectAsync()).Invitations.IsEmpty, "disconnect clears consent");
        b = await JoinFarm(e, 2);
        await Morning(e);
        await Apply(e, new TransferGiftToPlayer(a, 2, 1, 0, 2, (await Actor(e, a)).MovementEpoch));
        await Grant(e, 2, "stone");
        await RejectWith(e, new RespondToProposal(b, await Invitation(e), true), ErrorCode.StaleInventory);
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(21));
        Require((await e.InspectAsync()).Invitations.IsEmpty, "expired consent");
    }

    public static async Task Family()
    {
        var m = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(m);
        var a = await JoinFarm(e);
        await Host(e.SpawnNpcAsync(new("Ash", "Town", new(4, 4), 1)));
        Guid npc = (await Snapshot(e)).Entities!.Npcs.Single().Id;
        await Travel(e, a, "Town", 4, 4);
        await Apply(e, new GiveGift(a, npc, 0, 0, 0, 0, 1));
        await RejectWith(e, new GiveGift(a, npc, 0, 1, 0, 1, 1), ErrorCode.PurchaseLimit);
        await Apply(e, new ProposeRelationship(a, Partner.Npc(npc), 1, 1));
        await RejectWith(e, new ProposeMarriage(a, Partner.Npc(npc), 2, 1), ErrorCode.MissingPrerequisite);
        await Morning(e);
        await Travel(e, a, "Town", 4, 4);
        long epoch = (await Actor(e, a)).MovementEpoch;
        await Apply(e, new GiveGift(a, npc, 0, 2, 0, 1, epoch));
        await Apply(e, new ProposeMarriage(a, Partner.Npc(npc), 3, epoch));
        await Host(e.RemoveNpcAsync(new(npc, 0)), ErrorCode.ResourceBusy);
        m.Fail = true;
        await e.BeginDayTransitionAsync(new(2));
        Require((await Snapshot(e)).Bonds.Single().Status == RelationshipStatus.Engaged
            && !(await e.EventsAsync()).Any(x => x.Payload is WeddingCompleted), "wedding hidden on failure");
        m.Fail = false;
        await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
        var married = await Snapshot(e);
        epoch = (await Actor(e, a)).MovementEpoch;
        Require(married.Bonds.Single().Status == RelationshipStatus.Married && married.Entities!.Npcs.Single().LocationId == "Cabin",
            "spouse at household");
        await RejectWith(e, new GiveGift(a, npc, 1, 5, 0, 2, epoch), ErrorCode.PurchaseLimit);
        await Credit(e, 80);
        await Apply(e, new RenovateHouse(a, 0, epoch, 1));
        await Apply(e, new ChooseFamilyOutcome(a, "Finch", 5, epoch));
        await RejectWith(e, new ChooseFamilyOutcome(a, "Finch", 5, epoch), ErrorCode.StaleEntity);
        for (int i = 0; i < 5; i++) await Morning(e);
        Require((await Snapshot(e)).Players[0].Children.Single().Stage == 2, "child progression");
        await Apply(e, new GiveGift(a, npc, 1, 6, 0, 2, (await Actor(e, a)).MovementEpoch));
        await Apply(e, new RequestDivorce(a, 7));
        await Morning(e);
        var w = await Snapshot(e);
        Require(w.Bonds.Single().Status == RelationshipStatus.Friends && w.Entities!.Npcs.Single().LocationId == "Town"
            && (await e.EventsAsync()).Count(x => x.Payload is WeddingCompleted) == 1
            && (await e.EventsAsync()).Count(x => x.Payload is ChildGrowthAdvanced) == 2, "one wedding, two growth milestones");
        await Host(e.RemoveNpcAsync(new(npc, 2)));
        InitialWorld.Validate(await Snapshot(e));
    }

    public static Task Couple() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 48 });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await Host(e.ApplyFriendshipChangeAsync(new(2, Partner.Player(1), 25, 0, "fixture")));
            await Apply(e, new ProposeRelationship(a, Partner.Player(2), 1, 0));
            await Apply(e, new RespondToProposal(b, await Invitation(e), true));
            var propose = new ProposeMarriage(b, Partner.Player(1), 2, 0);
            await Apply(e, propose);
            await Apply(e, new RespondToProposal(a, await Invitation(e), false));
            await Apply(e, propose);
            await Apply(e, new RespondToProposal(a, await Invitation(e), true));
            await Morning(e);
            var w = await Snapshot(e);
            Require(w.Bonds.Single() is { PlayerId: 1, Householder: 2, Status: RelationshipStatus.Married }, "canonical pair");
            await Host(e.DeletePlayerAsync(new(2, 1, w.Revision)), ErrorCode.ResourceBusy);
            Invalid(w with { Bonds = w.Bonds.Add(w.Bonds.Single()) });
            await Apply(e, new RequestDivorce(a, 4));
            await e.SaveAsync();
        }
        await using var r = await ServerEngine.CreateAsync(store);
        await JoinFarm(r);
        await Morning(r);
        Require((await r.EventsAsync()).Any(x => x.Payload is PlayerMarriageChanged { Married: false }), "divorce with offline spouse");
    });
}
