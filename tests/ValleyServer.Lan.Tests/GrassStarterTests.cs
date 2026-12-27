using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class GrassStarterTests
{
    private static byte[] Starter(long actor, uint tick = 1, float x = 60, byte kind = 1, int density = 4,
        uint? created = null) => LobbyProtocol.Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(new(0, tick), farm =>
        {
            farm.Fields(NetSchema.Farm, 19);
            farm.Edit(NetEdit.Add, new(0, created ?? tick), k => { k.Write(x); k.Write(18f); }, patch =>
            {
                patch.Write((byte)0); patch.Write("StardewValley.TerrainFeatures.Grass");
                patch.Write(0); patch.Write(kind); patch.Write(density); patch.Write(0);
            });
        });
    }, actor);

    private static byte[] Sweep(int density = 3, float x = 61f, int count = 1, byte field = 2) =>
        LobbyProtocol.Frame(6, w =>
        {
            w.Write(false); w.Write("Farm");
            w.Root(new(0, 2), farm =>
            {
                farm.Fields(NetSchema.Farm, 19);
                farm.Write7BitEncodedInt(1);
                farm.Write(true);
                farm.Write(60f); farm.Write(18f); farm.Write((byte)0);
                farm.Write7BitEncodedInt(count);
                for (int i = 0; i < count; i++)
                {
                    farm.Write(x); farm.Write(18f); farm.Write((byte)0);
                    farm.Block(item =>
                    {
                        item.Write(false);
                        item.Block(g => { g.Fields(4, field); g.Write(density); });
                    });
                }
            });
        }, 1);

    public static async Task Run()
    {
        var input = Starter(1);
        Check(GrassStarterDelta.Read(input, 1)?.Tile == new Position(60, 18) &&
            GrassStarterDelta.Read(input, 2) == null && GrassStarterDelta.Read(Starter(1, x: 60.5f), 1) == null &&
            GrassStarterDelta.Read(Starter(1, x: 80), 1) == null && GrassStarterDelta.Read(Starter(1, kind: 2), 1) == null &&
            GrassStarterDelta.Read(Starter(1, density: 0), 1) == null && GrassStarterDelta.Read(Starter(1, created: 2), 1) == null &&
            OrchardDelta.Read(input, 1) == null && LocationDelta.Read(input, 1) == null, "grass edit boundaries");
        for (int i = 0; i < input.Length; i++)
            Check(GrassStarterDelta.Read(input.AsSpan(0, i), 1) == null, "truncated starter accepted");

        var sweep = Sweep();
        Check(GrassSweepDelta.Read(sweep, 1)?.Cuts is [{ Remaining: 0 }, { Remaining: 3 }] &&
            GrassSweepDelta.Read(sweep, 2) == null && GrassSweepDelta.Read(Sweep(0), 1) == null &&
            GrassSweepDelta.Read(Sweep(4), 1) == null && GrassSweepDelta.Read(Sweep(x: 60), 1) == null &&
            GrassSweepDelta.Read(Sweep(x: 80), 1) == null && GrassSweepDelta.Read(Sweep(x: 60.5f), 1) == null &&
            GrassSweepDelta.Read(Sweep(count: 2), 1) == null && GrassSweepDelta.Read(Sweep(field: 1), 1) == null &&
            GrassSweepDelta.Read(Sweep(count: FarmToolEdit.MaxTargets), 1) == null &&
            GrassSweepDelta.Read(input, 1) == null && GrassStarterDelta.Read(sweep, 1) == null,
            "grass sweep shape, sender, edits, bounds or density");
        for (int i = 0; i < sweep.Length; i++)
            Check(GrassSweepDelta.Read(sweep.AsSpan(0, i), 1) == null, "truncated sweep accepted");

        var seed = LobbySnapshot.NewFarm(playerCount: 2);
        seed = seed with { Entities = seed.Entities! with
        {
            Inventories = seed.Entities.Inventories.Select(b => b.Id.StartsWith("player:", StringComparison.Ordinal)
                ? b with { Slots = b.Slots.SetItem(9, new("grass-starter", 2)) } : b).ToImmutableArray()
        } };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), seed);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, input);
        lan.Send(2, Starter(2));
        lan.Send(1, input);
        foreach (long player in new[] { 1L, 2L }) await RetailTests.Order(lan, player, "!ranch");
        var world = (await engine.InspectAsync()).World;
        Check(world.Entities!.Resources.Single(n => n.Kind == ResourceNodeKind.Grass).Position == new Position(60, 18) &&
            world.Entities.Inventories.Where(b => b.Id.StartsWith("player:", StringComparison.Ordinal))
                .Sum(b => b.Slots[9]!.Quantity) == 3 &&
            world.ItemFlows!.Count(f => f.RuleReference == "grass:plant") == 1,
            "contested grass consumed two starters");
        InitialWorld.Validate(world);
        Console.WriteLine("PASS native grass request, creation version, two-player contention and replay");
    }
}
