using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class ShippingTests
{
    private static byte[] Edit(long id, uint tick, uint ack, int index, ItemStack? stack, int? length = null,
        bool personal = false, int? remainder = null) =>
        LobbyProtocol.Frame(personal ? (byte)0 : (byte)6, w =>
        {
            if (personal) w.Write(id);
            else { w.Write(false); w.Write("Farm"); }
            var clock = personal ? new NetVersion(tick, ack) : new NetVersion(ack, tick);
            w.Root(clock, f =>
            {
                if (personal) f.Fields(NetSchema.Farmer, remainder.HasValue ? [39, 114] : [114]);
                else f.Fields(51, 44);
                if (remainder is int after)
                {
                    f.Write(false);
                    f.Block(bag =>
                    {
                        bag.Fields(1, 0);
                        bag.Write(12);
                        bag.Write(false);
                        bag.Block(items =>
                        {
                            items.Fields(20, 0);
                            items.Write(false);
                            items.Block(q => { q.Fields(42, 6); q.Write(after); });
                        });
                    });
                }
                f.Write(false);
                f.Block(list =>
                {
                    list.Fields(1, 0);
                    list.Write(length ?? (stack == null ? index : index + 1));
                    list.Write(false);
                    list.Block(items =>
                    {
                        items.Fields(40, index); items.Write(true);
                        items.Block(item =>
                        {
                            if (stack == null) { clock.Write(item); item.Write(""); }
                            else LobbyProtocol.WriteItem(item, stack, clock);
                        });
                    });
                });
            });
        }, id);

    private static uint Bin(byte[] packet, int size)
    {
        var r = NetReader.Frame(packet, 6, -2, out _);
        Check(!r.Boolean() && r.String(8) == "Farm", "bin header");
        var bits = r.Root(51, out var clock);
        Check(bits.Has(44) && bits.Only(44) && r.Boolean(), "expected bin replacement");
        var list = r.Block();
        Check(r.End && list.Version() == clock && list.String(64) == "StardewValley.Inventories.Inventory" &&
            list.Int32() == size && list.Valid, "bin length");
        return clock.Host;
    }

    private static int Wood(WorldSnapshot world, long id) =>
        world.Entities!.Inventories.Single(b => b.Id == InventoryModel.BackpackId(id)).Slots[0]?.Quantity ?? 0;

    private static WorldSnapshot AtBin()
    {
        var world = LobbySnapshot.NewFarm();
        return world with { Players = world.Players.Select(p => p with
            { ResumePosition = new(p.Id == 1 ? 63 : 66, 17) }).ToImmutableArray() };
    }

    public static async Task Run()
    {
        var wood = new ItemStack("wood", 3);
        var add = Edit(1, 5, 0, 0, wood);
        Check(ShippingDelta.Read(add, 1) is { Deposit: { Id: "wood", Quantity: 3 }, Index: 0 } &&
            ShippingDelta.Read(Edit(1, 12, 5, 0, null), 1) is { Deposit: null, Index: 0 }, "deposit/undo");
        for (int i = 0; i < add.Length; i++) Check(ShippingDelta.Read(add.AsSpan(0, i), 1) == null, "short input");
        Check(ShippingDelta.Read(add, 2) == null && ShippingDelta.Read(Edit(1, 2, 0, 2, wood, 2), 1) == null &&
            ShippingDelta.Read(Edit(1, 3, 0, 0, null, 1), 1) == null &&
            ShippingDelta.Read(Edit(1, 4, 0, 36, wood), 1) == null, "wrong owner or non-tail edit");
        Console.WriteLine("PASS shared shipping field, tail-only edits, slot limit and truncation");
        var world = AtBin();
        foreach (var pos in new[] { new Position(64, 18), new Position(65, 18) })
        {
            try
            {
                InitialWorld.Validate(world with { Entities = world.Entities! with { Soil = [new("Farm", pos, 1, false, 0)] } });
                throw new Exception("planted in the shipping bin");
            }
            catch (InvalidDataException) { }
        }
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, BackpackProtocolTests.Layout(1, new(8, 1), new() { [0] = new("wood", 7) }));
        lan.Send(1, add);
        lan.Send(1, add);
        Check(Bin(await lan.Expect(1, 6), 1) == 1, "origin ack");
        await lan.Expect(1, 0, -2);
        Check(Bin(await lan.Expect(2, 6), 1) == 1, "other view");
        var after = (await engine.InspectAsync()).World;
        Check(after.Shipping.Pending is [{ PlayerId: 1, Value: 6 }] && Wood(after, 1) == 7 &&
            after.Wallet.Version == 0 && after.Entities!.Drops.IsEmpty, "deferred shipping and bag conservation");
        lan.Send(2, Edit(2, 11, 1, 0, null));
        Check(Bin(await lan.Expect(2, 6), 1) == 2, "foreign undo");
        await lan.Expect(2, 0, -2);
        lan.Send(1, Edit(1, 15, 0, 0, null));
        Check(Bin(await lan.Expect(1, 6), 1) == 2, "stale undo");
        await lan.Expect(1, 0, -2);
        lan.Send(1, Edit(1, 19, 2, 0, null));
        Check(Bin(await lan.Expect(1, 6), 0) == 3, "undo");
        PlayerProtocolTests.CheckBag(await lan.Expect(1, 0, -2), 1, 40);
        Check(Bin(await lan.Expect(2, 6), 0) == 3, "undo propagation");
        var reversed = (await engine.InspectAsync()).World;
        Check(reversed.Shipping.Pending.IsEmpty && Wood(reversed, 1) == 10 &&
            reversed.ItemFlows!.Last().ClosedOperationId == after.Shipping.Pending[0].Id, "refund mismatch");
        Console.WriteLine("PASS two-tile footprint, paired bag edits, replay, stale and foreign undo, stock and linked refund");

        lan.Send(1, Edit(1, 22, 3, 0, new("wood", 11)));
        Check(Bin(await lan.Expect(1, 6), 0) == 4, "forged quantity");
        await lan.Expect(1, 0, -2);
        lan.Send(1, Edit(1, 23, 4, 0, new("wood", 1, ItemQuality.Iridium)));
        Check(Bin(await lan.Expect(1, 6), 0) == 5, "forged quality");
        await lan.Expect(1, 0, -2);
        lan.Send(1, Edit(1, 24, 5, 0, wood));
        lan.Send(2, Edit(2, 20, 3, 0, wood));
        foreach (long id in new long[] { 1, 2 })
        {
            Bin(await lan.Expect(id, 6), 1);
            await lan.Expect(id, 0, -2, true);
        }
        var race = (await engine.InspectAsync()).World;
        Check(race.Shipping.Pending.Length == 1 && Wood(race, 1) + Wood(race, 2) == 17 &&
            race.Shipping.Version == 3, "simultaneous append");
        InitialWorld.Validate(race);
        Console.WriteLine("PASS forged stack and quality rejected, concurrent append consumes exactly one real stack");
        await Settlement();
        await Personal();
    }

    private static uint PersonalBin(byte[] packet, long player, int size)
    {
        var r = NetReader.Frame(packet, 0, -2, out _);
        Check(r.Int64() == player, "wrong owner");
        var fields = r.Root(NetSchema.Farmer, out var clock);
        Check(fields.Has(114) && fields.Has(39), "expected personal inventory and shipping");
        var inventory = "StardewValley.Inventories.Inventory"u8;
        int pos = packet.AsSpan().LastIndexOf(inventory);
        Check(pos > packet.AsSpan().IndexOf(inventory) && BitConverter.ToInt32(packet, pos + inventory.Length) == size,
            "personal bin length");
        return clock.Client;
    }

    private static async Task Personal()
    {
        var wood = new ItemStack("wood", 3);
        var first = Edit(1, 9, 1, 0, wood, personal: true, remainder: 7);
        Check(FarmerDelta.ReadFrame(first, 1, 1) is { PersonalBinChanged: true, Shipment.Index: 0,
            Shipment.Deposit: { Id: "wood", Quantity: 3 }, Items.Counts.Count: 1 } &&
            FarmerDelta.ReadFrame(first, 2, 1) == null, "combined personal bin");
        for (int n = 0; n < first.Length; n++)
            Check(FarmerDelta.ReadFrame(first.AsSpan(0, n), 1, 1) == null, "short combined bin");
        var world = AtBin();
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        Check((await engine.SetWalletModeAsync(new(WalletMode.Separate, 0))).Kind == ResultKind.Applied, "wallet setup");
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, first);
        lan.Send(1, first);
        lan.Send(2, Edit(2, 7, 1, 0, new("stone", 4), personal: true));
        foreach (long id in new long[] { 1, 2 })
            Check(PersonalBin(await lan.Expect(id, 0, -2), id, 1) == 2, "first response");
        var both = await engine.InspectAsync();
        Check(both.World.Shipping.Pending.Length == 2 && both.World.Shipping.PendingRevenue == 18,
            "independent appends");
        foreach (var actor in both.OnlinePlayers)
        {
            var snapshot = (await engine.GetActiveMapsAsync(actor.SessionId, actor.PlayerId))!;
            var privateState = (await engine.GetPrivatePlayerStateAsync(actor.SessionId, actor.PlayerId))!;
            Check(snapshot.Shipping.Pending.Single().PlayerId == actor.PlayerId &&
                privateState.PersonalShipping!.Pending.Single().PlayerId == actor.PlayerId, "foreign shipment");
            // A forced refresh can coincide with a wallet merge. The owner's old list must vanish.
            var clock = new NetVersion(4, 8);
            var shared = privateState with { PersonalShipping = null, WalletMode = WalletMode.Shared };
            var fields = LobbyProtocol.PlayerChanges(privateState, shared, clock, refresh: true);
            Check(PersonalBin(LobbyProtocol.PrivateUpdate(actor.PlayerId, clock, fields), actor.PlayerId, 0) == clock.Client,
                "forced refresh retained private shipping");
        }
        Console.WriteLine("PASS concurrent personal bins, owner-only projection, combined withdrawal and replay");

        lan.Send(1, Edit(1, 10, 1, 0, null, personal: true));
        Check(PersonalBin(await lan.Expect(1, 0, -2), 1, 1) == 3, "stale personal refund");
        lan.Send(1, Edit(1, 11, 3, 1, wood, personal: true, remainder: 2));
        Check(PersonalBin(await lan.Expect(1, 0, -2), 1, 1) == 4, "inconsistent prediction");
        lan.Send(1, Edit(1, 12, 4, 36, wood, personal: true));
        Check(PersonalBin(await lan.Expect(1, 0, -2), 1, 1) == 5, "oversized prediction");
        lan.Send(1, Edit(1, 1, 0, 0, wood));
        Bin(await lan.Expect(1, 6), 0);
        Check(PersonalBin(await lan.Expect(1, 0, -2), 1, 1) == 6, "shared edit in private mode");
        lan.Send(1, Edit(1, 13, 6, 0, null, personal: true));
        Check(PersonalBin(await lan.Expect(1, 0, -2), 1, 0) == 7, "personal undo");
        var result = (await engine.InspectAsync()).World;
        Check(Wood(result, 1) == 10 && result.Shipping.Pending is [{ PlayerId: 2, Value: 12 }] &&
            result.ItemFlows!.Count == 3, "personal refund lost or duplicated");
        Console.WriteLine("PASS private undo, stale edit, oversized list and wrong wallet correction");

        Check((await engine.SetWalletModeAsync(new(WalletMode.Shared, 1))).Kind == ResultKind.Applied, "merged wallet");
        foreach (long id in new long[] { 1, 2 })
        {
            Bin(await lan.Expect(id, 6), 1);
            var cleared = await lan.Expect(id, 0, -2);
            Check(cleared.AsSpan().IndexOf("StardewValley.Inventories.Inventory"u8) > 0, "private root not cleared");
            await lan.Expect(id, 13, -2);
        }
        lan.Send(2, Edit(2, 13, 1, 36, wood));
        Bin(await lan.Expect(2, 6), 1);
        await lan.Expect(2, 0, -2);
        Check((await engine.InspectAsync()).World.Shipping == result.Shipping, "wrong wallet duplicate");
        Console.WriteLine("PASS live wallet merge, personal bin clearing and out-of-capacity shared prediction recovery");
    }

    private static void Money(byte[] packet, int expected)
    {
        var r = NetReader.Frame(packet, 13, -2, out _);
        var mask = r.Root(NetSchema.Team, out _);
        Check(mask.Has(0) && mask.Only(0) && r.Int32() == expected && r.End, "credit");
    }

    private static async Task Settlement()
    {
        var temp = Directory.CreateTempSubdirectory("lan-shipping-");
        try
        {
            var store = new FileSnapshotStore(temp.FullName);
            await using (var engine = await ServerEngine.CreateAsync(store, initialWorld: AtBin()))
            await using (var lan = new LanFixture(engine))
            {
                await lan.Join(1);
                lan.Send(1, Edit(1, 5, 0, 0, new("stone", 4)));
                Bin(await lan.Expect(1, 6), 1);
                await lan.Expect(1, 0, -2);
                await engine.CheckpointAsync("before restart");
            }
            await using (var engine = await ServerEngine.CreateAsync(store))
            await using (var lan = new LanFixture(engine))
            {
                await lan.Join(1);
                var actor = (await engine.InspectAsync()).OnlinePlayers.Single();
                var maps = await engine.GetActiveMapsAsync(actor.SessionId, 1);
                Check(maps?.Shipping.Pending is [{ UnitPrice: 3, Value: 12 }], "pending not restored");
                Check((await engine.BeginDayTransitionAsync(new(1))).Kind == ResultKind.Applied, "overnight");
                await lan.Expect(1, 29, -2, true);
                Bin(await lan.Expect(1, 6), 0);
                await lan.Expect(1, 30);
                await lan.Expect(1, 14);
                lan.Send(1, LobbyProtocol.Barrier("start", 1));
                await lan.Expect(1, 12);
                await lan.Expect(1, 13);
                await lan.Expect(1, 0);
                await OvernightTests.FinishAlone(lan);
                await lan.Expect(1, 0, -2);
                Money(await lan.Expect(1, 13, -2), 12);
                var settled = (await store.LoadAsync())!;
                Check(settled.Calendar.DayId == 2 && settled.Shipping.Pending.IsEmpty &&
                    settled.LastSettlement?.Economy is { Revenue: 12, Shipments.Length: 1 } &&
                    settled.Wallet.Balance(2) == 12 && settled.Players[0].Activity.Counter(PlayerStat.ItemsShipped).Value == 4,
                    "saved settlement");
                Check((await engine.BeginDayTransitionAsync(new(1))).Kind == ResultKind.Rejected &&
                    (await engine.EventsAsync()).Count(e => e.Payload is ShippingSettled) == 1, "duplicate payout");
                Console.WriteLine("PASS restart with pending goods, bin cleared before day start, exactly one saved payout and wake credit");
            }
        }
        finally { temp.Delete(true); }
    }
}
