using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class MineDropTests
{
    private static readonly string Floor = MineSite.First.LocationId;

    private static byte[] Remove(long player, Guid key, NetVersion creation, NetVersion clock)
    {
        var frame = LobbyProtocol.MineDropUpdate(Floor, key, null, creation, clock);
        BitConverter.GetBytes(player).CopyTo(frame, 1);
        return frame;
    }

    private static byte[] Hit(long player, bool last) => LobbyProtocol.Frame(6, w =>
    {
        w.Write(false);
        w.Write(Floor);
        w.Root(new(last ? 1u : 0u, 1), fields =>
        {
            fields.Fields(66, 20);
            fields.Edit(last ? NetEdit.Remove : NetEdit.Update, default,
                k => k.Write(LobbyProtocol.MineKey(MineSite.First).ToByteArray()), entry =>
                {
                    entry.Write(false);
                    entry.Block(val =>
                    {
                        val.Fields(77, 56);
                        val.Write(-1);
                    });
                });
        });
    }, player);

    private static async Task<byte[]> Debris(LanFixture lan, long id)
    {
        for (int i = 0; i < 8; i++)
        {
            var data = await lan.Expect(id, 6, LobbyProtocol.HostId, true);
            if (IsDrop(data)) return data;
        }
        throw new Exception("missing mine drop");
    }

    private static bool IsDrop(byte[] data)
    {
        var r = NetReader.Frame(data, 6, LobbyProtocol.HostId, out _);
        return !r.Boolean() && r.String(64) == Floor && r.Root(66, out _).Has(21);
    }

    private static NetVersion Added(byte[] packet, Guid key)
    {
        var reader = NetReader.Frame(packet, 6, LobbyProtocol.HostId, out _);
        Check(!reader.Boolean() && reader.String(64) == Floor && reader.Root(66, out _).Has(21) &&
            NetDictionary.Single(ref reader, out var edit) && edit == NetEdit.Add &&
            new Guid(reader.Take(16)) == key, "wrong mine drop add");
        var creation = reader.Version();
        Check(creation.Host > 0 && creation.Client == 0 &&
            packet.AsSpan().IndexOf("Copper Ore"u8) > 0, "missing mine drop item");
        return creation;
    }

    private static int Ore(WorldSnapshot world) => world.Players.Sum(player => world.Entities!.Inventories
        .Single(i => i.Id == InventoryModel.BackpackId(player.Id)).Slots.Sum(i => i?.DefinitionId == "ore" ? i.Quantity : 0));

    public static async Task Run()
    {
        var world = LobbySnapshot.NewFarm();
        int before = Ore(world);
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        foreach (long id in new[] { 1L, 2L })
        {
            lan.Send(id, WorldProtocolTests.Warp(id, "Mine", 23, 10, 36));
            await lan.Expect(id, 3, skipOthers: true);
            lan.Send(id, WorldProtocolTests.Warp(id, Floor, 6, 6, 36));
            await lan.Expect(id, 3, skipOthers: true);
        }
        // The second viewer must receive the first strike in the same root
        // before sending the finishing blow and observing shared loot.
        lan.Send(1, Hit(1, false));
        var impact = await lan.Expect(2, 6, LobbyProtocol.HostId, true);
        Check(impact.AsSpan().IndexOf(LobbyProtocol.MineKey(MineSite.First).ToByteArray()) > 0,
            "missing first mine impact");
        lan.Send(2, Hit(2, true));
        await Until(async () => (await engine.InspectAsync()).World.Entities!.Drops.Length == 1);
        var checkpoint = (await engine.InspectAsync()).World;
        var drop = checkpoint.Entities!.Drops.Single();
        var key = Guid.ParseExact(drop.Id, "N");
        NetVersion first = Added(await Debris(lan, 1), key);
        NetVersion second = Added(await Debris(lan, 2), key);
        var distant = Remove(1, key, first, new(first.Host, 2));
        Check(LobbyProtocol.ReadMineDrop(distant, 1, Floor)?.Key == key &&
            LobbyProtocol.ReadMineDrop(distant, 2, Floor) == null &&
            LobbyProtocol.ReadMineDrop(distant, 1, MineSite.Second.LocationId) == null &&
            DropDelta.Read(distant, 1) == null, "mine drop sender or floor");
        for (int n = 0; n < distant.Length; n++)
            Check(LobbyProtocol.ReadMineDrop(distant.AsSpan(0, n), 1, Floor) == null, "truncated mine drop");
        lan.Send(1, distant);
        var replacement = Added(await Debris(lan, 1), key);
        Check(replacement.Host > first.Host && (await engine.InspectAsync()).World.Entities!.Drops.Single() == drop,
            "distant mine pickup not restored");

        // In reach for manual pickup, but outside the movement collection radius.
        lan.Send(1, CabinTests.Move(10, 10, 5, 1));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1).Position.Y == 5);
        lan.Send(1, Remove(1, key, first, new(replacement.Host, 3)));
        lan.Send(1, CabinTests.Move(11, 10, 5.125f, 1));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1).Position.Y == 5.125);
        Check((await engine.InspectAsync()).World.Entities!.Drops.Single() == drop, "accepted an obsolete creation");
        lan.Send(1, Remove(1, key, replacement, new(replacement.Host, 4)));
        var deleted = await Debris(lan, 2);
        Check(LobbyProtocol.ReadMineDrop(deleted, LobbyProtocol.HostId, Floor) is { Item: null } change &&
            change.Creation == second && change.Key == key, "peer kept collected mine loot");
        lan.Send(2, Remove(2, key, second, new(second.Host, 5)));
        lan.Send(2, CabinTests.Move(10, 10, 6, 2));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 2).Position.Y == 6);
        var final = (await engine.InspectAsync()).World;
        Check(final.Entities!.Drops.IsEmpty && Ore(final) == before + 1, "duplicated mine drop");
        InitialWorld.Validate(final);

        // A map replacement carries existing loot with an empty creation clock.
        // Walk onto the restored stack without sending a predicted removal.
        var loaded = checkpoint with { Players = world.Players };
        await using var reloaded = await ServerEngine.CreateAsync(new Store(), initialWorld: loaded);
        await using var next = new LanFixture(reloaded);
        await next.Join(1);
        next.Send(1, WorldProtocolTests.Warp(1, "Mine", 23, 10, 36));
        await next.Expect(1, 3, skipOthers: true);
        next.Send(1, WorldProtocolTests.Warp(1, Floor, 6, 6, 36));
        var map = await next.Expect(1, 3, skipOthers: true);
        Check(map.AsSpan().IndexOf(key.ToByteArray()) > 0, "mine stack absent on entry");
        // A predicted client-side stack must never introduce a second reward.
        var fake = Guid.NewGuid();
        var extra = LobbyProtocol.MineDropUpdate(Floor, fake, drop with
            { Id = fake.ToString("N"), DroppedByPlayerId = 1 }, new(0, 1), new(0, 1));
        BitConverter.GetBytes(1L).CopyTo(extra, 1);
        next.Send(1, extra);
        var cancelled = await Debris(next, 1);
        Check(LobbyProtocol.ReadMineDrop(cancelled, LobbyProtocol.HostId, Floor)?.Key == fake &&
            (await reloaded.InspectAsync()).World.Entities!.Drops.Single() == drop, "client minted ore");
        next.Send(1, CabinTests.Move(10, 10, 6, 1));
        var removed = await Debris(next, 1);
        Check(LobbyProtocol.ReadMineDrop(removed, LobbyProtocol.HostId, Floor) is { Item: null } pickup &&
            pickup.Creation == default && pickup.Key == key && Ore((await reloaded.InspectAsync()).World) == before + 1,
            "restored mine stack was not collected by movement");
        Console.WriteLine("PASS mine drop shared spawn, distance, fresh creation, pickup and removal across two peers");
    }
}
