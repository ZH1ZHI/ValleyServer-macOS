using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class RanchInputTests
{
    private static byte[] Edit(Guid building, NetVersion tick, Action<BinaryWriter> fields,
        NetVersion creation = default, long sender = 1) => LobbyProtocol.Frame(6, w =>
    {
        w.Write(false);
        w.Write("Farm");
        w.Root(tick, root =>
        {
            root.Fields(NetSchema.Farm, 39);
            root.Edit(NetEdit.Update, creation, k => k.Write(building.ToByteArray()), entry =>
            {
                entry.Write(false);
                entry.Block(fields);
            });
        });
    }, sender);

    private static byte[] Door(Guid home, NetVersion tick, bool open, int bit = 16,
        NetVersion creation = default, float? animation = null) => Edit(home, tick, b =>
    {
        b.Fields(NetSchema.Building, animation.HasValue ? [bit, 21] : [bit]);
        b.Write(open);
        if (animation.HasValue) b.Write(animation.Value);
    }, creation);

    private static byte[] Pet(Guid home, long animal, long player, NetVersion clock, bool petted = true,
        int friendship = 15, int mood = 160, NetVersion member = default) => Edit(home, clock, house =>
    {
        house.Fields(NetSchema.Building, 1);
        house.Write(false);
        house.Block(room =>
        {
            room.Fields(NetSchema.AnimalHouse, 40);
            room.Edit(NetEdit.Update, member, key => key.Write(animal), entry =>
            {
                entry.Write(false);
                entry.Block(body =>
                {
                    body.Fields(NetSchema.FarmAnimal, 22, 27, 29);
                    body.Write(friendship);
                    body.Write(mood);
                    body.Write(petted);
                });
            });
        });
    }, sender: player);

    private static void TroughShape(Guid home)
    {
        var tick = new NetVersion(1, 15);
        var position = new Position(6, 3);
        byte[] Place(ItemStack? item = null, bool flip = false, int row = 3, bool extra = false,
            NetVersion? created = null) => Edit(home, tick, house =>
        {
            house.Fields(NetSchema.Building, 1);
            house.Write(false);
            house.Block(room =>
            {
                room.Fields(NetSchema.AnimalHouse, 16);
                room.Edit(NetEdit.Add, created ?? tick, k => { k.Write(6f); k.Write((float)row); },
                    w => LobbyProtocol.WriteRanchItem(w, item ?? RanchItem.Hay, position, flip));
                if (extra) room.Write(0);
            });
        });
        var expected = new RanchItemDelta(new(tick, home, default), position, tick, NetEdit.Add);
        var first = Place();
        Check(RanchItemDelta.Read(first, 1) == expected && RanchItemDelta.Read(Place(flip: true), 1) == expected,
            "hay and mirrored hay");
        for (int i = 0; i < first.Length; i++)
            Check(RanchItemDelta.Read(first.AsSpan(0, i), 1) == null, "truncated hay");
        Check(RanchItemDelta.Read(Place(new("cc-178", 2)), 1) == null &&
            RanchItemDelta.Read(Place(new("cc-178", 1, ItemQuality.Silver)), 1) == null &&
            RanchItemDelta.Read(Place(new("cc-176", 1)), 1) == null &&
            RanchItemDelta.Read(Place(created: new(1, 16)), 1) == null &&
            RanchItemDelta.Read(Place(row: 4), 1) == null && RanchItemDelta.Read(Place(extra: true), 1) == null,
            "forged portion, wrong tile, future creation or extra data");
        Console.WriteLine("PASS native trough variants, exact quantity, tile, version and shape");
    }

    private static async Task SharedPet(BuildingState coop)
    {
        var initial = HerdTests.Setup(coop);
        var hen = new AnimalState(Guid.NewGuid(), AnimalKind.WhiteChicken, coop.Id, 3, 3, 1)
            { OwnerId = 1, Stall = 0 };
        var home = coop.Id;
        long key = Ranch.NetworkId(hen.Id);
        var clock = new NetVersion(1, 1);
        var first = Pet(home, key, 1, clock, friendship: 1000, mood: 255);
        Check(RanchPetDelta.Read(first, 1) == new RanchPetDelta(new(clock, home, default), key, default) &&
            RanchPetDelta.Read(Pet(home, key, 1, clock, false), 1) == null &&
            RanchPetDelta.Read(Pet(home, key, 1, clock, mood: 256), 1) == null &&
            RanchPetDelta.Read(Pet(home, key, 1, clock, member: new(0, 1)), 1) == null &&
            RanchDoorDelta.Read(first, 1) == null, "pet shape and animal identity");
        for (int i = 0; i < first.Length; i++)
            Check(RanchPetDelta.Read(first.AsSpan(0, i), 1) == null, "truncated pet");
        await using var e = await LobbySnapshot.OpenAsync(new Store(), initial with
            { Entities = initial.Entities! with { Animals = [hen] } });
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        await lan.Join(2);
        foreach (long player in new[] { 1L, 2L })
            await RetailTests.Enter(lan, player, "Farm", 61, 43);
        lan.Send(1, first);
        await RetailTests.Order(lan, 1, "!ranch");
        Check((await e.InspectAsync()).World.Entities!.Animals.Single() == hen, "pet from outside");
        foreach (long player in new[] { 1L, 2L })
        {
            lan.Send(player, WorldProtocolTests.Warp(player, coop.RoomId!, 3, 8, 33));
            await Until(async () => (await e.InspectAsync()).OnlinePlayers.Any(p =>
                p.PlayerId == player && p.LocationId == coop.RoomId));
        }
        lan.Send(1, Pet(home, key, 1, new(2, 2), friendship: 1000, mood: 255));
        lan.Send(2, Pet(home, key, 2, clock));
        lan.Send(2, Pet(home, key, 2, clock));
        foreach (long player in new[] { 1L, 2L }) await RetailTests.Order(lan, player, "!animals");
        var saved = (await e.InspectAsync()).World;
        Check(saved.Entities!.Animals.Single() == hen with { Version = 2, Petted = true, Friendship = 5 } &&
            saved.Players.Sum(p => p.Skills[SkillKind.Farming].Experience) == 5, "duplicate friendship or XP");
        InitialWorld.Validate(saved);
        Console.WriteLine("PASS two native pet requests, replay and one daily friendship and experience reward");
    }

    public static async Task Run()
    {
        var coop = new BuildingState(Guid.NewGuid(), BuildingKind.Coop, new(60, 40), 1, 1, null);
        TroughShape(coop.Id);
        await SharedPet(coop);
        var home = coop.Id;
        var first = Door(home, new(0, 1), true);
        Check(RanchDoorDelta.Read(first, 1) == new RanchDoorDelta(new(new(0, 1), home, default), true), "door edit");
        for (int i = 0; i < first.Length; i++)
            Check(RanchDoorDelta.Read(first.AsSpan(0, i), 1) == null, "short door edit");
        Check(RanchDoorDelta.Read(first, 2) == null &&
            RanchDoorDelta.Read(Door(home, new(0, 1), true, bit: 14), 1) == null &&
            RanchDoorDelta.Read(Door(home, new(0, 1), true, creation: new(1, 0)), 1) == null &&
            RanchDoorDelta.Read(Door(home, new(0, 1), true, animation: float.NaN), 1) == null &&
            RanchDoorDelta.Read(Door(home, new(0, 1), true, animation: 1.1f), 1) == null &&
            RanchDoorDelta.Read(Door(home, new(0, 1), true, animation: 0.3f), 1) != null, "unrelated or invalid field");
        await using var e = await LobbySnapshot.OpenAsync(new Store(), HerdTests.Setup(coop));
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        // The initial spawn is far away. Undo the local prediction, including its animation.
        lan.Send(1, first);
        var undo = RanchDoorDelta.Read(await lan.Expect(1, 6, LobbyProtocol.HostId, true), LobbyProtocol.HostId);
        Check(undo is { Open: false, Target.Clock.Host: 1 }, "out-of-reach door correction");
        await RetailTests.Enter(lan, 1, "Farm", 61, 43);
        // A new farm root has its own baseline. A stale click must not change the house.
        lan.Send(1, Door(home, new(0, 2), true));
        await RetailTests.Order(lan, 1, "!ranch");
        Check((await e.InspectAsync()).World.Entities!.Buildings.Single() == coop, "stale farm root");
        var valid = Door(home, new(2, 1), true);
        lan.Send(1, valid);
        var changed = RanchDoorDelta.Read(await lan.Expect(1, 6, LobbyProtocol.HostId, true), LobbyProtocol.HostId);
        Check(changed is { Open: true, Target.Clock.Host: 3 }, "opening the door");
        lan.Send(1, Door(home, new(3, 1), false)); // replay
        lan.Send(1, Door(home, new(2, 2), false)); // unseen state
        var stale = RanchDoorDelta.Read(await lan.Expect(1, 6, LobbyProtocol.HostId, true), LobbyProtocol.HostId);
        Check(stale is { Open: true } && (await e.InspectAsync()).World.Entities!.Buildings.Single()
            is { AnimalDoorOpen: true, Version: 2 }, "replayed door closed the coop");
        Console.WriteLine("PASS native animal door, prediction correction, old farm, stale clicks and replay");
    }
}
