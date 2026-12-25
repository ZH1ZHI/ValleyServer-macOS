using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class BoatRepairTests
{
    private static byte[] Mail(long sender, string key, int schedule = 0, byte noLetter = 1) =>
        LobbyProtocol.Frame(22, w => { w.Write(key); w.Write(schedule); w.Write(noLetter); }, sender);

    public static async Task Run()
    {
        const string machine = "willyBoatTicketMachine";
        var valid = Mail(1, machine);
        Check(BoatRepair.Read(valid, 1) == 787 && BoatRepair.Read(Mail(1, "willyBoatHull"), 1) == 709 &&
            BoatRepair.Read(Mail(1, "willyBoatAnchor"), 1) == 337, "repair signals");
        foreach (var packet in new byte[][] {
            Mail(2, machine), Mail(1, "willyBoatFixed"), Mail(1, "willyBackRoomInvitation"),
            Mail(1, machine, 1), Mail(1, machine, 0, 0), Mail(1, machine, 0, 2),
            valid[..^1], [..valid, 0], [15, ..valid[1..]]
        })
            Check(BoatRepair.Read(packet, 1) == null, "invalid repair signal");

        // A late-game farm with unspent supplies. Both farmhands stand at the
        // machine. A forged sender, a remote part and an early unlock do nothing.
        var world = LobbySnapshot.NewFarm(playerCount: 2);
        var slots = StandardBundles.All.ToImmutableDictionary(b => b.Id, b => Enumerable.Range(0, b.Needed).ToImmutableArray());
        var calendar = new Calendar(2, 0, 15, 1200);
        var bags = world.Entities!.Inventories.Select(b => b.Id.StartsWith("player:", StringComparison.Ordinal)
            ? b with { Slots = b.Slots.SetItem(9, new(StandardBundles.ItemId(787), 5))
                .SetItem(10, new(StandardBundles.ItemId(337), 5)) } : b).ToImmutableArray();
        world = world with
        {
            Revision = 200, Calendar = calendar, Shop = ShopState.Fresh(calendar.DayId),
            Conditions = DailyConditions.Create(world.WorldId, calendar.DayId),
            TeamFlags = world.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "fixture"))
                .Add(TravelProgress.Bus, new(TravelProgress.Enabled, 1, "fixture")),
            Restoration = new()
            {
                Readers = [1], ScrollDays = ImmutableDictionary<long, long>.Empty.Add(1, 5),
                Slots = slots, RestoredRooms = [0, 1, 2, 3, 4, 5], Version = 2 + slots.Sum(p => p.Value.Length)
            },
            Players = world.Players.Select(p => p with
                { ResumeLocationId = "BoatTunnel", ResumePosition = new(4, 10.25) }).ToImmutableArray(),
            Entities = world.Entities with { Inventories = bags,
                Resources = LobbySnapshot.InitialForage(world.Locations, calendar, 200) }
        };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1, scenes: 2);
        await lan.Join(2, scenes: 2);
        lan.Send(1, Mail(2, machine));
        lan.Send(1, Mail(1, "willyBoatFixed"));
        lan.Send(1, Mail(1, "willyBoatAnchor"));
        lan.Send(1, valid);
        lan.Send(1, valid);
        lan.Send(2, Mail(2, machine));
        await Until(async () => (await engine.InspectAsync()).World.Restoration.Repairs.Count == 1);
        await lan.Expect(1, 0, skipOthers: true);
        await lan.Expect(2, 0, skipOthers: true);
        var saved = (await engine.InspectAsync()).World;
        Check(saved.Restoration.Repairs.SetEquals([787]) && !saved.Restoration.FerryReady &&
            saved.ItemFlows!.Count(f => f.RuleReference == "boat:787") == 1 &&
            saved.Entities!.Inventories.Where(b => b.Id.StartsWith("player:", StringComparison.Ordinal)).Sum(b => b.Slots[9]?.DefinitionId == StandardBundles.ItemId(787)
                ? b.Slots[9]!.Quantity : 0) == 5, "once-only shared repair and debit");
        Console.WriteLine("PASS boat repair envelope, range, replay and competing farmhands");
    }
}
