using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class SocialTests
{
    private static byte[] Chat(long id, long to, string text, short language = 3) =>
        LobbyProtocol.Frame(10, w => { w.Write(to); w.Write(language); w.Write(text); }, id);

    public static async Task Run()
    {
        DayGuideTests.Run();
        var user = new OnlinePlayer(1, Guid.NewGuid(), "Farm", new(8.49, 7.74), 2, 0, 0);
        string? Guide(string text, string language = "en", long to = 0) =>
            LobbyProtocol.PlayerGuide(user, new(to, language, text));
        Check(Guide("!where")!.Contains("Farm · 8 7") &&
            LobbyProtocol.PlayerGuide(user with { Position = new(8.5, 7.75) }, new(0, "zh", "!WHERE"))!
                .Contains("Farm · 9 8"), "standing tile rounded at the wrong pixel");
        Check(Guide("!help", to: 2) == null && Guide("!where", to: 2) == null &&
            Guide("!helper") == null && Guide("hello") == null && Guide("!quest") == null,
            "guide intercepted a message");
        Check(Guide("!help friends")!.Contains("!find Pierre") &&
            Guide("!help friends", "zh")!.Contains("!find 皮埃尔"), "resident guide");
        Check(Guide("!help ranch")!.Contains("!build well X Y") &&
            Guide("!help ranch", "zh")!.Contains("!build well X Y"), "well guide");
        Check(Guide("!help ranch")!.Contains("!help coop") && Guide("!help coop", "zh")!.Contains("孵化") &&
            Guide("!help coop")!.Contains("!name") && Guide("!help coop", to: 2) == null, "coop and naming guide");
        string[] examples = ["!shops", "!harvest", "!animal", "!incubate", "!load", "!mine", "!buy", "!smith", "!quest", "!mail", "!friends"];
        string[] topics = ["day", "farm", "ranch", "coop", "machines", "mine", "shop", "smith", "tasks", "mail", "friends"];
        foreach (string language in new[] { "en", "zh", "ja" })
        {
            var menu = Guide("!HELP", language)!;
            Check(menu == Guide("!help unknown", language) && menu.Contains("!where"), "guide fallback");
            foreach (var (topic, example) in topics.Zip(examples))
            {
                string detail = Guide("!help  " + topic, language)!;
                Check(menu.Contains(topic) && detail.Contains(example) && detail.Length <= 256 &&
                    System.Text.Encoding.UTF8.GetByteCount(detail) < 512, $"guide length or topic {topic}");
            }
        }
        Console.WriteLine("PASS bilingual private guide, command topics and client standing tile boundaries");

        var line = Chat(1, 2, "一起种田");
        Check(ChatInput.Read(line, 1) == new ChatInput(2, "zh", "一起种田"), "language");
        foreach (var invalid in new[] { Chat(3, 2, "sender"), Chat(1, -2, "host"), Chat(1, 1, "self"),
            Chat(1, 0, "unknown", 13), Chat(1, 0, "invalid", -1), Chat(1, 2, "tab\tline"),
            Chat(1, 2, " "), Chat(1, 2, new string('x', 257)), line[..^1], line.Concat(new byte[1]).ToArray() })
            Check(ChatInput.Read(invalid, 1) == null, "invalid chat");
        var invalidUtf8 = Chat(1, 0, "x");
        invalidUtf8[^1] = 0xff;
        Check(ChatInput.Read(invalidUtf8, 1) == null && ChatInput.Read(Chat(1, 0, new string('水', 256)), 1) != null,
            "UTF-8 bounds");
        var emote = LobbyProtocol.PeerEmote(1, 5, "heart");
        Check(FarmerDelta.Read(emote, 1) is { Emote: "heart" } && FarmerDelta.Read(emote, 2) == null &&
            FarmerDelta.Read(emote[..^1], 1) == null && FarmerDelta.Read(LobbyProtocol.PeerEmote(1, 6, "unknown"), 1) == null,
            "emote event");
        Console.WriteLine("PASS bounded UTF-8 chat, language, identity, built-in emote and recipient checks");

        var world = LobbySnapshot.NewFarm(playerCount: 2);
        await using (var seed = await ServerEngine.CreateAsync(new Store(), initialWorld: world))
        {
            Check((await seed.CreatePlayerAsync(new(3, "Ivy", "Cabin", new(4, 2), world.Revision))).Kind == ResultKind.Applied, "third player");
            world = (await seed.InspectAsync()).World;
        }
        world = world with { Players = world.Players.Select(p => p.Id == 3
            ? p with { ResumeLocationId = "Farm", ResumePosition = new(62, 17), Vitals = p.Vitals! with { Health = 71 } } : p).ToImmutableArray() };
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        await lan.Join(3);
        var revision = (await engine.InspectAsync()).World.Revision;
        lan.Send(1, Chat(1, 0, "!help"));
        Check((await RetailTests.Reply(lan, 1)).Contains("帮助"), "Chinese guide");
        Check((await RetailTests.Order(lan, 2, "!help ranch")).Contains("!animals"), "ranch guide");
        Check((await RetailTests.Order(lan, 2, "!help coop")).Contains("!incubate"), "coop guide");
        lan.Send(1, Chat(1, 0, "!Today"));
        Check((await RetailTests.Reply(lan, 1)).Contains("第1年 春1日 周一"), "calendar language or date");
        Check((await RetailTests.Order(lan, 2, "!tomorrow")).Contains("Spring 2 Tue"), "tomorrow date");
        Check((await RetailTests.Order(lan, 2, "!shops")).Contains("Carpenter 09:00"), "carpenter Monday");
        Check(!(await RetailTests.Order(lan, 2, "!shops tomorrow")).Contains("Carpenter"), "carpenter Tuesday");
        Check((await RetailTests.Order(lan, 2, "!me")).Contains("HP 100/100"), "private player stats");
        Check((await RetailTests.Order(lan, 3, "!me")).Contains("HP 71/100"), "other player health");
        Check((await engine.InspectAsync()).World.Revision == revision, "guide or day queries modified world");
        var question = Chat(1, 2, "!today");
        lan.Send(1, question);
        Check((await lan.Expect(2, 10, 1)).SequenceEqual(question), "calendar intercepted a direct message");
        var direct = Chat(1, 2, "!where");
        lan.Send(1, direct);
        Check((await lan.Expect(2, 10, 1)).SequenceEqual(direct), "direct message treated as a command");
        lan.Send(1, Chat(2, 0, "forged"));
        lan.Send(1, Chat(1, 4, "offline"));
        lan.Send(1, line);
        var shared = Chat(1, 0, "everyone", 0);
        lan.Send(1, shared);
        Check((await lan.Expect(2, 10, 1)).SequenceEqual(line), "private");
        foreach (int id in new[] { 2, 3 })
            Check((await lan.Expect(id, 10, 1)).SequenceEqual(shared), "private leaked or team missed");
        lan.Send(1, emote);
        lan.Send(1, emote);
        foreach (int id in new[] { 2, 3 })
            Check((await lan.Expect(id, 0, 1)).SequenceEqual(LobbyProtocol.PeerEmote(1, 1, "heart")), "emote");
        lan.Send(2, Chat(2, 1, "reply"));
        Check((await lan.Expect(1, 10, 2)).SequenceEqual(Chat(2, 1, "reply")), "own message echoed");
        Check((await engine.EventsAsync()).Count(e => e.Payload is PlayerEmoteTriggered) == 1, "duplicate animation");
        Console.WriteLine("PASS three LAN sessions, no private leak, duplicate or sender echo, and one emote per peer");

        lan.Send(3, WorldProtocolTests.Warp(3, "Cabin", 4, 8, 33));
        await lan.Expect(1, 0, 3);
        await lan.Expect(2, 0, 3);
        lan.Send(1, LobbyProtocol.PeerEmote(1, 6, "happy"));
        lan.Send(1, shared);
        Check((await lan.Expect(2, 0, 1)).SequenceEqual(LobbyProtocol.PeerEmote(1, 2, "happy")), "clock");
        foreach (int id in new[] { 2, 3 })
            Check((await lan.Expect(id, 10, 1)).SequenceEqual(shared), "wrong scope");
        Console.WriteLine("PASS cross-map team chat and local-only emotes");

        await lan.Drop(2);
        await lan.Expect(1, 19, 2);
        await lan.Expect(3, 19, 2);
        // The first new introduction for 2 and 3 happens on different maps.
        await lan.Join(2);
        var remote = Chat(3, 2, "在小屋里");
        lan.Send(3, LobbyProtocol.PeerEmote(3, 20, "heart"));
        lan.Send(3, remote);
        Check((await lan.Expect(2, 10, 3)).SequenceEqual(remote), "new off-map recipient");
        lan.Send(2, WorldProtocolTests.Warp(2, "Cabin", 4, 8, 33));
        await lan.Expect(2, 0, 3);
        await lan.Expect(3, 0, 2);
        lan.Send(3, LobbyProtocol.PeerEmote(3, 21, "happy"));
        Check((await lan.Expect(2, 0, 3)).SequenceEqual(LobbyProtocol.PeerEmote(3, 2, "happy")),
            "peer root recreated or out of order");
        Console.WriteLine("PASS first introduction across maps, private message, reunion and continuous peer clock");
    }
}
