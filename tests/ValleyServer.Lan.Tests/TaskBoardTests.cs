using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class TaskBoardTests
{
    public static async Task Run()
    {
        await Mail();
        await CabinMailbox();
        await Boards();
    }

    private static async Task CabinMailbox()
    {
        static byte[] Click(string marker, uint tick, uint ack, int count = 0, int slot = 0) =>
            LobbyProtocol.Frame(0, w =>
            {
                w.Write(1L);
                w.Root(new(tick, ack), fields =>
                {
                    fields.Fields(NetSchema.Farmer, 58, 60);
                    fields.Write((byte)1); fields.Write(false); fields.Write(true); fields.Write(marker);
                    fields.Write(count); fields.Write(false);
                    fields.Block(slots => { slots.Fields(10, slot); slots.Write(false); });
                });
            }, 1);
        const string first = "VLS.Mail.1.1";
        const string second = "VLS.Mail.1.2";
        var frame = Click(first, 4, 1);
        for (int i = 0; i < frame.Length; i++)
            Check(FarmerDelta.ReadFrame(frame.AsSpan(0, i), 1, 1) == null, "truncated mailbox action");
        Check(FarmerDelta.ReadFrame(frame, 1, 1)?.OpenedLetter == first &&
            FarmerDelta.ReadFrame(Click(first, 4, 1, count: 1), 1, 1) == null &&
            FarmerDelta.ReadFrame(Click(first, 4, 1, slot: 1), 1, 1) == null &&
            FarmerDelta.ReadFrame(Click("canReadJunimoText", 4, 1), 1, 1) == null, "mailbox edit shape");
        foreach (bool nearby in new[] { false, true })
        {
            var world = LobbySnapshot.NewFarm(playerCount: 2);
            if (nearby) world = world with
            {
                Players = world.Players.SetItem(0, world.Players[0] with { ResumePosition = new(44, 23.25) })
            };
            await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
            foreach (string key in new[] { "one", "two" })
                Check((await engine.ScheduleMailAsync(new(Guid.NewGuid(), 1, key, 1, new("wood", 1)))).Kind ==
                    ResultKind.Applied, "schedule test mail");
            await using var lan = new LanFixture(engine);
            await lan.Join(1);
            uint revision = 1;
            async Task Read(string key, uint tick)
            {
                lan.Send(1, Click(key, tick, revision));
                var update = await lan.Expect(1, 0, LobbyProtocol.HostId, true);
                var reader = NetReader.Frame(update, 0, LobbyProtocol.HostId, out _);
                Check(reader.Int64() == 1, "mail recipient");
                reader.Root(NetSchema.Farmer, out var version);
                revision = version.Client;
            }
            await Read("VLS.Mail.2.1", 2);
            await Read(second, 3);
            var before = (await engine.InspectAsync()).World;
            Check(before.Players[0].Mail.All(m => m.Status == MailStatus.Delivered), "unexpected marker opened mail");
            await Read(first, 4);
            await Read(first, 5);
            var after = (await engine.InspectAsync()).World;
            Check(after.Players[0].Mail[0].Status == (nearby ? MailStatus.Claimed : MailStatus.Delivered)
                && after.Players[0].Mail[1].Status == MailStatus.Delivered &&
                after.ItemFlows!.Count == (nearby ? 1 : 0), "distance, owner or replay redirected a claim");
            if (nearby)
            {
                await Read(second, 6);
                after = (await engine.InspectAsync()).World;
                Check(after.Players[0].Mail.All(m => m.Status == MailStatus.Claimed) &&
                    after.ItemFlows!.Count == 2, "next letter was lost");
            }
            InitialWorld.Validate(after);
        }
        Console.WriteLine("PASS cabin mailbox rejects remote, wrong owner, stale, malformed and repeated claims");
    }

    private static async Task Mail()
    {
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), LobbySnapshot.NewFarm(playerCount: 2));
        // Slot nine is the only visible space. Fill it with another normal
        // resource and verify that a failed claim leaves the letter intact.
        for (int i = 1; i <= 5; i++)
            Check((await engine.ScheduleMailAsync(new(Guid.NewGuid(), 2, $"note-{i}", 1,
                i switch { 4 => new("ore", 1), 5 => new("berry", 1), _ => null }))).Kind == ResultKind.Applied, "schedule");
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        async Task Reply(long id, string text, string expected)
        {
            var reply = await RetailTests.Order(lan, id, text);
            Check(reply.Contains(expected, StringComparison.Ordinal), $"{text} expected {expected}, got {reply}");
        }
        await Reply(1, "!mail players", "#2");
        await Reply(1, "!mail", "empty");
        foreach (var text in new[] { "!mail 0", "!mail read -1", "!mail claim 0", "!mail send 1 wood",
            "!mail send 2 tool 1", "!mail send 2 wood 0", "!mail send 2 wood 100", "!mail send 2 wood 2 more" })
            await Reply(1, text, "Usage");
        await Reply(1, "!mail send 1 wood 2", "InvalidPayload");
        await Reply(1, "!mail send 2 wood 3", "D2");
        await lan.Expect(1, 0, LobbyProtocol.HostId);
        await Reply(1, "!mail send 2 wood 3", "PurchaseLimit");
        await lan.Join(2);
        await Reply(2, "!mail", "#5");
        await Reply(2, "!mail 2", "#1");
        await Reply(2, "!mail 3", "No page");
        await Reply(2, "!mail read 6", "No letter");
        await Reply(1, "!mail read 5", "No letter");
        await Reply(2, "!mail claim 5", "read");
        await Reply(2, "!mail read 5", "note-5");
        await Reply(2, "!mail read 5", "note-5");
        await Reply(2, "!mail claim 5", "Claimed");
        await Reply(2, "!mail claim 5", "already");
        await Reply(2, "!mail read 4", "note-4");
        await Reply(2, "!mail claim 4", "InventoryFull");
        var w = (await engine.InspectAsync()).World;
        var box = w.Players.Single(p => p.Id == 2).Mail;
        Check(box.Length == 6 && box[3].Status == MailStatus.Read && box[4].Status == MailStatus.Claimed &&
            box[5] is { Status: MailStatus.Scheduled, Parcel.Sender: 1 } && w.ItemFlows!.Count == 2,
            "mail changed after rejected operation");
        InitialWorld.Validate(w);
        Console.WriteLine("PASS offline parcel, inbox pages, private reads, only one debit and full bag rejection");
    }

    private static async Task Boards()
    {
        // Give both contenders room for the ore even after the personal prize.
        var farm = LobbySnapshot.NewFarm(playerCount: 2);
        farm = farm with { Entities = farm.Entities! with
        {
            Inventories = farm.Entities.Inventories.Select(b => b.Id == "player:1" ?
                b with { Slots = b.Slots.SetItem(10, null) } : b).ToImmutableArray()
        } };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), farm);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        async Task Reply(long id, string text, string contains)
        {
            string response = await RetailTests.Order(lan, id, text);
            Check(response.Contains(contains, StringComparison.Ordinal), $"{text} expected {contains}, got {response}");
        }

        await Reply(1, "!quest", "wood 0/3 open");
        await Reply(2, "!order", "wood 0/6 open");
        foreach (string text in new[] { "!quest take 0", "!quest take wood 9", "!order submit harvest",
            "!order cancel wood", "!quest submit 2", "!quest take", "!quest claim" })
            await Reply(1, text, "Usage");
        var untouched = (await engine.InspectAsync()).World;
        Check(untouched.Orders.IsEmpty && untouched.Players.All(p => p.Quests.IsEmpty), "browsing created work");
        await Reply(1, "!QuEsT take WOOD", "wood 0/3 active");
        await Reply(1, "!quest take wood", "ResourceBusy");
        await Reply(2, "!quest", "wood 0/3 open");
        await Reply(2, "!quest submit wood", "InvalidPhase");
        // Reliable delivery may put all three commands in one transport poll,
        // before this client's next private inventory projection.
        lan.Send(1, RetailTests.Chat(1, "!quest submit wood"));
        lan.Send(1, RetailTests.Chat(1, "!quest submit wood"));
        lan.Send(1, RetailTests.Chat(1, "!quest claim wood"));
        var submitted = await RetailTests.Reply(lan, 1);
        var replay = await RetailTests.Reply(lan, 1);
        var claimed = await RetailTests.Reply(lan, 1);
        Check(submitted.Contains("wood 3/3 ready") && replay.Contains("InvalidPhase") && claimed.Contains("Salmonberry"),
            $"batched commands {submitted} / {replay} / {claimed}");
        await Reply(1, "!quest claim wood", "InvalidPhase");
        await Reply(1, "!quest take fish", "fish 0/2 active");
        await Reply(1, "!quest cancel fish", "cancelled");
        await Reply(1, "!quest take fish", "ResourceBusy");
        await Reply(1, "!order take wood", "wood 0/6 active");
        await Reply(2, "!order", "wood 0/6 active");
        await Reply(2, "!order submit wood", "wood 6/6 ready");
        lan.Send(1, RetailTests.Chat(1, "!order claim wood"));
        lan.Send(2, RetailTests.Chat(2, "!order claim wood"));
        var first = await RetailTests.Reply(lan, 1);
        var second = await RetailTests.Reply(lan, 2);
        Check(new[] { first, second }.Count(s => s.Contains("Copper Ore")) == 1 &&
            new[] { first, second }.Count(s => s.Contains("InvalidPhase")) == 1, $"claim race {first} / {second}");
        var result = (await engine.InspectAsync()).World;
        int Total(long id, string item) => result.Entities!.Inventories.Single(b => b.Id == $"player:{id}")
            .Slots.Where(s => s?.DefinitionId == item).Sum(s => s!.Quantity);
        Check(Total(1, "berry") == 1 && Total(2, "berry") == 0 && Total(1, "wood") == 7 &&
            Total(2, "wood") == 4 && Total(1, "ore") + Total(2, "ore") == 2 &&
            result.Orders.Single().Reward?.PlayerId == (first.Contains("Copper Ore") ? 1 : 2), "reward or submission mismatch");
        InitialWorld.Validate(result);
        Console.WriteLine("PASS private quest board, team delivery, simultaneous claims and inventory receipts");
    }
}
