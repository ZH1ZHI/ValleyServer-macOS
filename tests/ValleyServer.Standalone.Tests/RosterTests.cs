using ValleyServer.Standalone;
using static FarmFixture;

static class RosterTests
{
    public static async Task Profiles()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var create = new CreatePlayer(3, "Alba", "Cabin", new(4, 2), 0);
        await Host(e.CreatePlayerAsync(create with { Bed = new(3, 2) }), ErrorCode.PositionBlocked);
        await Host(e.CreatePlayerAsync(create with { Bed = new(3, 3) }), ErrorCode.PositionBlocked);
        await Host(e.CreatePlayerAsync(create with { Name = "  " }), ErrorCode.InvalidPayload);
        await Host(e.CreatePlayerAsync(create));
        await Host(e.CreatePlayerAsync(create), ErrorCode.StaleEntity);
        await Host(e.CustomizePlayerAsync(new(3, "Moss", 0x2384, 0)));
        await Host(e.AssignCabinAsync(new(3, "Cabin", new(1, 1), 0)), ErrorCode.StaleEntity);
        await Host(e.AssignCabinAsync(new(3, "Cabin", new(1, 1), 1)));
        var a = await JoinFarm(e, 3);
        var w = await Snapshot(e);
        Require(w.Players[2] is { Name: "Moss", ColorRgb: 0x2384, ProfileVersion: 2 }
            && (await Actor(e, a)).Position == new Position(1, 1) && Backpack(w, 3).Slots.All(s => s == null),
            "new role and offline bed reassignment");
        var facts = (await e.EventsAsync()).Select(x => x.Payload).ToArray();
        Require(facts is [WorldCreated, PlayerCreated, PlayerCustomizationChanged, CabinAssigned { ResumeMoved: true }, ..], "ordered facts");
        Invalid(w with { RetiredPlayers = w.RetiredPlayers.Add(3) });
        InitialWorld.Validate(w);
    }

    public static Task Retirement() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 35 });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Host(e.SetWalletModeAsync(new(WalletMode.Separate, 0)));
            await Credit(e, 100);
            await Credit(e, 4, 1, CurrencyKind.Voucher);
            await Grant(e, 2, "boots");
            await Apply(e, new EquipItem(a, 2, EquipmentSlot.Boots, 1));
            await Travel(e, a, "Town");
            await Apply(e, new BuyItem(a, "turnip-seed", 2, 2, 2, 1, 1, 0, 3));
            await Travel(e, a, "Cabin");
            await Apply(e, new DropItems(a, 0, 1, 3));
            var drop = (await Snapshot(e)).Entities!.Drops.Single();
            await Apply(e, new SetDropClaim(a, drop.Id, 0, true));
            await Apply(e, new OpenChest(a, "starter"));
            var before = await Snapshot(e);
            var boots = before.Players[0].Equipment[EquipmentSlot.Boots];
            await Host(e.DeletePlayerAsync(new(1, 2, before.Revision)));
            var view = await e.InspectAsync();
            var w = view.World;
            Require(view.OnlinePlayers.IsEmpty && view.ChestAccess.IsEmpty && view.ResourceLocks.IsEmpty
                && w.Players.Single().Id == 2 && w.RetiredPlayers.Contains(1) && w.Entities!.Drops.Single().Claim == null
                && w.Entities.Inventories.All(i => i.Id != "player:1") && Backpack(w, 2).Slots.Contains(boots)
                && Backpack(w, 2).Slots[0]?.Quantity == 19 && w.Wallet.Balance(2) == 80
                && w.Wallet.Balance(2, CurrencyKind.Voucher) == 4, "references released, inventory preserved");
            var events = (await e.EventsAsync()).Where(x => x.Payload is PlayerLeft or PlayerDeleted).Select(x => x.Payload);
            Require(events.ToArray() is [PlayerLeft, PlayerDeleted], "leave before removal");
            await e.SaveAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var saved = await Snapshot(restored);
        await Host(restored.CreatePlayerAsync(new(1, "Other", "Cabin", new(2, 2), saved.Revision)), ErrorCode.RoleUnavailable);
        await JoinFarm(restored, 2);
        await Morning(restored);
        InitialWorld.Validate(await Snapshot(restored));
    });

    public static async Task Blockers()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        await Travel(e, a, "Farm");
        await Apply(e, new DepositShippingItem(a, 0, 1, 0, 0, 1, 1));
        await Host(e.DeletePlayerAsync(new(1, 2, (await Snapshot(e)).Revision)), ErrorCode.ResourceBusy);
        await Morning(e);
        await Grant(e, 2, "hat");
        await Host(e.ResizeInventoryAsync(new(2, 5, 0)));
        await Grant(e, 2, "boots", id: 2);
        await Grant(e, 3, "ring", id: 2);
        var before = await Snapshot(e);
        await Host(e.DeletePlayerAsync(new(1, 2, before.Revision)), ErrorCode.InventoryFull);
        Require((await Actor(e, a)).PlayerId == 1 && (await Snapshot(e)).Revision == before.Revision, "rollback before leave");
        await Host(e.ResizeInventoryAsync(new(2, 6, 3)));
        await Host(e.DeletePlayerAsync(new(1, 2, (await Snapshot(e)).Revision)));
        InitialWorld.Validate(await Snapshot(e));
    }
}
