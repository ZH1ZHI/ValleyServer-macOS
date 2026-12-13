using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class BundleNetworkTests
{
    private static byte[] Note(long player, uint tick, bool acquire = true, int room = 1, uint host = 0) => LobbyProtocol.Frame(6, w =>
    {
        w.Write(false); w.Write("CommunityCenter");
        w.Root(new(host, tick), f =>
        {
            f.Fields(60, 53 + room); f.Fields(2, acquire ? 1 : 0);
            if (acquire) { f.Write((byte)1); f.Write(0u); }
            f.Write(acquire ? player : -1L);
        });
    }, player);

    private static byte[] Offer(uint tick, int slot) => LobbyProtocol.Frame(12, w =>
        w.Root(new(0, tick), f =>
        {
            f.Fields(NetSchema.World, 23);
            f.Edit(NetEdit.Update, default, k => k.Write(17), values =>
            {
                int[] changed = slot == 3 ? Enumerable.Range(3, 9).ToArray() : [slot];
                values.Fields(12, changed);
                foreach (int _ in changed) values.Write(true);
            });
        }), 1);

    private static async Task ForcedOvernight(WorldSnapshot initial)
    {
        var late = initial with { Calendar = initial.Calendar with { TimeOfDay = 2550 } };
        var tick = TimeSpan.FromSeconds(30);
        await using var engine = await ServerEngine.CreateAsync(new Store(), new ServerOptions { TimePerTenMinutes = tick }, late);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await RetailTests.Enter(lan, 1, "Town", 53, 22);
        await RetailTests.Enter(lan, 1, "CommunityCenter", 14, 24);
        lan.Send(1, Note(1, 1));
        await Owner(lan, 1, 1);

        // A passout can close the menu without sending the usual release.
        // Keep the original owner online and in the cabin through the next claim.
        await engine.AdvanceClockAsync(tick);
        await lan.Expect(1, 29, LobbyProtocol.HostId, true);
        await lan.Expect(1, 30, LobbyProtocol.HostId);
        await lan.Expect(1, 14, LobbyProtocol.HostId);
        lan.Send(1, LobbyProtocol.Barrier("start", 1));
        await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        await OvernightTests.FinishAlone(lan);
        await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        await lan.Join(2);
        await RetailTests.Enter(lan, 2, "Town", 53, 22);
        await RetailTests.Enter(lan, 2, "CommunityCenter", 14, 24);
        var view = await engine.InspectAsync();
        Check(view.World.Calendar.DayId == late.Calendar.DayId + 1 &&
            view.OnlinePlayers.Single(p => p.PlayerId == 1).LocationId == "Cabin", "expected forced overnight wake");
        lan.Send(2, Note(2, 1));
        await Owner(lan, 2, 2);
        Console.WriteLine("PASS passout releases an open bundle note before another player visits the next day");
    }

    private static async Task<NetVersion> Owner(LanFixture lan, long viewer, long owner, int room = 1)
    {
        var packet = await lan.Expect(viewer, 6, LobbyProtocol.HostId, true);
        var r = NetReader.Frame(packet, 6, LobbyProtocol.HostId, out _);
        Check(!r.Boolean() && r.String(32) == "CommunityCenter", "note in wrong scene");
        Check(r.Root(60, out var version).Has(53 + room) && r.Fields(2).Has(0) && r.Int64() == owner && r.End,
            $"expected room owner {owner} for viewer {viewer}");
        return version;
    }

    private static async Task ResumeAndReturn(WorldSnapshot initial)
    {
        var world = initial with
        {
            Players = initial.Players.Select(p => p with
                { ResumeLocationId = "CommunityCenter", ResumePosition = new(14, 24.25) }).ToImmutableArray()
        };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);

        async Task<uint> Refresh(long player)
        {
            var packet = await lan.Expect(player, 3, skipOthers: true);
            var r = NetReader.Frame(packet, 3, 0, out _);
            Check(!r.Boolean() && r.Byte() == 1 && r.Byte() == 2, "expected a non-activating center refresh");
            uint host = r.UInt32();
            Check(host > 0 && r.UInt32() == 0 && r.Byte() == 0 &&
                r.String(96) == "StardewValley.Locations.CommunityCenter", "generic center remained after host introduction");
            return host;
        }

        await lan.Join(1, scenes: 2);
        uint first = await Refresh(1);
        lan.Send(1, Note(1, 1, host: first));
        await Owner(lan, 1, 1);

        // Another connection already owns the note when this viewer resumes.
        await lan.Join(2, scenes: 2);
        uint second = await Refresh(2);
        var held = await Owner(lan, 2, 1);
        Check(held.Host > second && held.Client == 0, "holder not replayed on the new viewer's clock");

        await RetailTests.Enter(lan, 2, "Town", 53, 22);
        lan.Send(1, Note(1, 2, acquire: false, host: first));
        await Owner(lan, 1, -1);

        // This viewer was away for the release. A cached return must clear the
        // obsolete owner and reject any delayed request from the previous root.
        lan.Send(2, WorldProtocolTests.Warp(2, "CommunityCenter", 14, 24, 32));
        uint current = await Refresh(2);
        Check(current > held.Host, "cached return reused a stale room clock");
        lan.Send(2, Note(2, 8, host: held.Host));
        lan.Send(2, Note(2, 1, host: current));
        var claimed = await Owner(lan, 2, 2);
        Check(claimed.Host > current && claimed.Client == 1, "accepted an old request after the cached return");
        await Owner(lan, 1, 2);
        Console.WriteLine("PASS center rejoin and cached return restore the typed map, live owner and fresh lock clock");
    }

    public static async Task Run()
    {
        var initial = LobbySnapshot.NewFarm();
        var original = RetailTests.Bag(initial);
        var world = RetailTests.WithBag(initial, original with
        {
            Slots = original.Slots.SetItem(8, new("wood", 99)).SetItem(9, new("wood", 99))
                .SetItem(10, new("stone", 99)).SetItem(11, new("cc-709", 10))
        }) with
        {
            Revision = 4, Calendar = new(1, 0, 2, 1000), Shop = ShopState.Fresh(2),
            Conditions = DailyConditions.Create(initial.WorldId, 2),
            TeamFlags = initial.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "fixture")),
            Restoration = initial.Restoration with
            {
                Version = 4, ScrollDays = initial.Restoration.ScrollDays.Add(1, 1).Add(2, 1), Readers = [1, 2]
            }
        };
        await ResumeAndReturn(world);
        await ForcedOvernight(world);
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        foreach (long player in new long[] { 1, 2 })
        {
            await RetailTests.Enter(lan, player, "Town", 53, 22);
            await RetailTests.Enter(lan, player, "CommunityCenter", 14, 24);
        }

        lan.Send(1, Note(1, 1));
        await Owner(lan, 1, 1); await Owner(lan, 2, 1);
        lan.Send(2, Note(2, 1));
        await Owner(lan, 2, 1);

        // Slot zero contains only ten wood. Do not lose it, advance progress
        // or lock out later valid contributions in this same menu.
        lan.Send(1, Offer(1, 0));
        lan.Send(1, BackpackProtocolTests.Layout(1, new(10, 1), new() { [0] = null }));
        var repair = NetReader.Frame(await lan.Expect(1, 0, LobbyProtocol.HostId, true), 0, LobbyProtocol.HostId, out _);
        Check(repair.Int64() == 1, "wrong correction recipient");
        Check(repair.Root(NetSchema.Farmer, out var ack).Has(39), "partial donation not corrected");
        var rejected = (await engine.InspectAsync()).World;
        Check(rejected.Restoration.Slots.IsEmpty && RetailTests.Bag(rejected).Slots[0] == original.Slots[0],
            "insufficient wood was consumed");
        for (int i = 0; i < 4; i++)
        {
            var withdrawal = BackpackProtocolTests.Layout(1, new((uint)(11 + i), ack.Client), new() { [8 + i] = null });
            var bit = Offer((uint)(2 + i), i);
            lan.Send(1, i % 2 == 0 ? withdrawal : bit);
            lan.Send(1, i % 2 == 0 ? bit : withdrawal);
            await Until(async () => (await engine.InspectAsync()).World.Restoration.Slots
                .GetValueOrDefault(17, []).Length == i + 1);
            var peer = await lan.Expect(2, 12, LobbyProtocol.HostId, true);
            var r = NetReader.Frame(peer, 12, LobbyProtocol.HostId, out _);
            Check(r.Root(NetSchema.World, out var clock).Has(23) && clock.Client == 0,
                "peer inherited another player's acknowledgement");
            var progress = (await engine.InspectAsync()).World.Restoration;
            Check(peer.SequenceEqual(LobbyProtocol.BundleProgress(clock, StandardBundles.Find(17)!, progress)) &&
                progress.Slots[17].SequenceEqual(Enumerable.Range(0, i + 1)), "peer progress mismatch");
        }
        var after = (await engine.InspectAsync()).World;
        Check(after.Restoration.Completed(17) && after.ItemFlows!.Select(flow => flow.Item.Quantity)
            .SequenceEqual([99, 99, 99, 10]), "wrong number of donated items");
        // A bystander's animation cannot free player one's note. The real
        // owner's combined release must let the next reader open it in place.
        lan.Send(2, BundleTests.Completion(2, 2));
        lan.Send(2, Note(2, 3));
        await Owner(lan, 2, 1);
        var completion = BundleTests.Completion(1, 2);
        lan.Send(1, completion);
        await Owner(lan, 2, -1);
        lan.Send(2, Note(2, 4));
        await Owner(lan, 2, 2);
        await Owner(lan, 1, -1);
        await Owner(lan, 1, 2);
        lan.Send(1, completion);
        lan.Send(1, Note(1, 3));
        await Owner(lan, 1, 2);
        var unchanged = (await engine.InspectAsync()).World;
        Check(unchanged.Restoration.Version == after.Restoration.Version &&
            unchanged.ItemFlows!.SequenceEqual(after.ItemFlows!), "animation changed progress or inventory");
        Console.WriteLine("PASS concurrent room ownership, refusal, four consecutive deposits, peer progress and release");
    }

    private static async Task Bulletin(WorldSnapshot world)
    {
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await RetailTests.Enter(lan, 1, "Town", 53, 22);
        await RetailTests.Enter(lan, 1, "CommunityCenter", 46, 14);
        lan.Send(1, Note(1, 1, room: 5));
        var denied = await Owner(lan, 1, LobbyProtocol.HostId, 5);
        lan.Send(1, CabinTests.Move(1, 46, 13.25f, 1));
        lan.Send(1, Note(1, 2, room: 5, host: denied.Host));
        await Owner(lan, 1, 1, 5);
        Console.WriteLine("PASS bulletin board unlocked from the aisle, denied one tile farther away");
    }

    public static async Task Vault()
    {
        foreach (var mode in new[] { WalletMode.Shared, WalletMode.Separate })
        {
            var farm = RetailTests.Farm(50000, mode);
            var slots = StandardBundles.All.Where(b => b.Id is >= 13 and <= 16)
                .ToImmutableDictionary(b => b.Id, b => Enumerable.Range(0, b.Needed).ToImmutableArray());
            var world = farm with
            {
                Revision = 20, Calendar = new(1, 0, 2, 1000), Shop = ShopState.Fresh(2),
                Conditions = DailyConditions.Create(farm.WorldId, 2),
                TeamFlags = farm.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "fixture")),
                Restoration = farm.Restoration with
                {
                    Version = 2 + slots.Values.Sum(v => v.Length), Slots = slots,
                    ScrollDays = farm.Restoration.ScrollDays.Add(1, 1), Readers = [1]
                }
            };
            if (mode == WalletMode.Shared) await Bulletin(world);
            await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
            await using var lan = new LanFixture(engine);
            await lan.Join(1);
            await RetailTests.Enter(lan, 1, "Town", 53, 22);
            await RetailTests.Enter(lan, 1, "CommunityCenter", 55, 7);
            lan.Send(1, Note(1, 1, room: 4));
            await lan.Expect(1, 6, LobbyProtocol.HostId, true);

            uint sequence = 0;
            async Task Pay(int id, int price, long expected)
            {
                var version = new NetVersion(0, ++sequence);
                var debit = LobbyProtocol.Frame(13, w => w.Root(version, f =>
                {
                    if (mode == WalletMode.Shared) { f.Fields(NetSchema.Team, 0); f.Write(-price); }
                    else
                    {
                        f.Fields(NetSchema.Team, 17);
                        f.Edit(NetEdit.Update, default, k => k.Write(1L), entry =>
                        {
                            entry.Write(false);
                            entry.Block(v => v.Write(-price));
                        });
                    }
                }), 1);
                var bit = LobbyProtocol.Frame(12, w => w.Root(version, f =>
                {
                    f.Fields(NetSchema.World, 23);
                    f.Edit(NetEdit.Update, default, k => k.Write(id),
                        v => { v.Fields(3, 0); v.Write(true); });
                }), 1);
                lan.Send(1, sequence % 2 == 0 ? debit : bit);
                lan.Send(1, sequence % 2 == 0 ? bit : debit);
                var result = await lan.Expect(1, 12, LobbyProtocol.HostId, true);
                var r = NetReader.Frame(result, 12, LobbyProtocol.HostId, out _);
                Check(r.Root(NetSchema.World, out var clock).Has(23) && clock.Client == sequence, "vault acknowledgement");
                var current = (await engine.InspectAsync()).World;
                Check(current.Wallet.Balance(1) == expected && current.Wallet.Balance(2) ==
                    (mode == WalletMode.Shared ? expected : 50000), "wrong vault charge or wallet");
                Check(result.SequenceEqual(LobbyProtocol.BundleProgress(clock, StandardBundles.Find(id)!,
                    current.Restoration)), "client projection differs from the vault");
            }
            await Pay(23, 5000, 50000); // Mismatched debit.
            await Pay(23, 2500, 47500);
            await Pay(23, 2500, 47500); // Duplicate contribution.
            await Pay(24, 5000, 42500);
            await Pay(25, 10000, 32500);
            await Pay(26, 25000, 7500);
            var final = (await engine.InspectAsync()).World;
            Check(final.Restoration.RoomComplete(4) && !final.Restoration.BusReady &&
                final.Wallet.Version == world.Wallet.Version + 4, "premature repair or repeat charge");
            await lan.Expect(1, 6, LobbyProtocol.HostId, true);
            var released = await lan.Expect(1, 6, LobbyProtocol.HostId, true);
            Check(CenterLock.Read(released, LobbyProtocol.HostId) is { Room: 4, Acquire: false }, "vault stayed locked");
        }
        Console.WriteLine("PASS four Vault payments, duplicate and price refusal, shared and personal accounts, lock release");
    }
}
