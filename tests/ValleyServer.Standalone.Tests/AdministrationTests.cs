using ValleyServer.Standalone;
using static FarmFixture;

static class AdministrationTests
{
    private static async Task<ServerEvent[]> Drain(ServerEngine e, Guid id) =>
        (await e.DrainOutboundAsync(id)).Select(m => m.Payload).OfType<EventUpdate>().Select(u => u.Event.Payload).ToArray();

    public static Task Access() => WithDisk(async store =>
    {
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Apply(e, new OpenChest(a, "starter"));
            await Host(e.SetPlayerPermissionAsync(new(1, (PlayerPermissions)16, 0)), ErrorCode.InvalidPayload);
            await Host(e.SetPlayerPermissionAsync(new(1, PlayerPermissions.Emote, 0)));
            Require((await e.InspectAsync()).ChestAccess.IsEmpty, "revoked chest is unlocked");
            await RejectWith(e, new SendChat(a, 0, ChatScope.Team, "hello"), ErrorCode.AccessDenied);
            await RejectWith(e, new OpenChest(a, "starter"), ErrorCode.AccessDenied);
            await RejectWith(e, new PlaceChest(a, 4, new(2, 3), 0), ErrorCode.AccessDenied);
            Require((await e.AcquireResourceLockAsync(new(a, new(ResourceKind.Chest, "starter")))).Result.Error == ErrorCode.AccessDenied,
                "cannot bypass chest permission");
            await Apply(e, new SendEmote(a, 0, 0, "wave"));
            await Host(e.SetPlayerBanAsync(new(1, true, 0)), ErrorCode.StaleEntity);
            await Host(e.SetPlayerBanAsync(new(1, true, 1)));
            Require((await e.InspectAsync()).OnlinePlayers.IsEmpty, "immediate eviction");
            await RejectWith(e, new SendEmote(a, 1, 0, "wave"), ErrorCode.InvalidSession);
            var w = await Snapshot(e);
            Require(w.Players[0].Access == new PlayerAccess(2, PlayerPermissions.Emote, true), "ban persisted on leave");
            Invalid(w with { Players = w.Players.SetItem(0, w.Players[0] with { Access = new(1, (PlayerPermissions)16) }) });
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var s = Guid.NewGuid();
        await Apply(restored, new OpenSession(s));
        Require((await restored.DrainOutboundAsync(s)).Single().Payload is AvailablePlayers { Players: [{ Id: 2 }] }, "ban hidden in lobby");
        await RejectWith(restored, new JoinPlayer(s, 1), ErrorCode.AccessDenied);
        await Host(restored.SetPlayerBanAsync(new(1, false, 2)));
        await Apply(restored, new JoinPlayer(s, 1));
        var baseline = (JoinBaseline)(await restored.DrainOutboundAsync(s)).Single().Payload;
        Require(baseline.World.Entities!.Inventories.Single().Id == "player:1" && baseline.World.Players[0].Access.Version == 3,
            "restricted projection");
        await Host(restored.SetPlayerPermissionAsync(new(1, PlayerPermissions.All, 3)));
        Require((await restored.DrainOutboundAsync(s)).Select(m => m.Payload).OfType<JoinBaseline>()
            .Single().World.Entities!.Inventories.Any(i => i.Id == "chest:starter"), "permission change refreshes visible inventories");
        await Apply(restored, new OpenChest(s, "starter"));
        var log = await restored.EventsAsync();
        Require(log.Single(x => x.Payload is PlayerJoinAborted).Payload is PlayerJoinAborted { Reason: ErrorCode.AccessDenied }
            && log.Any(x => x.Payload is PlayerPermissionChanged) && log.Any(x => x.Payload is PlayerBanChanged), "administration facts");
    });

