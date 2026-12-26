using System;
using System.Linq;
using Microsoft.Xna.Framework;

internal sealed partial class Pair
{
    private sealed partial class ForageWalk
    {
        private static readonly Stop Hardwood = new("Woods", 54, 14, 709, -16, 3, 2, 0, Units: 10);
        private static readonly Stop Morel = new("Woods", 52, 16, 257, -81, 8, 1, 0);
        private static readonly Stop RedMushroom = new("Woods", 53, 13, 420, -81, 3, 1, 0);
        private static readonly Stop CaveCarrot = new("Mine", 17, 10, 78, -81, 2, 2, 0);
        private static readonly Stop Coconut = new("Desert", 16, 31, 88, -79, 0, 1, 0);
        private static readonly Stop Cactus = new("Desert", 20, 31, 90, -79, 1, 2, 0);
        private static readonly Stop Lumber = new("Farm", 56, 20, 388, -16, 0, 1, 0, Units: 99);
        private static readonly Stop Stone = new("Farm", 57, 20, 390, -16, 2, 2, 1, Units: 99);

        private void Pick(Stop stop, int amount = 1) =>
            Gather(stop.Player == 1 ? a : b, WithSlot(stop), amount);

        // The host corrects the client's one-item prediction for loose wood
        // and stone. Revisit occupied sites only after a real overnight vote.
        internal void MaterialsDay(int day)
        {
            if (day < 15) Pick(Lumber, 5);
            if (day < 13) Pick(Stone, 3);
            if (day < 5)
            {
                Go("Forest");
                Go("Woods");
                Pick(Hardwood, 2);
                if (day == 0) Pick(Morel);
                Go("Forest");
                Go("Farm");
            }
            Go("BusStop");
            Pick(Lumber with { Map = "BusStop", X = 13, Y = 23 }, 3);
            if (day == 15) return;
            if (day == 7)
            {
                // Ordinary wood stacks are capped at 99. Submit the first
                // stack before the next pickup, which begins the second.
                Go("Town");
                var first = WithSlot(Lumber);
                Require(a.Actor.Items[first.Slot].Stack == 99, "first wood stack");
                Donate(17, 1, new[] { first });
                Require(a.Actor.Items[first.Slot] == null, "first wood payment");
                Go("BusStop");
            }
            Go("Farm");
            Go("Backwoods");
            Pick(Lumber with { Map = "Backwoods", X = 15, Y = 36 }, 5);
            if (day < 11)
            {
                Go("Mountain");
                Pick(Stone with { Map = "Mountain", X = 16, Y = 37 }, 5);
                if (day == 0)
                {
                    Go("Mine");
                    Pick(CaveCarrot);
                    Go("Mountain");
                }
                Go("Backwoods");
            }
            Go("Farm");
            Go("Cabin");
            Rest(changes: a.Map.terrainFeatures.Any() ? 0 : day < 13 ? 2 : 1);
            foreach (var who in new[] { a, b })
                Require(who.Map.objects[new Vector2(56, 20)].Stack == 5 &&
                    who.Map.objects[new Vector2(57, 20)].Stack == 3, "overnight farm resources");
            Go("Farm");
        }

        internal void CheckWoods(bool resume)
        {
            if (!resume)
            {
                Go("Forest");
                Go("Woods");
                Pick(Hardwood, 2);
            }
            foreach (var player in new[] { a, b })
            {
                var area = player.outside.Value;
                Require(area.Name == "Woods" && player.host.Value.stats.DaysPlayed == 2 &&
                    !area.objects.ContainsKey(new Vector2(54, 14)) &&
                    area.objects[new Vector2(52, 16)].QualifiedItemId == Morel.Id &&
                    !area.objects.ContainsKey(new Vector2(53, 13)), "daily woods refresh");
            }
            foreach (var (stop, count) in new[] { (Morel, 1), (Hardwood, 4), (Lumber, 13), (Stone, 13), (CaveCarrot, 1) })
                Require((stop.Player == 1 ? a : b).Actor.Items.Single(i => i?.QualifiedItemId == stop.Id).Stack == count,
                    "materials on rejoin " + stop.Id);
        }

        internal void DesertFunds()
        {
            VerifyProduce();
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
            // Four parsnip nights already put us at day 341. Start collecting
            // today so the five days of gathering still pay out before the bus trip.
            Earn(5);
            VerifyBusProgress(1154);
        }

