using ValleyServer.Standalone;
using static FarmFixture;

static partial class RestorationTests
{
    private static async Task SleepTogether(ServerEngine e, Guid[] sessions)
    {
        var w = await Snapshot(e);
        foreach (var s in sessions)
        {
            long id = (await Actor(e, s)).PlayerId;
            var p = w.Players.Single(p => p.Id == id);
            var bed = p.BedPosition!.Value;
            await Travel(e, s, p.HomeLocationId, (int)bed.X, (int)bed.Y);
            await Apply(e, new EnterBed(s, w.Calendar.DayId, (await Actor(e, s)).SleepVersion));
        }
        var check = (await e.GetSleepRosterAsync()).Check!.Id;
        foreach (var s in sessions)
            await Apply(e, new SetReady(s, check, true, (await Actor(e, s)).SleepVersion));
        Require((await Snapshot(e)).Calendar.DayId == w.Calendar.DayId + 1, "night did not commit");
    }

    private static async Task Offer(ServerEngine e, Guid[] sessions, int bundleId)
    {
        var bundle = StandardBundles.Find(bundleId)!;
        var before = (await Snapshot(e)).Restoration;
        Require(before.RoomUnlocked(bundle.Room) && !before.Completed(bundleId), $"ineligible bundle {bundleId}");
        for (int i = 0; i < bundle.Needed; i++)
        {
            int player = (bundleId + i) % 2;
            var s = sessions[player];
            long epoch = await Enter(e, s, bundle.Room);
            if (bundle.Price > 0)
            {
                var w = await Snapshot(e);
                await Host(e.DepositGoldAsync(s, epoch, bundleId, w.Wallet.Version, w.Restoration.Version));
            }
            else
            {
                // Include the last alternative when the bundle has more choices than slots.
                int index = i + bundle.Items.Length - bundle.Needed;
                var material = bundle.Items[index];
                await Grant(e, 8, StandardBundles.ItemId(material.ObjectId), material.Count, material.Minimum, player + 1);
                var w = await Snapshot(e);
                await Host(e.DonateAsync(s, epoch, bundleId, index, 8,
                    Backpack(w, player + 1).Version, w.Restoration.Version));
                Require(Backpack(await Snapshot(e), player + 1).Slots[8] == null, "incomplete debit");
            }
            foreach (var peer in sessions) await e.DrainOutboundAsync(peer);
        }
        var after = (await Snapshot(e)).Restoration;
        Require(after.Completed(bundleId) && after.CompletedCount == before.CompletedCount + 1,
            $"bundle {bundleId} not completed exactly once");
    }