    public static async Task Messages()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        await Host(e.CreatePlayerAsync(new(3, "Ivy", "Cabin", new(4, 2), 0)));
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        var c = await JoinFarm(e, 3);
        await Travel(e, c, "Town");
        await Drain(e, a);
        await Drain(e, b);
        await Drain(e, c);
        var revision = (await Snapshot(e)).Revision;
        var chat = new SendChat(a, 0, ChatScope.Location, "Hi");
        await RejectWith(e, chat with { Text = "bad\nline" }, ErrorCode.InvalidPayload);
        await Apply(e, chat);
        await RejectWith(e, chat, ErrorCode.StaleUpdate);
        await RejectWith(e, chat with { Sequence = 1, Language = "bad" }, ErrorCode.InvalidPayload);
        await Apply(e, new SendChat(a, 1, ChatScope.Private, "Hi Ivy", 3) { Language = "en" });
        await RejectWith(e, new SendChat(a, 2, ChatScope.Private, "?", 4), ErrorCode.RoleUnavailable);
        await Apply(e, new SendChat(a, 2, ChatScope.Team, "To all"));
        await Apply(e, new SendEmote(a, 0, 0, "wave"));
        await RejectWith(e, new SendEmote(a, 0, 0, "wave"), ErrorCode.StaleUpdate);
        await RejectWith(e, new SendEmote(a, 1, 1, "wave"), ErrorCode.StaleUpdate);
        var message = new PublishAnnouncement(Guid.NewGuid(), "Market is open");
        await Host(e.PublishAnnouncementAsync(message));
        Require((await e.PublishAnnouncementAsync(message)).Kind == ResultKind.NoChange, "announcement dedupe");
        await Host(e.IssueNotificationAsync(new(message.OperationId, 2, "bad")), ErrorCode.InvalidPayload);
        await Host(e.IssueNotificationAsync(new(Guid.NewGuid(), 2, "Personal")));
        Require((await Drain(e, a)) is [ChatMessageAccepted, ChatMessageAccepted, ChatMessageAccepted, AnnouncementPublished],
            "sender chat echo, no emote echo");
        Require((await Drain(e, b)) is [ChatMessageAccepted { Scope: ChatScope.Location }, ChatMessageAccepted { Scope: ChatScope.Team },
            PlayerEmoteTriggered, AnnouncementPublished, PlayerNotificationIssued { PlayerId: 2 }], "local audience");
        Require((await Drain(e, c)) is [ChatMessageAccepted { Scope: ChatScope.Private, PlayerId: 1, Language: "en" },
            ChatMessageAccepted { Scope: ChatScope.Team }, AnnouncementPublished], "private and global delivery only");
        Require((await Snapshot(e)).Revision == revision, "communications are transient");
    }

    public static async Task Projection()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        await Grant(e, 2, "ore", 19);
        var b = await JoinFarm(e, 2);
        var baseline = (await e.DrainOutboundAsync(b)).Select(x => x.Payload).OfType<JoinBaseline>().Single().World;
        Require(baseline.ViewerId == 2 && baseline.Entities!.Inventories.All(i => i.Id != "player:1")
            && baseline.ItemFlows!.Count == 0, "no peer ledger or bag in baseline");
        Invalid(baseline);
        await Drain(e, a);
        await Grant(e, 3, "relic");
        await Apply(e, new TransferItems(a, "player:1", 2, "player:1", 5, 2, 2, 2));
        await Apply(e, new SelectActiveItem(a, 2, 3));
        Require((await Drain(e, b)) is [ActiveItemChanged { Item.Quantity: 1, AfterSlot: null, BackpackVersion.InventoryId: "" }],
            "only visible hand, no bag or quantities");
        Require((await Drain(e, a)) is [ItemsGranted, ItemsTransferred { Changes.Length: 2 }, ActiveItemChanged { Item.Quantity: 17 }],
            "owner retains complete delta");
        await Apply(e, new OpenChest(a, "starter"));
        var lease = (await e.InspectAsync()).ChestAccess.Single().LeaseId;
        await Apply(e, new TransferItems(a, "player:1", 0, "chest:starter", 0, 1, 4, 0, lease));
        var visible = (await Drain(e, b)).OfType<ItemsTransferred>().Single();
        var full = (await Drain(e, a)).OfType<ItemsTransferred>().Single();
        Require(visible.Changes is [{ InventoryId: "chest:starter" }] && visible.Versions.Length == 1
            && full.Changes.Length == 2, "split private and shared changes");
        await Apply(e, new TransferGiftToPlayer(a, 2, 0, 2, 5, 0));
        var invite = (SocialInvitation)(await e.DrainOutboundAsync(b)).Single().Payload;
        Require(invite.GiftSlot == null && invite.BagVersion == null && invite.Gift!.Quantity == 1, "gift offer hides source bag");
        await Apply(e, new RespondToProposal(b, invite.Id, true));
        var sent = (await Drain(e, a)).OfType<PlayerGiftTransferred>().Single();
        var received = (await Drain(e, b)).OfType<PlayerGiftTransferred>().Single();
        Require(sent.Received.Slots.IsEmpty && sent.Paid.After!.Quantity == 16 && received.Paid.Before == null
            && received.Paid.InventoryId == "" && received.Received.Slots.Any(i => i?.DefinitionId == "ore"), "two independent projections");
        InitialWorld.Validate(await Snapshot(e));
    }

    public static async Task Lifecycle()
    {
        var m = new MemoryStore { Snapshot = InitialWorld.Create() with { SchemaVersion = 55 } };
        await using var e = await ServerEngine.CreateAsync(m);
        var startup = await e.EventsAsync();
        Require(startup.Select(x => x.Payload).ToArray() is [WorldMigrated { PreviousSchema: 55 }, WorldLoaded]
            && (await e.InspectAsync()).Save.Dirty, "upgrade announced and dirty");
        var a = await JoinFarm(e);
        await e.DrainOutboundAsync(a);
        await Travel(e, a, "Town");
        await e.DrainOutboundAsync(a);
        var revision = (await Snapshot(e)).Revision;
        await RejectWith(e, new RequestResync(a, -1), ErrorCode.InvalidPayload);
        await Apply(e, new RequestResync(a, 0));
        await Walk(e, a, new(3, 2));
        var packets = await e.DrainOutboundAsync(a);
        Require(packets is [{ Payload: JoinBaseline }, { Payload: EventUpdate { Event.Payload: PlayerPositionChanged } }]
            && packets[0].WorldRevision == revision && packets[1].WorldRevision == revision + 1, "fresh baseline before future changes");
        var log = await e.EventsAsync();
        Require(log.Count(x => x.Payload is ReplicationBaselineEstablished) == 2
            && log.Any(x => x.Payload is ReplicationResyncRequired { Reason: "requested" })
            && log.Count(x => x.Payload is ReplicationScopeChanged) >= 2
            && log.Single(x => x.Payload is PlayerJoinReserved).CausationId == log.Single(x => x.Payload is PlayerJoined).CausationId,
            "scope and causal ordering");
        m.Fail = true;
        try { await e.ShutdownAsync(); throw new Exception("unexpected shutdown success"); }
        catch (IOException) { }
        finally { m.Fail = false; }
        Require(!(await e.EventsAsync()).Any(x => x.Payload is ServerStopped), "failed shutdown still pending");
        var receipt = await e.ShutdownAsync();
        await e.ShutdownAsync();
        log = await e.EventsAsync();
        Require(log.Count(x => x.Payload is ServerStopping) == 1
            && log.Single(x => x.Payload is ServerStopped).Payload is ServerStopped stop && stop.SaveId == receipt.SaveId
            && stop.SavedRevision == receipt.Revision, "successful final save is the stop barrier");
    }
}
