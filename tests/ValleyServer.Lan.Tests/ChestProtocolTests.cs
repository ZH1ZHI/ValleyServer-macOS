using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class ChestProtocolTests
{
    private static readonly Position Tile = new(60, 18);
    private static readonly NetVersion Placed = new(0, 10);
    private static readonly NetVersion Observed = new(1, 0);

    private static byte[] Place()
    {
        byte[] bytes = LobbyProtocol.ChestUpdate(new("Farm", Tile, null), NetEdit.Add, Placed, Placed);
        BitConverter.GetBytes(1L).CopyTo(bytes, 1);
        return bytes;
    }

    private static byte[] Update(long sender, NetVersion clock, int index, Action<BinaryWriter> write,
        NetVersion? creation = null) =>
        LobbyProtocol.Frame(6, w =>
        {
            w.Write(false); w.Write("Farm");
            w.Root(clock, root =>
            {
                root.Fields(NetSchema.Farm, 16);
                root.Edit(NetEdit.Update, creation ?? (sender == 1 ? Placed : Observed),
                    k => { k.Write(60f); k.Write(18f); }, value =>
                    {
                        value.Write(false);
                        value.Block(b => { b.Fields(62, index); write(b); });
                    });
            });
        }, sender);

    private static byte[] Open(long sender, long owner, NetVersion clock) =>
        Update(sender, clock, 52, w =>
        {
            w.Fields(2, 1);
            w.Write((byte)1); w.Write(0u); w.Write(owner);
        });

    private static byte[] Contents(long sender, NetVersion version, int wood, NetVersion? creation = null) =>
        Update(sender, version, 44, w =>
        {
            w.Write(false);
            w.Block(content =>
            {
                content.Fields(1, 0);
                content.Write(wood > 0 ? 1 : 0);
                content.Write(false);
                content.Block(items =>
                {
                    items.Fields(40, 0);
                    items.Write(true);
                    items.Block(refItem =>
                    {
                        if (wood > 0) LobbyProtocol.WriteItem(refItem, new("wood", wood), version);
                        else { version.Write(refItem); refItem.Write(""); }
                    });
                });
            });
        }, creation);

    private static byte[] Hit() => Convert.FromHexString(
        "200100000000000000260000000000044661726D3C000000120000000000724500009244200F00005004000002000000000100");

    private static int Wood(InventoryState i) => i.Slots.Sum(s => s?.DefinitionId == "wood" ? s.Quantity : 0);
    private static InventoryState Inventory(WorldSnapshot world, string id) => world.Entities!.Inventories.Single(i => i.Id == id);

    public static async Task Run()
    {
        var place = Place();
        var request = Open(1, 1, new(0, 15));
        Check(ChestDelta.Read(place, 1) is { Action: ChestAction.Place } &&
            ChestDelta.Read(request, 1) is { Action: ChestAction.Open } &&
            ChestDelta.Read(Open(1, 2, new(0, 16)), 1) == null, "chest identity");
        var corrupt = Place();
        corrupt[^21] ^= 1;
        Check(ChestDelta.Read(corrupt, 1) == null, "noncanonical container");
        for (int n = 0; n < request.Length; n++)
            Check(ChestDelta.Read(request.AsSpan(0, n), 1) == null, "truncated chest request");
        var hit = Hit();
        Check(ChestHit.Read(hit, 1)?.Tile == Tile && ChestHit.Read(hit, 2) == null, "hit identity or position");
        hit[13] = 2;
        Check(ChestHit.Read(hit, 1) == null, "accepted client delete notification");
        Console.WriteLine("PASS canonical new chest, actor-bound mutex and chest tool messages");

        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: LobbySnapshot.NewFarm());
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, place);
        lan.Send(1, place);
        await lan.Expect(1, 0);
        var add = await lan.Expect(2, 6);
        Check(add.AsSpan().IndexOf("StardewValley.Objects.Chest"u8) > 0, "missing chest");
        var view = await engine.InspectAsync();
        var owner = view.OnlinePlayers.Single(p => p.PlayerId == 1);
        var other = view.OnlinePlayers.Single(p => p.PlayerId == 2);
        var chest = view.World.Entities!.Chests.Single(c => c.LocationId == "Farm");
        Check(Inventory(view.World, InventoryModel.BackpackId(1)).Slots[4]?.Quantity == 1, "duplicate placement");
        lan.Send(1, request);
        var granted = await lan.Expect(1, 6);
        var locked = await lan.Expect(2, 6);
        Check(granted.AsSpan().IndexOf("StardewValley.Inventories.Inventory"u8) >= 0 &&
            locked.AsSpan().IndexOf("StardewValley.Inventories.Inventory"u8) < 0, "lease privacy");
        lan.Send(2, Open(2, 2, new(2, 20)));
        await lan.Expect(2, 6);
        Check(await engine.GetOpenChestAsync(owner.SessionId) != null &&
            await engine.GetOpenChestAsync(other.SessionId) == null, "mutex conflict");
        lan.Send(1, Hit());
        var blocked = await lan.Expect(1, 0, LobbyProtocol.HostId);
        Check((await engine.InspectAsync()).World.Entities!.Chests.Contains(chest), "removed open chest");

        // Deliver only the two-slot backpack prediction, then wait for a
        // correction before the real chest delta. Neither inventory may change.
        var farmer = NetReader.Frame(blocked, 0, LobbyProtocol.HostId, out _);
        Check(farmer.Int64() == 1, "private correction sent to wrong owner");
        farmer.Root(NetSchema.Farmer, out var previous);
        var prediction = BackpackProtocolTests.Layout(1, new(10, previous.Client),
            new() { [0] = new("wood", 6), [1] = new("stone", 2) });
        lan.Send(1, prediction);
        var correction = await lan.Expect(1, 0, LobbyProtocol.HostId);
        var reader = NetReader.Frame(correction, 0, LobbyProtocol.HostId, out _);
        Check(reader.Int64() == 1 && reader.Root(NetSchema.Farmer, out var version).Has(39) &&
            version == new NetVersion(10, previous.Client + 1), "missing correction for unpaired deposit");
        var restored = (await engine.InspectAsync()).World;
        foreach (var id in new[] { InventoryModel.BackpackId(1), chest.InventoryId })
            Check(Inventory(restored, id) == Inventory(view.World, id), "unpaired deposit changed stored items");
        Console.WriteLine("PASS unpaired bulk deposit restores the owner's bag without changing either inventory");

        var stock = Contents(1, new(1, 25), 10);
        lan.Send(1, stock);
        lan.Send(1, stock);
        var privateItems = await lan.Expect(1, 6);
        await lan.Expect(1, 0);
        Check(privateItems.AsSpan().IndexOf("Wood"u8) != -1, "missing deposit reply");
        var world = (await engine.InspectAsync()).World;
        Check(Wood(Inventory(world, chest.InventoryId)) == 10 && Wood(Inventory(world, InventoryModel.BackpackId(1))) == 0,
            "deposit lost or duplicated");
        Console.WriteLine("PASS two UDP viewers, one lease, private stock, blocked removal and duplicate deposit");

        var originalLease = (await engine.GetOpenChestAsync(owner.SessionId))!.LeaseId;
        async Task<uint> Reload()
        {
            Check((await engine.ExecuteAsync(new RequestResync(owner.SessionId, 0))).Kind == ResultKind.Applied,
                "chest resync");
            var baseline = await lan.Expect(1, 3, 0);
            var personal = await lan.Expect(1, 6, -2);
            await lan.Expect(1, 12, -2);
            await lan.Expect(1, 13, -2);
            await lan.Expect(1, 0, -2);
            await lan.Expect(1, 0, 2);
            uint sent = BitConverter.ToUInt32(personal, 20);
            Check(BitConverter.ToUInt32(baseline, 16) + 1 == sent && personal.AsSpan().IndexOf("Wood"u8) > 0 &&
                (await engine.GetOpenChestAsync(owner.SessionId))?.LeaseId == originalLease &&
                await engine.GetOpenChestAsync(other.SessionId) == null, "lost private inventory or lease");
            return sent;
        }
        uint older = await Reload();
        uint current = await Reload();
        Check(older < current, "replacement reused a clock");
        lan.Send(1, Contents(1, new(older, 300), 0, new NetVersion()));
        lan.Send(1, LobbyProtocol.Frame(10, w => { w.Write(0L); w.Write((short)0); w.Write("resync"); }, 1));
        await lan.Expect(2, 10, 1);
        Check(Wood(Inventory((await engine.InspectAsync()).World, chest.InventoryId)) == 10,
            "old generation spent contents");
        lan.Send(1, Contents(1, new(current, 1), 9, new NetVersion()));
        var partial = await lan.Expect(1, 6, -2);
        await lan.Expect(1, 0, -2);
        world = (await engine.InspectAsync()).World;
        Check(Wood(Inventory(world, chest.InventoryId)) == 9 && Wood(Inventory(world, InventoryModel.BackpackId(1))) == 1,
            "new root could not use an existing lease");
        lan.Send(1, Contents(1, new(BitConverter.ToUInt32(partial, 20), 2), 10, new NetVersion()));
        await lan.Expect(1, 6, -2);
        await lan.Expect(1, 0, -2);
        Check(Wood(Inventory((await engine.InspectAsync()).World, chest.InventoryId)) == 10, "private restock");
        Console.WriteLine("PASS open chest survives two map replacements, rejects delayed withdrawals and stays private");

        await lan.Drop(1);
        var released = await lan.Expect(2, 6, skipOthers: true);
        Check(released.AsSpan().IndexOf("Wood"u8) < 0 && await engine.GetOpenChestAsync(owner.SessionId) == null,
            "private inventory leaked on disconnect");
        uint ack = BitConverter.ToUInt32(released, 20);
        lan.Send(2, Open(2, 2, new(ack, 30)));
        var opened = await lan.Expect(2, 6);
        Check(opened.AsSpan().IndexOf("Wood"u8) > 0, "new holder missed chest stock");
        ack = BitConverter.ToUInt32(opened, 20);
        lan.Send(2, Contents(2, new(ack, 35), 50));
        var denied = await lan.Expect(2, 6);
        await lan.Expect(2, 0);
        Check(Wood(Inventory((await engine.InspectAsync()).World, chest.InventoryId)) == 10, "forged deposit");
        lan.Send(2, Contents(2, new(BitConverter.ToUInt32(denied, 20), 40), 0));
        await lan.Expect(2, 6);
        await lan.Expect(2, 0);
        world = (await engine.InspectAsync()).World;
        Check(Wood(Inventory(world, chest.InventoryId)) == 0 && Wood(Inventory(world, InventoryModel.BackpackId(2))) == 20,
            "withdrawal did not conserve wood");
        InitialWorld.Validate(world);
        Console.WriteLine("PASS disconnect releases lease, next holder sees contents, invalid grant rejected and withdrawal conserved");
    }
}
