using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class CompoundTests
{
    private static byte[] Dig(Guid key, string id = "(O)330", int x = 60, long owner = 1, bool till = true,
        bool full = false, bool remove = false, int tiles = 1, Guid? second = null) => LobbyProtocol.Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(new(0, 500), f =>
        {
            f.Fields(51, till ? [19, 21, 22] : [21, 22]);
            var soil = LocationDeltaTests.Till();
            if (till)
            {
                // Repeat just the known 1.6.15 creation, varying the tile.
                f.Write7BitEncodedInt(tiles);
                for (int i = 0; i < tiles; i++)
                {
                    f.Write(false);
                    f.Write(60f + i);
                    f.Write(soil.AsSpan(47, 71));
                }
                f.Write7BitEncodedInt(0);
            }
            f.Write7BitEncodedInt(second.HasValue ? 2 : 1);
            Prediction(key, x);
            if (second.HasValue) Prediction(second.Value, x + tiles - 1);
            f.Write7BitEncodedInt(0);

            void Prediction(Guid effect, int left)
            {
                f.Write(remove);
                f.Write(effect.ToByteArray());
                new NetVersion(0, 498).Write(f);
                if (remove) return;
                using var stream = new MemoryStream();
                using var writer = new BinaryWriter(stream);
                LobbyProtocol.WriteDrop(writer, new(effect.ToString("N"), "Farm", new(left, 18), new("wood", 1), owner));
                var data = stream.ToArray();
                if (full) { f.Write(data); return; }
                int start = data.AsSpan().IndexOf("StardewValley.Object"u8) - 2;
                f.Write(data.AsSpan(0, start));
                f.Write((short)0); // No item instance accompanies an incidental dig.
                f.Write(false); f.Write(0L); f.Write(owner); f.Write(false);
                f.Write(true); f.Write(id);
            }
            f.Write(soil.AsSpan(119));
        });
    }, 1);

    public static async Task Run()
    {
        var key = Guid.NewGuid();
        var frame = Dig(key);
        Check(LocationDelta.Read(frame, 1)?.Effects is [var prediction] && prediction.Key == key &&
            DropDelta.Read(frame, 1) == null && DropDelta.Read(Dig(key, till: false), 1) == null, "dig isolation");
        var second = Guid.NewGuid();
        Check(LocationDelta.ReadBatch(Dig(key, tiles: 5, second: second), 1) is
            [{ Effects: [var near, var far] }, ..] && near.Key == key && far.Key == second, "charged row predictions");
        Check(LocationDelta.ReadBatch(Dig(key, tiles: 5, second: key), 1) == null &&
            LocationDelta.ReadBatch(Dig(key, x: 67, tiles: 5), 1) == null &&
            LocationDelta.ReadBatch(Dig(key, second: second), 1) == null, "duplicate, distant or excessive predictions");
        foreach (var invalid in new[] { Dig(Guid.Empty), Dig(key, "330"), Dig(key, "(O)"), Dig(key, "(O)abc"),
            Dig(key, x: 62), Dig(key, owner: 2), Dig(key, full: true), Dig(key, remove: true) })
            Check(LocationDelta.Read(invalid, 1) == null, "forged dig drop");
        for (int i = 42; i < frame.Length; i++)
        {
            var shortFrame = frame[..i];
            BitConverter.GetBytes(i - 13).CopyTo(shortFrame, 9);
            BitConverter.GetBytes(i - 33).CopyTo(shortFrame, 29);
            Check(LocationDelta.Read(shortFrame, 1) == null, "partial composite frame");
        }
        Console.WriteLine("PASS isolated dig prediction, identity, item representation, tile distance and nested truncation");

        var initial = LobbySnapshot.NewFarm();
        initial = initial with { WorldId = new("00000000-0000-0000-0000-000000000140") };
        initial = initial with { Conditions = DailyConditions.Create(initial.WorldId, 1) };
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: initial);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, frame);
        lan.Send(1, frame);
        var removal = DropDelta.Read(await lan.Expect(1, 6, -2), -2);
        Check(removal is { Item: null, Creation.Client: 498 } && removal.Key == key, "prediction not removed");
        await lan.Expect(1, 0, -2);
        Check((await lan.Expect(2, 6, -2)).AsSpan().IndexOf("HoeDirt"u8) >= 0, "peer till lost");
        var world = (await engine.InspectAsync()).World;
        Check(world.Entities is { Soil.Length: 1, Drops.IsEmpty: true } && world.ItemFlows!.Count == 0 &&
            world.Players.Single(p => p.Id == 1).Vitals!.Stamina == 268, "unearned item or duplicate charge");
        Console.WriteLine("PASS one confirmed till and no loot from a repeated combined packet");

        var step = new Position(60.5, 17.25);
        var mixed = BackpackProtocolTests.Layout(1, new(31, 2), new() { [0] = new("wood", 99) }, step: step);
        lan.Send(1, mixed);
        lan.Send(1, mixed);
        var movement = await lan.Expect(2, 0, 1);
        PlayerProtocolTests.CheckBag(await lan.Expect(1, 0, -2), 1, 40);
        var view = await engine.InspectAsync();
        var player = view.OnlinePlayers.Single(p => p.PlayerId == 1);
        var state = (await engine.GetPrivatePlayerStateAsync(player.SessionId, 1))!;
        Check(player.Position == step && movement.SequenceEqual(LobbyProtocol.PeerMovement(player, 1)) &&
            state.Backpack.Slots[0]?.Quantity == 10 && state.Backpack.ActiveSlot == 2, "mixed update lost step or granted items");
        Console.WriteLine("PASS valid movement survives rejected inventory and selection in the same farmer update");
    }
}
