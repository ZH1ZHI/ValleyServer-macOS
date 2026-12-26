using ValleyServer.Standalone;
using static FarmFixture;

static partial class RestorationTests
{
    public static async Task ArtisanOfferings()
    {
        foreach (string raw in new[] { "613", "454" })
        {
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: Readable());
            var p = await JoinFarm(e);
            long epoch = await Enter(e, p);
            foreach (int id in new[] { 13, 14, 15, 16 })
                for (int i = 0; i < StandardBundles.Find(id)!.Needed; i++) await Deposit(e, p, id, i, epoch);
            await Grant(e, 8, "wine-" + raw);
            await Grant(e, 9, "jelly-" + raw);
            var w = await Snapshot(e);
            epoch = await Enter(e, p, 0);
            await Host(e.DonateAsync(p, epoch, 5, 5, 8, Backpack(w).Version, w.Restoration.Version), ErrorCode.IncompatibleStack);
            await Host(e.DonateAsync(p, epoch, 5, 5, 9, Backpack(w).Version, w.Restoration.Version));
            epoch = await Enter(e, p, 5);
            w = await Snapshot(e);
            await Host(e.DonateAsync(p, epoch, 33, 1, 8, Backpack(w).Version, w.Restoration.Version));
            var final = await Snapshot(e);
            Require(final.Restoration.Slots[5].Single() == 5 && final.Restoration.Slots[33].Single() == 1 &&
                Backpack(final).Slots[8] == null && Backpack(final).Slots[9] == null, "flavoured offering identity");
            InitialWorld.Validate(final);
        }
    }
}
