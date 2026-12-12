using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class CraftingProtocolTests
{
    private static readonly NetVersion Initial = new(0, 1);

    private static byte[] Request(uint sequence, uint ack, string name, int total,
        NetVersion? creation = null, int? wood = null, ItemStack? cursor = null)
    {
        var clock = new NetVersion(sequence, ack);
        return LobbyProtocol.Frame(0, w =>
        {
            w.Write(1L);
            w.Root(clock, f =>
            {
                f.Fields(NetSchema.Farmer, !wood.HasValue ? [88] : cursor == null ? [39, 88] : [39, 42, 88]);
                if (wood.HasValue)
                {
                    var layout = BackpackProtocolTests.Layout(1, clock, new() { [0] = new("wood", wood.Value) },
                        cursor != null, cursor);
                    var r = NetReader.Frame(layout, 0, 1, out _);
                    r.Int64();
                    r.Root(NetSchema.Farmer, out _);
                    f.Write(r.Take(r.Left));
                }
                f.Edit(NetEdit.Update, creation ?? Initial, key => key.Write(name), v => v.Write(total));
            });
        }, 1);
    }

    public static async Task Run()
    {
        var packet = Request(10, 1, "Wood Fence", 2, wood: 6, cursor: new("fence", 2));
        var read = FarmerDelta.ReadFrame(packet, 1, 1);
        Check(read is { Craft: { Edit: NetEdit.Update, Name: "Wood Fence", Total: 2 },
            Items.Cursor: { Id: "fence", Quantity: 2 } } && FarmerDelta.ReadFrame(packet, 2, 1) == null &&
            FarmerDelta.ReadFrame(packet, 1, 0) == null, "recipe or actor");
        for (int n = 0; n < packet.Length; n++)
            Check(FarmerDelta.ReadFrame(packet.AsSpan(0, n), 1, 1) == null, "truncated recipe frame");
        Console.WriteLine("PASS crafting dictionary delta with cursor, predicted material loss and truncation checks");

        var world = LobbySnapshot.NewFarm();
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        var actor = (await engine.InspectAsync()).OnlinePlayers.Single();
        async Task<PrivatePlayerState> State() => (await engine.GetPrivatePlayerStateAsync(actor.SessionId, 1))!;
        async Task Reply(byte[] request)
        {
            lan.Send(1, request);
            var answer = await lan.Expect(1, 0, -2);
            Check(answer.AsSpan().IndexOf("Wood Fence"u8) > 0, "missing authoritative count");
        }

        var before = await State();
        Check((await engine.ExecuteAsync(new CraftItem(actor.SessionId, "wood-fence", 1, before.Backpack.Version)
            { VisibleSlots = 1 })).Error == ErrorCode.InventoryFull && (await State()).Backpack == before.Backpack,
            "hidden space used");
        await Reply(packet);
        var after = await State();
        Check(after.Backpack.Slots[0]?.Quantity == 6 && after.Backpack.Slots[9] == new ItemStack("fence", 2) &&
            after.Crafted["fence"].Count == 2 && after.Backpack.Version == before.Backpack.Version + 1, "craft transaction");
        lan.Send(1, packet);
        await Reply(Request(11, 2, "Wood Fence", 2));
        await Reply(Request(12, 3, "Wood Fence", 1));
        await Reply(Request(13, 4, "Wood Fence", 3, new(1, 1)));
        await Reply(Request(14, 5, "Wood Fence", 3, wood: 5, cursor: new("fence", 1)));
        await Reply(Request(15, 6, "Wood Fence", 3, wood: 4, cursor: new("chest", 1)));
        await Reply(Request(16, 7, "Wood Fence", 3, wood: 4, cursor: new("fence", 10)));
        await Reply(Request(17, 8, "Chest", 1));
        await Reply(Request(18, 9, "Unknown", 1));
        await Reply(Request(19, 10, "Wood Fence", int.MaxValue));
        await Reply(Request(20, 11, "Wood Fence", int.MinValue));
        await Reply(Request(21, 1, "Wood Fence", 3));
        Check((await State()).Backpack == after.Backpack && (await engine.InspectAsync()).World.ItemFlows!.Count == 2,
            "untrusted count or forged cursor mutated inventory");
        Console.WriteLine("PASS replay, stale book or bag, unknown recipes, impossible results and hidden slots leave stock unchanged");

        await Reply(Request(22, 13, "Wood Fence", 5));
        var final = (await engine.InspectAsync()).World;
        Check((await State()).Crafted["fence"].Count == 5 && (await State()).Backpack.Slots[0] == null &&
            final.ItemFlows!.Count == 4 && final.Entities!.Drops.IsEmpty, "second batch or staged item loss");
        InitialWorld.Validate(final);
        await lan.Drop(1);
        await using var restarted = await ServerEngine.CreateAsync(new Store(), initialWorld: final);
        await using var next = new LanFixture(restarted);
        await next.Join(1);
        var rejoined = (await restarted.InspectAsync()).OnlinePlayers.Single();
        var restored = (await restarted.GetPrivatePlayerStateAsync(rejoined.SessionId, 1))!;
        Check(restored.Crafted["fence"].Count == 5 && restored.KnownRecipes.Contains("wood-fence"),
            "restored recipe counters");
        Console.WriteLine("PASS private recipe totals, validated item ledger and recovery after rejoining");

        await using var legacy = await ServerEngine.CreateAsync(new Store(), initialWorld: InitialWorld.Create());
        await using var old = new LanFixture(legacy);
        await old.Join(1);
        old.Send(1, packet);
        var update = await old.Expect(1, 0);
        Check(update.AsSpan().IndexOf("Wood Fence"u8) < 0 && (await legacy.InspectAsync()).World.ItemFlows!.Count == 0,
            "legacy character gained an unlearned recipe");
        Console.WriteLine("PASS no implicit learning or crafting on existing worlds without mapped recipes");
    }
}