    // A normal farm after the town introduction. Supplies are provided by host grant
    // commands. No reading skill, completed bundles, repairs or routes are seeded.
    public static Task Journey() => WithDisk(async store =>
    {
        var farm = Farm();
        var start = farm with
        {
            Locations = farm.Locations.Add(new("BusStop", 65, 30, false))
                .Add(new("Desert", 50, 60, false)).Add(new("IslandSouth", 43, 60, false))
        };
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: start))
        {
            Guid[] sessions = [await JoinFarm(e), await JoinFarm(e, 2)];
            Require(start.Restoration.Version == 0 && start.TeamFlags.Keys.SequenceEqual([TravelProgress.Center]),
                "unexpected project or route data");
            foreach (var s in sessions) await Host(e.InspectScrollAsync(s, await Enter(e, s)));
            await SleepTogether(e, sessions);
            foreach (var s in sessions)
            {
                await Travel(e, s, "Forest");
                await Travel(e, s, "WizardHouse", 8, 24);
                await Host(e.LearnScrollAsync(s, (await Actor(e, s)).MovementEpoch));
            }
            int[] first = [13, 0, 20, 31];
            for (int done = 0; done < first.Length; done++)
            {
                var state = (await Snapshot(e)).Restoration;
                Require(state.RoomUnlocked(1) && state.RoomUnlocked(0) == (done >= 1) &&
                    state.RoomUnlocked(2) == (done >= 1) && state.RoomUnlocked(3) == (done >= 2) &&
                    state.RoomUnlocked(5) == (done >= 3) && !state.RoomUnlocked(4), "premature room unlock");
                await Offer(e, sessions, first[done]);
            }
            await Host(e.SetWalletModeAsync(new(WalletMode.Separate, (await Snapshot(e)).Wallet.Version)));
            await Credit(e, 30500);
            await Credit(e, 14000, 2);
            foreach (int id in new[] { 23, 24, 25, 26 }) await Offer(e, sessions, id);
            var w = await Snapshot(e);
            Require(!w.Restoration.BusReady && w.Wallet.Balance(1) == 500 && w.Wallet.Balance(2) == 1500,
                "wrong vault charges or premature repair");
            await SleepTogether(e, sessions);
            await e.ShutdownAsync();
        }
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var second = await JoinFarm(e, 2);
            Guid[] sessions = [await JoinFarm(e), second];
            var w = await Snapshot(e);
            Require(w.Restoration.BusReady && !w.Restoration.BoatInvitation && w.Restoration.CompletedCount == 8,
                "missing overnight bus or early ship");
            foreach (var b in StandardBundles.All)
                if (!w.Restoration.Completed(b.Id)) await Offer(e, sessions, b.Id);
            var state = (await Snapshot(e)).Restoration;
            Require(state.CompletedCount == 30 && state.Slots.Values.Sum(s => s.Length) == 110 &&
                !state.BoatInvitation, "missing offering or premature invitation");
            await SleepTogether(e, sessions);
            Require((await Snapshot(e)).Restoration.BoatInvitation, "all six rooms must enable the dock");
            foreach (var s in sessions) await Travel(e, s, "FishShop", 4, 4);
            foreach (var (player, part, amount) in new[] { (1, 709, 200), (2, 787, 5), (1, 337, 5) })
            {
                var s = sessions[player - 1];
                var at = StandardBundles.BoatPart(part);
                await Travel(e, s, "BoatTunnel", (int)at.X, (int)at.Y + 1);
                await Grant(e, 8, StandardBundles.ItemId(part), amount, id: player);
                w = await Snapshot(e);
                await Host(e.RepairBoatAsync(s, (await Actor(e, s)).MovementEpoch, part, Backpack(w, player).Version,
                    w.Restoration.Version));
                Require(Backpack(await Snapshot(e), player).Slots[8] == null, "ship material left in pack");
            }
            Require(!(await Snapshot(e)).Restoration.FerryReady, "premature passage");
            await SleepTogether(e, sessions);
            await e.ShutdownAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var sailor = await JoinFarm(restored, 2);
        var rider = await JoinFarm(restored);
        var saved = await Snapshot(restored);
        InitialWorld.Validate(saved);
        Require(saved.WorldId == start.WorldId && saved.Calendar.DayId == start.Calendar.DayId + 4 &&
            saved.Restoration.CompletedCount == 30 && saved.Restoration.RestoredRooms.Count == 6 &&
            saved.Restoration.Repairs.SetEquals([709, 787, 337]) && saved.Restoration.FerryReady &&
            saved.TeamFlags[TravelProgress.Bus].Value == TravelProgress.Enabled &&
            saved.TeamFlags[TravelProgress.Ferry].Value == TravelProgress.Enabled, "travel state lost");
        Require(saved.ItemFlows!.Count(f => f.Kind == ItemFlowKind.Consume) == 109, "wrong number of material costs");
        foreach (long player in new[] { 1L, 2L })
        {
            Require(saved.Restoration.CanRead(player) && saved.Wallet.Balance(player) == (player == 1 ? 500 : 1500) &&
                Backpack(saved, player).Slots.SequenceEqual(Backpack(start, player).Slots), "player state lost or duplicated");
        }
        // Use the routes this very save earned. No ticket, repair or access
        // flags are injected at either restart.
        for (int step = 0; step < 24; step++) await restored.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        Require((await Snapshot(restored)).Calendar.TimeOfDay == 1000, "expected opening time");
        await Travel(restored, rider, "BusStop", 17, 12);
        await Travel(restored, sailor, "FishShop");
        await Travel(restored, sailor, "BoatTunnel", 4, 10);
        async Task Ride(Guid id, PassengerRoute route)
        {
            var actor = await Actor(restored, id);
            await Host(restored.RideAsync(id, actor.MovementEpoch, route));
            var arrived = await Actor(restored, id);
            Require(arrived.LocationId == route.Destination && arrived.Position == route.Landing, "incorrect landing");
        }
        await Ride(rider, PassengerRoute.Bus);
        Require((await Actor(restored, sailor)).LocationId == "BoatTunnel", "rider moved peer");
        await Ride(sailor, PassengerRoute.Ferry);
        Require((await Actor(restored, rider)).LocationId == "Desert", "sailor moved peer");
        await Walk(restored, rider, new(18, 27.25));
        await Ride(rider, PassengerRoute.BusReturn);
        await Walk(restored, sailor, new(19, 43.25));
        await Ride(sailor, PassengerRoute.FerryReturn);
        var home = await Snapshot(restored);
        Require(home.Wallet.Balance(1) == 0 && home.Wallet.Balance(2) == 500 &&
            home.Restoration.BoatPassengers.SetEquals([2L]), "wrong fares or first crossing");
        InitialWorld.Validate(home);
        Console.WriteLine("RESTORATION two players, 30 bundles, 106 item offerings, 42500g, 3 repairs, 4 nights, 2 reloads, bus and ferry round trips");
    });
}
