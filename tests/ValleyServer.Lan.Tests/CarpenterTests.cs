using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static RetailTests;
using static TestClients;

internal static class CarpenterTests
{
    private static byte[] Request(long actor, uint tick, long? claimant = null) => LobbyProtocol.Frame(13, w =>
        w.Root(new(0, tick), root =>
        {
            root.Fields(NetSchema.Team, 9);
            root.Fields(2, 1);
            root.Write7BitEncodedInt(1);
            root.Write(0u);
            root.Write(claimant ?? actor);
        }), actor);

    private static async Task<long> Owner(LanFixture lan, long player)
    {
        var data = await lan.Expect(player, 13, LobbyProtocol.HostId, true);
        var r = NetReader.Frame(data, 13, LobbyProtocol.HostId, out _);
        var fields = r.Root(NetSchema.Team, out _);
        Check(fields.Only(9) && fields.Has(9) && r.Fields(2).Has(0), "unrecognized build lock");
        long id = r.Int64();
        Check(r.End, "trailing lock fields");
        return id;
    }

    private static async Task Locks()
    {
        var farm = RanchBuildTests.Carpenter();
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), farm);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, Request(1, 1));
        Check(await Owner(lan, 1) == LobbyProtocol.HostId && await Owner(lan, 1) == -1, "remote builder");
        await Enter(lan, 1, "ScienceHouse", 8, 20);
        await Enter(lan, 2, "ScienceHouse", 9, 20);
        lan.Send(1, Request(1, 2));
        Check(await Owner(lan, 1) == 1, "carpenter lock refused");
        lan.Send(2, Request(2, 1));
        Check(await Owner(lan, 2) == LobbyProtocol.HostId && await Owner(lan, 2) == -1, "double grant");
        await lan.Drop(1);
        lan.Send(2, Request(2, 2));
        Check(await Owner(lan, 2) == 2, "disconnected peer kept lock");
        lan.Send(2, LobbyProtocol.Frame(13, w => w.Root(new(3, 3), root =>
        {
            root.Fields(NetSchema.Team, 9);
            root.Fields(2, 0);
            root.Write(-1L);
        }), 2));
        lan.Send(2, Request(2, 4));
        Check(await Owner(lan, 2) == 2, "cancelled order kept lock");
        var saved = (await engine.InspectAsync()).World;
        Check(saved.Wallet == farm.Wallet && saved.Entities!.Buildings.IsEmpty && saved.ItemFlows == farm.ItemFlows,
            "lock changed world");
    }

    private static byte[] Project(Guid id, uint tick, string name = "Big Coop", int days = 2) =>
        LobbyProtocol.Frame(6, w =>
        {
            w.Write(false); w.Write("Farm");
            w.Root(new(0, tick), root =>
            {
                root.Fields(NetSchema.Farm, 39);
                root.Edit(NetEdit.Update, default, key => key.Write(id.ToByteArray()), entry =>
                {
                    entry.Write(false);
                    entry.Block(body =>
                    {
                        body.Fields(NetSchema.Building, 10, 24);
                        body.Write(days); body.Write(true); body.Write(name);
                    });
                });
            });
        }, 1);

    private static WorldSnapshot Ready(out BuildingState house)
    {
        house = new(Guid.NewGuid(), BuildingKind.Coop, new(60, 40), 1, 1, null);
        var start = Farm(25000);
        var bag = Bag(start);
        var materials = new int[] { 99, 99, 99, 99, 4, 99, 51 };
        start = WithBag(start, bag with
        {
            Slots = bag.Slots.Select((_, i) => i < materials.Length
                ? new ItemStack(i < 5 ? "wood" : "stone", materials[i]) : null).ToImmutableArray()
        });
        return start with
        {
            Revision = 200,
            Locations = start.Locations.Add(new LocationDefinition(house.RoomId!, 12, 10, false, house.Id) { BuildingId = house.Id }),
            Entities = start.Entities! with { Buildings = [house] }
        };
    }

    private static async Task Upgrade(string order, int price = 10000, string blueprint = "Big Coop", bool partial = false)
    {
        var initial = Ready(out var house);
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), initial);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await Enter(lan, 1, "ScienceHouse", 8, 20);
        var requests = new Dictionary<char, byte[]>
        {
            ['p'] = Project(house.Id, 1, blueprint),
            ['g'] = Credit(-price, 1),
            ['b'] = BackpackProtocolTests.Layout(1, new(11, 1),
                Enumerable.Range(0, partial ? 6 : 7).ToDictionary(i => i, _ => (ItemStack?)null))
        };
        foreach (char key in order + order) lan.Send(1, requests[key]);
        // Same ordered channel, so the private reply is a barrier for all prior requests.
        await Order(lan, 1, "!ranch");
        var saved = (await engine.InspectAsync()).World;
        if (price == 10000 && blueprint == "Big Coop" && !partial && order.Length == 3)
            Check(saved.Entities!.Buildings.Single() is { Level: 1, Project: { Paid: 10000, DaysLeft: 2 } } &&
                saved.Entities.Buildings.Single().Id == house.Id && saved.Wallet.Balance(1) == 15000 &&
                !Bag(saved).Slots.Any(i => i != null), "missed or repeated upgrade " + order);
        else
            Check(saved.Entities!.Buildings.Single() == house && saved.Wallet == initial.Wallet && Bag(saved) == Bag(initial) &&
                saved.ItemFlows == initial.ItemFlows, "partial upgrade was billed " + order);
        InitialWorld.Validate(saved);
    }

    private static void WellPayments()
    {
        var id = Guid.NewGuid();
        var bill = new CarpenterTeam(new(1, 2), false, 1000, id);
        var order = new LobbyServer.BuildOrder(0, 0, 0, 0, 1)
        {
            Team = bill,
            Site = new(new(1, 1), Guid.NewGuid(), new(1, 1), id, BuildingKind.Well, new(60, 40)),
            Materials = (0, 75)
        };
        Check(order.Matches(), "exact well recipe");
        foreach (var counts in new[] { (0, 74), (0, 76), (1, 75), (75, 0) })
        {
            order.Materials = counts;
            Check(!order.Matches(), "well accepted different materials");
        }
        order.Materials = (0, 75);
        order.Team = bill with { Cost = 999 };
        Check(!order.Matches(), "well accepted wrong price");
        order.Team = bill with { ObjectId = Guid.NewGuid() };
        Check(!order.Matches(), "well accepted a different building's payment");
    }

    public static async Task Run()
    {
        WellPayments();
        Check(CarpenterTeam.Read(Request(1, 1), 1, WalletMode.Shared, default) is { Request: true } &&
            CarpenterTeam.Read(Request(1, 1, 2), 1, WalletMode.Shared, default) == null &&
            CarpenterTeam.Read(Request(1, 0), 1, WalletMode.Shared, default) == null, "lock claimant or clock");
        Guid home = Guid.NewGuid();
        var valid = Project(home, 1);
        for (int i = 0; i < valid.Length; i++)
            Check(UpgradeProposal.Read(valid.AsSpan(0, i), 1) == null, "short upgrade");
        Check(UpgradeProposal.Read(valid, 1)?.Target.Home == home && UpgradeProposal.Read(valid, 2) == null &&
            UpgradeProposal.Read(Project(home, 1, "Cabin"), 1) == null &&
            UpgradeProposal.Read(Project(home, 1, days: 0), 1) == null, "invalid upgrade accepted");
        await Locks();
        Console.WriteLine("PASS carpenter lock scope, contention, cancellation and disconnect");
        foreach (string order in new[] { "pgb", "pbg", "gbp", "gpb", "bpg", "bgp", "pg", "gb", "bp" }) await Upgrade(order);
        await Upgrade("pgb", 1);
        await Upgrade("pgb", blueprint: "Deluxe Coop");
        await Upgrade("pgb", partial: true);
        Console.WriteLine("PASS native upgrade, six root orders, replay, partial payment, price and tier checks");
    }
}
