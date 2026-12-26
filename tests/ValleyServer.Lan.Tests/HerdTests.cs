using ValleyServer.Lan;
using ValleyServer.Standalone;
using static RetailTests;
using static TestClients;

internal static class HerdTests
{
    internal static WorldSnapshot Setup(BuildingState coop)
    {
        var farm = RanchBuildTests.Carpenter();
        var date = new Calendar(1, 0, 3, 1200);
        return farm with
        {
            Calendar = date, Conditions = DailyConditions.Create(farm.WorldId, date.DayId),
            Shop = ShopState.Fresh(date.DayId),
            Locations = farm.Locations.Add(new LocationDefinition(coop.RoomId!, 12, 10, false, coop.Id) { BuildingId = coop.Id }),
            Entities = farm.Entities! with { Buildings = [coop], Resources = LobbySnapshot.InitialForage(farm.Locations, date, farm.Revision) }
        };
    }

    public static async Task Run()
    {
        var coop = new BuildingState(Guid.NewGuid(), BuildingKind.Coop, new(60, 40), 1, 1, null);
        await using var e = await LobbySnapshot.OpenAsync(new Store(), Setup(coop));
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        await lan.Join(2);
        async Task Submit(long id, string text, string expected)
        {
            string reply = await Order(lan, id, text);
            Check(reply.Contains(expected), $"{text} got {reply}");
        }
        await Enter(lan, 1, "AnimalShop", 12, 16);
        await Submit(1, "!buy 178 5 dry", "Purchased");
        await Submit(1, "!buy pail 1 milk", "Purchased");
        await Submit(1, "!buy shears 1 wool", "Purchased");
        await Submit(1, "!animal cow 60 40", "InvalidObject");
        await Submit(1, "!animal chicken 60 40", "Purchased");
        var w = (await e.InspectAsync()).World;
        var animal = w.Entities!.Animals.Single();
        Check(animal.Stall == 0 && animal.OwnerId == 1 && w.Wallet.Balance(1) == 11950, "species, stall or price");
        string token = animal.Id.ToString("N")[..8];
        await Submit(2, "!pet " + token, "OutOfReach");
        await Enter(lan, 1, "Farm", 61, 43);
        await Submit(1, "!door 60 40 open", "opened");
        foreach (long id in new[] { 1L, 2L })
        {
            if (id == 2) await Enter(lan, id, "Farm", 61, 43);
            lan.Send(id, WorldProtocolTests.Warp(id, coop.RoomId!, 3, 8, 33));
            await Until(async () => (await e.InspectAsync()).OnlinePlayers.Any(p => p.PlayerId == id && p.LocationId == coop.RoomId));
        }
        await Submit(1, "!feed " + token, "Fed");
        await Submit(1, "!feed " + token, "InvalidPhase");
        await Submit(2, "!pet " + token, "Petted");
        await Submit(1, "!collect " + token, "InvalidPhase");
        await Submit(1, "!animals", token);
        var final = (await e.InspectAsync()).World;
        Check(final.Entities!.Animals.Single() is { Petted: true, Fed: true, Friendship: 5 } &&
            Bag(final).Slots.Single(i => i?.DefinitionId == "cc-178")!.Quantity == 4 &&
            final.Entities.Buildings.Single().AnimalDoorOpen, "feed or pet replay");
        InitialWorld.Validate(final);
        Console.WriteLine("PASS ranch counter, tools, room access, shared animals and one daily hay debit");
    }
}
