using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class FarmObjectTests
{
    private static readonly Position Tile = new(60, 18);
    private static readonly NetVersion First = new(0, 410);

    private static byte[] Edit(long id, uint sequence, Action<BinaryWriter> body, params int[] fields) =>
        LobbyProtocol.Frame(6, w =>
        {
            w.Write(false); w.Write("Farm");
            w.Root(new(0, sequence), root =>
            {
                root.Fields(51, fields.Length == 0 ? [16] : fields);
                body(root);
            });
        }, id);

    private static void Key(BinaryWriter key) { key.Write(60f); key.Write(18f); }

    private static byte[] Place(string kind, long owner = 1) => Edit(1, 412, root =>
        root.Edit(NetEdit.Add, First, Key, value =>
            LobbyProtocol.WriteObjectAt(value, new("ignored", "Farm", Tile, new(kind, 1)), owner)));

    private static byte[] Remove(string drop, int x = 60) => Edit(1, 532, root =>
    {
        root.Edit(NetEdit.Remove, First, Key);
        var till = LocationDeltaTests.Till();
        BitConverter.GetBytes((float)x).CopyTo(till, 43);
        root.Write(till.AsSpan(41, 78));
        var key = Guid.NewGuid();
        root.Edit(NetEdit.Add, new(0, 530), id => id.Write(key.ToByteArray()), value =>
            LobbyProtocol.WriteDrop(value, new(key.ToString("N"), "Farm", Tile, new(drop, 1), 1)));
    }, 16, 19, 21);

    private static byte[] Insert() => Edit(1, 620, root =>
        root.Edit(NetEdit.Update, First, Key, WriteInput));

    private static void WriteInput(BinaryWriter value)
    {
        value.Write(false);
        value.Block(b =>
        {
            b.Fields(42, 30, 31, 32, 33);
            b.Write(true);
            var version = new NetVersion(0, 618);
            b.Block(output =>
            {
                version.Write(output);
                output.Write("StardewValley.Objects.ColoredObject");
                // No values from this prediction may be used as an output.
                output.Write(new byte[140]);
            });
            b.Write(true);
            b.Block(input => LobbyProtocol.WriteItem(input, new("turnip", 2), version));
            b.Write(true); b.Write("Default_Pickled"); b.Write(1);
        });
    }

    private static async Task Indoor(WorldSnapshot seed)
    {
        var scene = new FarmScene(FarmScene.BuildingId(seed.WorldId, true));
        var tile = new Position(4, 10);
        var creation = new NetVersion(0, 12);
        byte[] Edit(uint tick, Action<BinaryWriter> edit, bool dirt = false) =>
            LobbyProtocol.Frame(6, w => scene.Write(w, new(0, tick), (inside, count) =>
            {
                inside.Fields(count, dirt ? [16, 19] : [16]);
                edit(inside);
            }), 1);
        void At(BinaryWriter writer) { writer.Write(4f); writer.Write(10f); }
        var jar = Edit(12, w => w.Edit(NetEdit.Add, creation, At, obj =>
            LobbyProtocol.WriteObjectAt(obj, new("predicted", "Cabin", tile, new("preserver", 1)), 1)));
        var compound = Edit(14, w =>
        {
            w.Edit(NetEdit.Remove, creation, At);
            var till = LocationDeltaTests.Till();
            BitConverter.GetBytes(4f).CopyTo(till, 43);
            BitConverter.GetBytes(10f).CopyTo(till, 47);
            w.Write(till.AsSpan(41, 78));
        }, true);
        Check(FarmObjectDelta.Read(jar, 1, scene)?.Item == "preserver" && FarmObjectDelta.Read(jar, 1) == null &&
            FarmObjectDelta.Read(compound, 1, scene) == null, "wrong scene or cabin soil");
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: seed);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, WorldProtocolTests.Warp(1, "Cabin", 3, 8, 33));
        lan.Send(1, jar);
        await lan.Expect(1, 0);
        var placed = await lan.Expect(2, 6, skipOthers: true);
        Check(placed.AsSpan().IndexOf(scene.CabinId!.Value.ToByteArray()) > 0, "placement on wrong root");
        var view = await engine.InspectAsync();
        var owner = view.OnlinePlayers.Single(a => a.PlayerId == 1);
        var machine = view.World.Entities!.Objects.Single();
        Check(machine.LocationId == "Cabin" && !(await engine.RecoverFarmObjectAsync(owner.SessionId,
            owner.MovementEpoch, machine.Id, machine.Version, 12, true)).Recovered, "indoor till recovered machine");
        lan.Send(1, compound);
        lan.Send(1, Edit(620, w => w.Edit(NetEdit.Update, creation, At, WriteInput)));
        await Until(async () => (await engine.InspectAsync()).World.Entities!.Objects.Single().Machine?.Batch != null);
        await engine.AdvanceClockAsync(TimeSpan.FromSeconds(21));
        view = await engine.InspectAsync();
        var ready = view.World.Entities!.Objects.Single();
        var outsider = view.OnlinePlayers.Single(a => a.PlayerId == 2);
        var batch = ready.Machine!.Batch!;
        Check(batch.Ready && !await engine.CollectFarmOutputAsync(outsider.SessionId, outsider.MovementEpoch,
            ready.Id, ready.Version, batch.Id, 12), "outside player collected cabin batch");
        lan.Send(2, WorldProtocolTests.Warp(2, "Cabin", 3, 8, 33));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.All(p => p.LocationId == "Cabin"));
        var inside = (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 2);
        Check(await engine.CollectFarmOutputAsync(inside.SessionId, inside.MovementEpoch, ready.Id, ready.Version,
            batch.Id, 12) && !await engine.CollectFarmOutputAsync(inside.SessionId, inside.MovementEpoch, ready.Id,
            ready.Version, batch.Id, 12), "indoor collection replay");
        var saved = (await engine.InspectAsync()).World;
        Check(saved.Entities!.Soil.IsEmpty && saved.ItemFlows!.Count == 2, "indoor soil or extra flow");
        InitialWorld.Validate(saved);
        Console.WriteLine("PASS cabin jar rejects indoor till and remote collection, pays exact batch once after entry");
    }

    public static async Task Run()
    {
        var placement = Place("sign");
        var hit = Remove("sign");
        var jar = Place("preserver");
        var input = Insert();
        Check(FarmObjectDelta.Read(placement, 1) is { Item: "sign" } &&
            FarmObjectDelta.Read(jar, 1) is { Item: "preserver" } && FarmObjectDelta.Read(jar, 2) == null &&
            FarmObjectDelta.Read(Place("preserver", 2), 1) == null &&
            FarmObjectDelta.Read(hit, 1) is { Action: ObjectAction.Remove, Dirt.Add: true, Debris.Item.Id: "sign" } &&
            FarmObjectDelta.Read(Remove("sign", 61), 1) == null &&
            FarmObjectDelta.Read(input, 1) is { Action: ObjectAction.Insert, Item: "turnip" } insertion &&
            insertion.CanInsert("preserver") && !insertion.CanInsert("keg") && insertion.Quality == ItemQuality.Normal,
            "object intents or cross-machine prediction");
        foreach (var bytes in new[] { placement, hit, jar, input })
            for (int n = 0; n < bytes.Length; n++)
                Check(FarmObjectDelta.Read(bytes.AsSpan(0, n), 1) == null, "short world object");
        Console.WriteLine("PASS typed world objects, owner, truncation and coalesced same-tile removal checks");

        var seed = LobbySnapshot.NewFarm(playerCount: 2);
        var stock = seed.Entities!;
        seed = seed with { Entities = stock with
        {
            // Legacy jar recipe in a pre-extension save.
            ItemDefinitions = stock.ItemDefinitions.RemoveAll(d => Workshop.Flavors.ContainsKey(d.Id)),
            Inventories = stock.Inventories.Select(b => b.Id == InventoryModel.BackpackId(1)
                ? b with { Slots = b.Slots.SetItem(9, new("turnip", 2)) } : b).ToImmutableArray()
        }};
        await Indoor(seed);
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: seed);
        await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, placement);
        lan.Send(1, placement);
        var add = await lan.Expect(2, 6);
        Check(add.AsSpan().IndexOf("StardewValley.Objects.Sign"u8) > 0, "sign broadcast");
        var view = await engine.InspectAsync();
        var sign = view.World.Entities!.Objects.Single();
        var a = view.OnlinePlayers.Single(p => p.PlayerId == 1);
        Check(!(await engine.RecoverFarmObjectAsync(a.SessionId, a.MovementEpoch + 1, sign.Id, 0, 12, true)).Recovered &&
              !(await engine.RecoverFarmObjectAsync(a.SessionId, a.MovementEpoch, sign.Id, 0, 9, true)).Recovered,
              "stale epoch or unavailable return slot");
        lan.Send(1, hit);
        lan.Send(1, hit);
        await Until(async () => (await engine.InspectAsync()).World.Entities!.Soil.Length == 1);
        view = await engine.InspectAsync();
        Check(view.World.Entities is { Objects.Length: 0, Drops.Length: 0, Soil.Length: 1 } &&
            view.World.Players.Single(p => p.Id == 1).Vitals?.Stamina == 268 &&
            (await engine.GetPrivatePlayerStateAsync(a.SessionId, 1))!.Backpack.Slots[10] is { DefinitionId: "sign", Quantity: 1 },
            "duplicate return or lost hoe action");
        Console.WriteLine("PASS one object recovery and one hoe charge for a replayed compound input");

        // Start the machine case from the same clean seed without the tilled tile.
        await lan.Drop(1);
        await lan.Drop(2);
        await using var next = await ServerEngine.CreateAsync(new Store(), initialWorld: seed);
        await using var fresh = new LanFixture(next);
        await fresh.Join(1);
        await fresh.Join(2);
        fresh.Send(1, jar);
        await fresh.Expect(2, 6);
        fresh.Send(1, input);
        fresh.Send(1, input);
        await Until(async () => (await next.InspectAsync()).World.Entities!.Objects.Single().Machine?.Batch != null);
        var processing = await next.InspectAsync();
        var b = processing.OnlinePlayers.Single(p => p.PlayerId == 2);
        var machine = processing.World.Entities!.Objects.Single();
        var batch = machine.Machine!.Batch!;
        var maps = (await next.GetActiveMapsAsync(b.SessionId, 2))!;
        var active = LobbyProtocol.RefreshFarm(maps);
        Check(batch.Output == new ItemStack("pickled-turnip", 1) && batch.FinishStep - batch.StartedStep == 3 &&
              processing.World.ItemFlows!.Count == 1 && active.AsSpan().IndexOf("Pickles"u8) > 0 &&
              active.AsSpan().IndexOf(batch.Id.ToByteArray()) < 0, "processing snapshot or duplicate input");
        Check(!await next.CollectFarmOutputAsync(b.SessionId, b.MovementEpoch, machine.Id, machine.Version, batch.Id, 12) &&
            !(await next.RecoverFarmObjectAsync(b.SessionId, b.MovementEpoch, machine.Id, machine.Version, 12, true)).Recovered,
            "unfinished output or machine recovery");
        await next.AdvanceClockAsync(TimeSpan.FromSeconds(21));
        var ready = (await next.InspectAsync()).World.Entities!.Objects.Single();
        Task<bool> Collect(int max, Guid id) => next.CollectFarmOutputAsync(b.SessionId, b.MovementEpoch,
            ready.Id, ready.Version, id, max);
        Check(ready.Machine?.Batch?.Ready == true && !await Collect(9, batch.Id) &&
            !await Collect(12, Guid.Empty) && await Collect(12, batch.Id) && !await Collect(12, batch.Id),
            "batch identity, capacity or duplicate collection");
        var done = (await next.InspectAsync()).World;
        Check(done.ItemFlows!.Count == 2 && done.ItemFlows.Any(f => f.ClosedOperationId == batch.Id) &&
            done.Entities!.Objects.Single().Machine!.Batch == null &&
            (await next.GetPrivatePlayerStateAsync(b.SessionId, 2))!.Backpack.Slots[9] == batch.Output, "production audit");
        Console.WriteLine("PASS server-selected recipe and duration, busy object, capacity, batch identity and exactly one collection");
    }
}