        internal void DesertHarvest()
        {
            VerifyBusProgress(1154);
            RoundTrip(() => { Pick(Coconut); Pick(Cactus); });
            VerifyBusProgress(154);
            Go("Town");
            Donate(19, 1, new[] { WithSlot(Coconut), WithSlot(Cactus) });
        }

        internal void Construction()
        {
            bool desert = a.world.Value.Bundles[19][0];
            Go("BusStop");
            Go("Farm");
            // Avoid arriving in town on the spring festival day.
            if (a.host.Value.stats.DaysPlayed == 6)
            {
                Go("Cabin");
                Rest();
                Go("Farm");
            }
            // 15 x (5 + 5) + 16 x 3 wood. The second farmhand still
            // has five stones and collects 13 x 3 + 11 x 5 more.
            for (int day = 0; day < 16; day++) MaterialsDay(day);
            Go("Town");
            var wood = WithSlot(Lumber);
            Require(a.Actor.Items[wood.Slot].Stack == 99 && b.Actor.Items[1].Stack == 99 &&
                b.Actor.Items[WithSlot(Hardwood).Slot].Stack == 10, "construction totals");
            Donate(17, 1, new[] { wood with { Ingredient = 1 }, WithSlot(Stone), WithSlot(Hardwood) });
            Donate(19, 1, new[] { WithSlot(Morel), WithSlot(CaveCarrot) });
            CheckMaterials(desert);
        }

        internal void CheckMaterials(bool desert)
        {
            foreach (var p in new[] { a, b })
            {
                var exotics = p.world.Value.Bundles[19];
                Require(p.world.Value.Bundles[17].All(bit => bit) &&
                    exotics.Count(bit => bit) == (desert ? 4 : 2) && exotics[0] == desert &&
                    exotics[1] == desert && exotics[2] && exotics[8] &&
                    !p.host.Value.mailReceived.Contains("ccCraftsRoom") &&
                    p.Actor.Items.All(i => i == null || i.QualifiedItemId is not
                        ("(O)388" or "(O)709" or "(O)78" or "(O)257" or "(O)88" or "(O)90")) &&
                    (p == a ? p.Actor.Items[1].Stack == 5 : p.Actor.Items[1] == null),
                    "construction or exotic progress");
            }
        }

        internal void FinishCrafts()
        {
            CheckMaterials(true);
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
            while (a.host.Value.stats.DaysPlayed < 365) Rest();
            Go("Farm");
            Go("Forest");
            Go("Woods");
            Require(!here.objects.ContainsKey(new Vector2(52, 16)), "spring morel out of season");
            Pick(RedMushroom);
            Go("Forest");
            Go("Town");
            Donate(19, 1, new[] { WithSlot(RedMushroom) }, finishRoom: true);
            foreach (var p in new[] { a, b })
                Require(!p.host.Value.mailReceived.Contains("ccCraftsRoom"), "early room flag");
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
            Rest();
            CheckCrafts();
        }

        internal void CheckCrafts()
        {
            VerifyBusProgress(154);
            foreach (var p in new[] { a, b })
                Require(p.host.Value.stats.DaysPlayed == 366 && p.host.Value.mailReceived.Contains("ccCraftsRoom")
                    && p.Actor.mailReceived.Contains("ccCraftsRoom") && !p.Actor.hasCompletedCommunityCenter()
                    && new[] { 13, 14, 15, 16, 17, 19 }.All(i => p.world.Value.Bundles[i].All(bit => bit)),
                    "Crafts Room restoration");
        }
    }

    public static void Woods(int port, bool resume)
    {
        using var a = new Pair();
        using var b = new Pair();
        if (resume)
        {
            b.Join(port, 2, "Woods");
            a.Join(port, 1, "Woods");
        }
        else
        {
            a.Join(port, 1);
            b.Join(port, 2);
        }
        a.Peer(2);
        b.Peer(1);
        var walk = new ForageWalk(a, b, resume ? a.outside.Value : a.Map);
        if (!resume)
        {
            walk.Stow(0);
            walk.Go("Farm");
            walk.MaterialsDay(0);
        }
        walk.CheckWoods(resume);
        Console.WriteLine("PASS loopback woods, mine and construction piles" + (resume ? " after restart" : ""));
    }
}
