using ValleyServer.Lan;
using ValleyServer.Standalone;
using static RetailTests;
using static TestClients;

internal static class RanchLayoutTests
{
    public static async Task Run()
    {
        var house = new BuildingState(Guid.NewGuid(), BuildingKind.Coop, new(60, 40), 1, 1, null);
        var start = HerdTests.Setup(house);
        await using var e = await LobbySnapshot.OpenAsync(new Store(), start);
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        await lan.Join(2);
        async Task<string> Submit(long player, string text, string expected)
        {
            string result = await Order(lan, player, "!ranch " + text);
            Check(result.Contains(expected, StringComparison.Ordinal), $"{text} got {result}");
            return result;
        }
        const string ask = "demolish 60 40";
        await Submit(1, "move 60 40 61 40", "OutOfReach");
        await Enter(lan, 1, "Farm", 61, 43);
        await Enter(lan, 2, "Farm", 61, 43);
        foreach (string tile in new[] { "40 20", "27 10", "60 41", "79 64" })
            await Submit(1, "move 60 40 " + tile, "PositionBlocked");
        await Submit(1, "move 60 40 60 40", "unchanged");
        await Submit(1, "move 60 40 1.1 20", "!ranch move");
        var code = (await Submit(1, ask, "no refund")).Split(' ')[^1];
        await Submit(2, ask + " " + code, "confirmation");
        await Submit(2, "move 60 40 61 40", "Moved");
        await Submit(2, "move 60 40 61 40", "No building");
        var moved = (await e.InspectAsync()).World;
        Check(moved.Entities!.Buildings.Single() == (house with { Origin = new(61, 40), Version = 2 }) &&
            moved.Locations.Any(l => l.Id == house.RoomId) && moved.Wallet == start.Wallet, "move identity or cost");
        InitialWorld.Validate(moved);
        await Submit(1, "demolish 61 40 " + code, "confirmation");
        const string next = "demolish 61 40";
        string confirm = (await Submit(1, next, "no refund")).Split(' ')[^1];
        await Submit(1, next + " invalid", "confirmation");
        await Submit(1, next + " " + confirm, "confirmation");
        confirm = (await Submit(1, next, "no refund")).Split(' ')[^1];
        Check((await e.SetPlayerPermissionAsync(new(1, PlayerPermissions.All & ~PlayerPermissions.Construction, 0))).Kind ==
            ResultKind.Applied, "revoke construction");
        await Submit(1, next + " " + confirm, "AccessDenied");
        await Submit(1, "move 61 40 65 40", "AccessDenied");
        Check((await e.SetPlayerPermissionAsync(new(1, PlayerPermissions.All, 1))).Kind == ResultKind.Applied, "restore construction");
        await Submit(1, next + " " + confirm, "confirmation");
        confirm = (await Submit(1, next, "no refund")).Split(' ')[^1];
        await Submit(1, next + " " + confirm, "Demolished");
        await Submit(1, next + " " + confirm, "No building");
        var end = (await e.InspectAsync()).World;
        Check(end.Entities!.Buildings.IsEmpty && end.Locations.All(l => l.Id != house.RoomId) &&
            end.Wallet == start.Wallet && Bag(end) == Bag(start), "orphaned room or demolition refunded materials");
        InitialWorld.Validate(end);
        Console.WriteLine("PASS ranch relocation, protected tiles, session-bound demolition and stale confirmations");
    }
}
