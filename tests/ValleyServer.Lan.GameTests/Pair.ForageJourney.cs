using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;

internal sealed partial class Pair
{
    // Exercise the stock map objects in a brand-new two-player world. Movement
    // follows the installed map layers and uses the exits sent by the host.
    // This does not run the graphical game loop or its cutscenes.
    private sealed partial class ForageWalk
    {
        private readonly Pair a, b;
        private GameLocation here;
        private Vector2 Tile(Pair who) => (who == a ? b : a).peer.Value.Position / 64;

        internal ForageWalk(Pair a, Pair b, GameLocation start)
        {
            this.a = a;
            this.b = b;
            here = start;
        }

        private void Approach(Pair who, int x, int y, int reach)
        {
            // The cabin resolves its current resident through the local
            // farmer roster when the installed map first loads.
            if (here.Name == "Cabin") who.Activate();
            var ground = here.Map.GetLayer("Back");
            var buildings = here.Map.GetLayer("Buildings");
            bool Open(Point p)
            {
                if (p.X < 0 || p.Y < 0 || p.X >= ground.LayerWidth || p.Y >= ground.LayerHeight ||
                    ground.Tiles[p.X, p.Y] == null || here.objects.ContainsKey(new Vector2(p.X, p.Y))) return false;
                // The movable gangway covers water on the static map. Its
                // southern end is also the ferry's normal return position.
                if (here.Name == "BoatTunnel" && p.X == 6 && p.Y == 9) return true;
                // The bridge to the mine has a passable deck over water.
                if (buildings.Tiles[p.X, p.Y] != null ?
                    here.doesTileHaveProperty(p.X, p.Y, "Passable", "Buildings") == null :
                    here.doesTileHaveProperty(p.X, p.Y, "Water", "Back") != null) return false;
                return here != a.Map || !a.Map.buildings.Any(building => building.occupiesTile(new Vector2(p.X, p.Y)));
            }

            var start = Tile(who);
            Point first = new((int)start.X, (int)start.Y);
            var previous = new Dictionary<Point, Point> { [first] = first };
            var pending = new Queue<Point>();
            pending.Enqueue(first);
            Point next;
            while (true)
            {
                Require(pending.Count > 0, $"no route in {here.Name} from {first} to {x},{y}");
                next = pending.Dequeue();
                if (Math.Abs(next.X - x) + Math.Abs(next.Y - y) <= reach) break;
                foreach (var step in new[] { new Point(1, 0), new Point(0, 1), new Point(-1, 0), new Point(0, -1) })
                {
                    var to = new Point(next.X + step.X, next.Y + step.Y);
                    if (previous.ContainsKey(to) || !Open(to)) continue;
                    previous.Add(to, next);
                    pending.Enqueue(to);
                }
            }
            var route = new List<Point>();
            for (; next != first; next = previous[next]) route.Add(next);
            route.Reverse();
            who.Actor.Position = start * 64;
            who.owner.MarkClean();
            who.owner.TickTree();
            // Send at most four tiles of a straight unobstructed run per edit.
            Point at = first;
            for (int i = 0; i < route.Count; i++)
            {
                var delta = new Point(route[i].X - at.X, route[i].Y - at.Y);
                // Keep the first step after a bus ride distinct from the
                // moving vehicle's off-screen position and temporary warp.
                int limit = i == 0 && (here.Name == "Desert" && first == new Point(18, 28) ||
                    here.Name == "BusStop" && first == new Point(22, 10)) ? 1 : 4;
                for (int run = 1; run < limit && i + 1 < route.Count &&
                     route[i + 1].X - route[i].X == delta.X && route[i + 1].Y - route[i].Y == delta.Y; run++) i++;
                at = route[i];
                float landingOffset = start.Y - first.Y;
                who.Walk(at.X, at.Y + landingOffset, who == a ? b : a);
            }
        }

        internal void Go(string destination, bool opening = false)
        {
            bool cabin = destination == "Cabin";
            bool load = !cabin && destination != "Farm";
            var exit = here.warps.FirstOrDefault(w => w.TargetName == destination);
            var (x, y, tx, ty) = destination switch
            {
                "Cabin" when here == a.Map => (42, 22, 3, 11),
                "WizardHouse" when here.Name == "Forest" && here.doesTileHaveProperty(5, 26, "Action", "Buildings") ==
                    "LockedDoorWarp 8 24 WizardHouse 600 2300" => (5, 26, 8, 24),
                "ScienceHouse" when here.Name == "Mountain" && here.doesTileHaveProperty(12, 25, "Action", "Buildings") ==
                    "LockedDoorWarp 6 24 ScienceHouse 900 2000" => (12, 25, 6, 24),
                "Blacksmith" when here.Name == "Town" &&
                    here.doesTileHaveProperty(94, 81, "Action", "Buildings")?.Contains("Blacksmith") == true =>
                    (94, 81, 5, 19),
                "SeedShop" when here.Name == "Town" && here.doesTileHaveProperty(43, 56, "Action", "Buildings") ==
                    "LockedDoorWarp 6 29 SeedShop 900 2100" => (43, 56, 6, 29),
                "FishShop" when here.Name == "Beach" && here.doesTileHaveProperty(30, 33, "Action", "Buildings") ==
                    "LockedDoorWarp 5 9 FishShop 900 1700" => (30, 33, 5, 9),
                "BoatTunnel" when here.Name == "FishShop" &&
                    here.doesTileHaveProperty(4, 3, "Action", "Buildings") == "WarpBoatTunnel" => (4, 3, 6, 12),
                "AnimalShop" when here.Name == "Forest" && here.doesTileHaveProperty(90, 15, "Action", "Buildings") ==
                    "LockedDoorWarp 13 19 AnimalShop 900 1800" => (90, 15, 13, 19),
                "UndergroundMine100" when here.Name == "Mine" &&
                    here.doesTileHaveProperty(17, 3, "Action", "Buildings") == "MineElevator" => (17, 3, 12, 10),
                "UndergroundMine101" when here.Name == "UndergroundMine100" &&
                    here.Map.GetLayer("Buildings").Tiles[7, 12]?.TileIndex == 173 => (7, 12, 7, 6),
                "UndergroundMine1" when here.Name == "Mine" => (23, 9, 10, 4),
                "UndergroundMine2" when here.Name == "UndergroundMine1" &&
                    here.Map.GetLayer("Buildings").Tiles[11, 6]?.TileIndex == 173 => (11, 6, 4, 5),
                "Mine" when here is StardewValley.Locations.MineShaft shaft &&
                    here.Map.GetLayer("Buildings").Tiles[(int)shaft.tileBeneathLadder.X,
                        (int)shaft.tileBeneathLadder.Y - 1]?.TileIndex == 115 =>
                    ((int)shaft.tileBeneathLadder.X, (int)shaft.tileBeneathLadder.Y - 1, 23, 8),
                _ when exit != null => (exit.X, exit.Y, exit.TargetX, exit.TargetY),
                _ => throw new InvalidOperationException("missing exit " + here.Name + " -> " + destination)
            };
            Console.WriteLine($"CHECK walk {here.Name} -> {destination} through {x},{y} landing {tx},{ty}");
            Approach(a, x, y, 1);
            Approach(b, x, y, 1);
            void Depart(Pair who)
            {
                who.Send(5, w =>
                {
                    bool descending = destination.StartsWith("UndergroundMine", StringComparison.Ordinal);
                    w.Write((short)(descending ? 6 : tx)); w.Write((short)(descending ? 6 : ty)); w.Write(destination);
                    w.Write((byte)(cabin ? 33 : load ? 36 : 32));
                });
                if (destination == "CommunityCenter") who.Activate();
                if (load) who.outside = who.ReceiveMap(true, destination);
            }
            int depth = destination.StartsWith("UndergroundMine", StringComparison.Ordinal)
                ? int.Parse(destination.Substring("UndergroundMine".Length)) : 0;
            bool aFirst = a.Actor.deepestMineLevel < depth, bFirst = b.Actor.deepestMineLevel < depth;
            Depart(a);
            if (aFirst) a.ReceiveBag();
            if (opening)
                a.Expect(4, -2, r => Require(r.ReadString() == "611439" && r.ReadBoolean() && r.ReadBoolean() &&
                    r.ReadInt32() == 2 && r.ReadInt32() == 54 && !r.ReadBoolean() && r.ReadString() == "Town",
                    "town introduction"));
            b.PeerEdit(1);
            Depart(b);
            b.PeerEdit(1);
            if (bFirst) b.ReceiveBag();
            a.PeerEdit(2);
            if (depth > 0)
                Require(a.Actor.deepestMineLevel >= depth && b.Actor.deepestMineLevel >= depth, "personal mine progress");
            here = load ? a.outside.Value : cabin ? a.Home : a.Map;
            Require(Tile(a) == new Vector2(tx, ty + (cabin ? 0 : 0.25f)) && Tile(b) == Tile(a),
                "unexpected landing " + destination);
        }

        internal void Rest(bool shipped = false, int changes = 0)
        {
            int day = (int)a.host.Value.stats.DaysPlayed;
            Require(here == a.Home && day == b.host.Value.stats.DaysPlayed, "synchronized cabin night");
            Approach(a, 5, 7, 0);
            Approach(b, 9, 7, 0);
            Settle(new[] { a, b }, null, shipped, extraObjects: changes, day: day + 1, sharedBin: shipped,
                morningSoil: changes == 0 && a.Map.terrainFeatures.Any());
            Console.WriteLine($"MORNING {day + 1}");
        }

        private void WaitForTime(int earliest, int latest)
        {
            foreach (var p in new[] { a, b })
            {
                var clock = p.WorldField<Netcode.NetInt>("timeOfDay");
                while (clock.Value < earliest)
                {
                    int before = clock.Value;
                    p.Expect(12, -2, p.world.Read, 15000);
                    for (int i = 0; i < 20; i++) p.world.TickTree();
                    Require(clock.Value > before, "clock did not advance");
                }
                Require(clock.Value <= latest, "missed travel window");
            }
        }

        internal void Opening()
        {
            // The owner of the cutscene returns its completion packet. The
            // graphical sequence itself is outside the managed test runner.
            Go("Farm");
            Go("BusStop");
            WaitForTime(800, 1300);
            Require(!a.host.Value.eventsSeen.Contains("611439") && !b.host.Value.eventsSeen.Contains("611439"),
                "introduction already completed");
            Go("Town", opening: true);
            a.Send(33, w => { w.Write((byte)0); w.Write("Town"); w.Write(false); w.Write("611439"); });
            foreach (var p in new[] { a, b })
            {
                p.Expect(0, -2, r => { Require(r.ReadInt64() == -2, "host profile"); p.host.Read(r); });
                for (int i = 0; i < 20; i++) p.host.TickTree();
                Require(p.host.Value.eventsSeen.Contains("611439"), "town introduction was not shared");
            }
        }

        private void Note(Pair who, Action<JunimoNoteMenu> action, int room = 1)
        {
            var (x, y) = room switch
            {
                0 => (14, 5), 1 => (14, 23), 2 => (40, 10), 3 => (63, 14), 4 => (55, 6), 5 => (46, 12),
                _ => throw new ArgumentOutOfRangeException(nameof(room))
            };
            Approach(who, x, y, 1);
            who.Activate();
            Game1.currentLocation = who.outside.Value;
            who.Actor.currentLocation = who.outside.Value;
            who.owner.MarkClean();
            who.owner.TickTree();
            var center = (StardewValley.Locations.CommunityCenter)who.outside.Value;
            Contracts.PrepareNoteMenu();
            Require(center.shouldNoteAppearInArea(room) && !center.areasComplete[room],
                $"inaccessible note {room} for {who.id}");
            var mutex = center.bundleMutexes[room];
            void Sync()
            {
                who.Send(6, w => { w.Write(false); w.Write("CommunityCenter"); who.outside.Write(w); });
                who.outside.MarkClean();
                who.outside.TickTree();
                a.ReceiveLocation(a.outside);
                b.ReceiveLocation(b.outside);
            }
            // Only the client decorates the map with the notes it may see.
            if (!center.isJunimoNoteAtArea(room)) center.addJunimoNote(room);
            Require(center.isJunimoNoteAtArea(room) &&
                center.checkAction(new xTile.Dimensions.Location(x, y), Game1.viewport, who.Actor),
                $"missing note action {room} at {x},{y}");
            Console.WriteLine($"NOTE {who.id} {room} {x},{y}");
            Sync();
            Require(mutex.IsLockHeld(), $"note lock {room}");
            Game1.locations.Add(center);
            try
            {
                // Poll the installed checkAction callback after the host
                // grants ownership, as the graphical location update would.
                mutex.Update(center);
                var menu = Game1.activeClickableMenu as JunimoNoteMenu;
                Require(menu != null && menu.whichArea == room, $"missing note menu {room} for {who.id}");
                Console.WriteLine($"MENU {who.id} room {room}");
                action(menu);
                // A completed room has already been released by the host.
                // Its local exit callback starts a graphical cutscene.
                if (mutex.IsLocked()) menu.exitThisMenu(false);
            }
            finally
            {
                Game1.activeClickableMenu = null;
                Game1.locations.Remove(center);
            }
            if (mutex.IsLocked())
            {
                mutex.ReleaseLock();
                Sync();
            }
            Require(!mutex.IsLocked(), $"note release {room}");
            mutex.Update(center);
        }

        private static Bundle OpenBundle(JunimoNoteMenu menu, int id)
        {
            var bundle = menu.bundles.Single(b => b.bundleIndex == id);
            Require(bundle.depositsAllowed, "locked bundle " + id);
            var button = bundle.bounds.Center;
            menu.receiveLeftClick(button.X, button.Y);
            Require(menu.specificBundlePage && menu.currentPageBundle == bundle, "inaccessible bundle " + id);
            return bundle;
        }

        internal void Scrolls()
        {
            Go("CommunityCenter");
            foreach (var p in new[] { a, b })
            {
                Require(!p.Actor.mailReceived.Contains("seenJunimoNote"), "premature scroll");
                Note(p, menu =>
                {
                    Require(p.Actor.mailReceived.Contains("seenJunimoNote") &&
                        !p.Actor.mailReceived.Contains("canReadJunimoText"), "first note did not register");
                    p.SendBag();
                    p.Notice("Wizard");
                });
            }
            Go("Town");
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
            Rest();
            // A festival on the delivery day can postpone both invitations.
            if (a.host.Value.stats.DaysPlayed is 13 or 24) Rest();
            foreach (var p in new[] { a, b })
                Require(p.Actor.mailReceived.Contains("wizardJunimoNote") &&
                    !p.Actor.mailReceived.Contains("canReadJunimoText"), "individual invitation");
        }

        internal static int ApplyCalendar(Pair who)
        {
            // In the headless pair, the renderer does not run the usual
            // world-to-local clock update. Use only the received farm state.
            int day = (int)who.host.Value.stats.DaysPlayed;
            Game1.uniqueIDForThisGame = (ulong)who.WorldField<Netcode.NetLong>("uniqueIDForThisGame").Value;
            Game1.stats.DaysPlayed = (uint)day;
            Game1.dayOfMonth = (day - 1) % 28 + 1;
            Game1.season = (Season)((day - 1) / 28 % 4);
            Game1.year = (day - 1) / 112 + 1;
            Game1.timeOfDay = who.WorldField<Netcode.NetInt>("timeOfDay").Value;
            return day;
        }

        internal void Wizard()
        {
            Go("Farm");
            Go("Forest");
            Go("WizardHouse");
            foreach (var p in new[] { a, b })
            {
                p.Activate();
                Require(p.Actor.mailReceived.Contains("wizardJunimoNote") &&
                    !p.Actor.mailReceived.Contains("canReadJunimoText") && !p.Actor.eventsSeen.Contains("112"),
                    "each player needs a separate invitation and visit");
                var tower = p.outside.Value;
                Game1.currentLocation = p.Actor.currentLocation = tower;
                int day = ApplyCalendar(p);
                Require(tower.TryGetLocationEvents(out _, out var events), "missing wizard events");
                string key = events.Keys.Single(k => k.StartsWith("112/", StringComparison.Ordinal));
                Require(tower.checkEventPrecondition(key) == "112", $"wizard event unavailable to {p.id} on day {day}");
                // The original event is eligible. Send its completion without playing the cutscene.
                p.Actor.eventsSeen.Add("112");
                p.SendBag();
                p.Notice("read the notes");
                p.ReceiveBag();
                Require(p.Actor.mailReceived.Contains("canReadJunimoText") && tower.checkEventPrecondition(key) != "112",
                    "missing wizard translation or repeated ceremony");
                Console.WriteLine($"EVENT 112 player {p.id} day {day} eligible once");
            }
            Go("Forest");
            Go("Town");
        }

        // Expected client IDs, categories and slots, independent of the host's site table.
        private sealed record Stop(string Map, int X, int Y, int Item, int Category, int Ingredient, int Player,
            int Slot, int Grade = 0, int Units = 1)
        {
            public string Id => "(O)" + Item;
            public int Quality => Map == "Mountain" && Item is 20 or 396 or 406 or 414 ? 1 : Grade;
        }

        private static readonly Stop[][] Routes =
        {
            new Stop[] { new("Forest", 68, 3, 16, -81, 0, 1, 0), new("BusStop", 11, 23, 18, -81, 1, 2, 0),
                new("Backwoods", 13, 36, 22, -81, 3, 1, 9), new("Mountain", 14, 37, 20, -81, 2, 2, 9) },
            new Stop[] { new("BusStop", 11, 22, 402, -80, 2, 2, 0), new("Backwoods", 13, 35, 398, -79, 1, 1, 0),
                new("Mountain", 14, 36, 396, -79, 0, 2, 9) },
            new Stop[] { new("Forest", 68, 4, 404, -81, 0, 1, 0), new("BusStop", 14, 23, 410, -79, 3, 2, 0),
                new("Backwoods", 15, 35, 408, -81, 2, 1, 9), new("Mountain", 17, 36, 406, -79, 1, 2, 9) },
            new Stop[] { new("Forest", 71, 3, 412, -81, 0, 1, 0), new("BusStop", 15, 23, 418, -80, 3, 2, 0),
                new("Backwoods", 13, 34, 416, -81, 2, 1, 9), new("Mountain", 17, 37, 414, -79, 1, 2, 9) }
        };

        // Consuming the starter retaining soil frees an earlier slot. Prefer
        // the existing stack, then predict the first free slot of this player.
        private Stop WithSlot(Stop stop)
        {
            var items = (stop.Player == 1 ? a : b).Actor.Items;
            int slot = Enumerable.Range(0, items.Count).FirstOrDefault(i =>
                items[i]?.QualifiedItemId == stop.Id && items[i].Quality == stop.Quality, -1);
            if (slot < 0) slot = Enumerable.Range(0, items.Count).First(i => items[i] == null);
            return stop with { Slot = slot };
        }

        internal void Collect(int season)
        {
            foreach (var stop in Routes[season])
            {
                Go(stop.Map);
                Gather(stop.Player == 1 ? a : b, WithSlot(stop));
                if (stop.Map is "Forest" or "BusStop") Go("Farm");
            }
        }

        internal void NextSeason(int season)
        {
            Confirm(season - 1);
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
            int day = 28 * season + 1;
            while (a.host.Value.stats.DaysPlayed < day) Rest();
            Require(a.host.Value.stats.DaysPlayed == day, "season boundary");
            Go("Farm");
            Collect(season);
            Go("Town");
            Donate(season);
            Confirm(season);
        }

        internal void Donate(int season) => Donate(13 + season, 1, Routes[season]);

        private void Donate(int bundle, int room, Stop[] route, bool finishRoom = false)
        {
            Go("CommunityCenter");
            var expected = (bool[])a.world.Value.Bundles[bundle].Clone();
            int required = bundle switch
            {
                3 or 9 or 14 or 20 or 35 => 3,
                4 or 11 or 19 => 5, 5 or 31 or 34 => 6, 22 => 2,
                _ => 4
            };
            foreach (var p in new[] { a, b })
            {
                Require(p.Actor.mailReceived.Contains("canReadJunimoText") && p.Actor.eventsSeen.Contains("112") &&
                    p.world.Value.Bundles[bundle].SequenceEqual(expected) && expected.Count(bit => bit) < required,
                    "available seasonal bundle");
                p.world.MarkClean();
                p.world.TickTree();
            }
            void Give(Pair who, Stop stop, JunimoNoteMenu menu, Bundle native)
            {
                var stack = who.Actor.Items[stop.Slot];
                Require(stack?.QualifiedItemId == stop.Id && stack.Stack >= stop.Units && stack.Quality == stop.Quality &&
                    !expected[stop.Ingredient],
                    $"unexpected stack for bundle {bundle} slot {stop.Ingredient}");
                Require(native.numberOfIngredientSlots == required &&
                    native.GetBundleIngredientDescriptionIndexForItem(stack) == stop.Ingredient &&
                    native.ingredients[stop.Ingredient].stack == stop.Units,
                    $"client rejected {stop.Id} x{stop.Units} grade {stop.Quality} for {bundle}/{stop.Ingredient}");
                int filled = expected.Count(bit => bit);
                int remaining = stack.Stack - stop.Units;
                var bag = menu.inventory.inventory[stop.Slot].bounds.Center;
                var target = menu.ingredientSlots[filled].bounds.Center;
                menu.receiveLeftClick(bag.X, bag.Y);
                menu.receiveLeftClick(target.X, target.Y);
                if (remaining > 0 && menu.heldItem != null) menu.receiveLeftClick(bag.X, bag.Y);
                expected[stop.Ingredient] = true;
                if (filled + 1 == required) Array.Fill(expected, true);
                Require(menu.heldItem == null && (who.Actor.Items[stop.Slot]?.Stack ?? 0) == remaining &&
                    who.world.Value.Bundles[bundle].SequenceEqual(expected), $"menu deposit {bundle}/{stop.Ingredient}");
                // The inventory root and the World root can arrive in either order.
                if (who == a) who.SendBag();
                who.Send(12, who.world.Write);
                who.world.MarkClean();
                who.world.TickTree();
                if (who == b) who.SendBag();
                foreach (var viewer in new[] { a, b })
                {
                    // A clock edit on the same root may precede the offering.
                    for (int edits = 0; edits < 2; edits++)
                    {
                        viewer.Expect(12, -2, viewer.world.Read);
                        for (int i = 0; i < 20; i++) viewer.world.TickTree();
                        if (viewer.world.Value.Bundles[bundle].SequenceEqual(expected)) break;
                    }
                    Require(viewer.world.Value.Bundles[bundle].SequenceEqual(expected),
                        $"bundle {bundle} player {viewer.id} slot {stop.Ingredient}");
                    if (finishRoom && expected.All(bit => bit))
                    {
                        viewer.ReceiveLocation(viewer.outside);
                        viewer.ReceiveLocation(viewer.outside);
                        var center = (StardewValley.Locations.CommunityCenter)viewer.outside.Value;
                        Require(center.areasComplete[room] && !center.bundleMutexes[room].IsLocked(),
                            "completed room or note release");
                    }
                }
                Console.WriteLine($"CHECK player {who.id} donated {stop.Id} x{stop.Units} grade {stop.Quality} to {bundle}/{stop.Ingredient}");
            }
            foreach (var p in new[] { a, b }.Where(p => route.Any(s => s.Player == p.id)))
                Note(p, menu =>
                {
                    var native = OpenBundle(menu, bundle);
                    foreach (var stop in route.Where(s => s.Player == p.id)) Give(p, stop, menu, native);
                }, room);
            if (bundle == 16) Note(b, _ => Console.WriteLine("CHECK Vault note available"), 4);
            Go("Town");
        }

        internal void Confirm(int season)
        {
            foreach (var p in new[] { a, b })
            {
                int xp = 7 * Routes.Take(season + 1).SelectMany(s => s).Count(s => s.Player == p.id);
                Require(p.host.Value.eventsSeen.Contains("611439") && p.Actor.mailReceived.Contains("canReadJunimoText") &&
                    p.Actor.eventsSeen.Contains("112") && p.Actor.Items[0] == null && p.Actor.Items[9] == null &&
                    p.Actor.experiencePoints[2] == xp, "seasonal donation and individual progression");
                for (int i = 0; i < 4; i++)
                    Require(p.world.Value.Bundles[13 + i].All(bit => bit == (i <= season)),
                        $"bundle {13 + i} after season {season}");
            }
        }

        internal void Earn(int days)
        {
            if (here.Name == "Town")
            {
                Go("BusStop");
                Go("Farm");
                // The original pickup can initially predict a different
                // quality and needs a spare slot even for an existing stack.
                Stow(10);
                Rest();
            }
            int first = (int)a.host.Value.stats.DaysPlayed;
            int season = (first - 1) / 28 % 4;
            Require((first - 1) % 28 + days <= 28, "shipment must fit in one season");
            for (int day = 1; day <= days; day++)
            {
                Go("Farm");
                Collect(season);
                if (day == days) Ship(season, days);
                else
                {
                    Go("Backwoods");
                    Go("Farm");
                    Go("Cabin");
                    Rest();
                }
            }
        }

        internal void Stow(int slot, int quantity = 1)
        {
            Go("Cabin");
            foreach (var p in new[] { a, b })
            {
                var other = p == a ? b : a;
                Approach(p, 3, 3, 1);
                p.Activate();
                var chest = p.Starter;
                chest.GetMutex().RequestLock(() => { });
                p.SendFarm();
                p.ReceiveFarm();
                other.ReceiveFarm();
                Require(chest.GetMutex().IsLockHeld(), "starter chest unavailable");
                var item = p.Actor.Items[slot];
                if (slot == 0)
                {
                    Require(item.QualifiedItemId == "(O)388" && item.Stack == 10, "unexpected fresh pack");
                    chest.GetItemsForPlayer()[0].Stack += item.Stack;
                }
                else
                {
                    Require(item.Stack == quantity, "starter stack");
                    var deposit = item.getOne();
                    deposit.Stack = quantity;
                    chest.GetItemsForPlayer().Add(deposit);
                }
                p.SendFarm();
                p.ReceiveFarm();
                p.ReceiveBag();
                Require(p.Actor.Items[slot] == null && p.Actor.Items[9] == null &&
                    other.Starter.GetItemsForPlayer().Count == 0, "starter deposit or privacy");
                chest.GetMutex().ReleaseLock();
                p.SendFarm();
                p.ReceiveFarm();
                other.ReceiveFarm();
            }
        }

        private void Gather(Pair who, Stop stop, int amount = 1)
        {
            int x = stop.X, y = stop.Y, quality = stop.Quality, slot = stop.Slot;
            string item = stop.Id;
            var other = who == a ? b : a;
            var key = new Vector2(x, y);
            Approach(who, x, y, 1);
            who.Activate();
            bool farm = stop.Map == "Farm";
            var area = farm ? who.Map : who.outside.Value;
            Require(area.Name == stop.Map, $"pickup in the wrong location {area.Name}");
            Game1.currentLocation = area;
            who.Actor.currentLocation = area;
            who.owner.MarkClean();
            who.owner.TickTree();
            foreach (var p in new[] { a, b })
            {
                var pile = (farm ? p.Map : p.outside.Value).objects[key];
                Require(pile.IsSpawnedObject && pile.TileLocation == key && pile.QualifiedItemId == item &&
                    pile.Quality == quality && pile.Stack == amount && pile.Category == stop.Category, "map object " + item);
            }
            int xp = who.Actor.experiencePoints[2];
            var prior = who.Actor.Items[slot];
            int before = prior?.Stack ?? 0;
            Require(prior == null || prior.QualifiedItemId == item && prior.Quality == quality, "target stack " + item);
            Require(area.checkAction(new xTile.Dimensions.Location(x, y),
                new xTile.Dimensions.Rectangle(), who.Actor) && !area.objects.ContainsKey(key), "seasonal pickup " + item);
            who.SendGather(slot, before, () =>
            {
                if (farm) { who.SendFarm(); return; }
                who.Send(6, w => { w.Write(false); w.Write(area.Name); who.outside.Write(w); });
                who.outside.MarkClean();
                who.outside.TickTree();
            }, split: quality != 0);
            if (farm) other.ReceiveFarm();
            else other.ReceiveLocation(other.outside);
            int gain = stop.Item is 388 or 390 ? 0 : 7;
            Require(!(farm ? other.Map : other.outside.Value).objects.ContainsKey(key) &&
                who.Actor.Items[slot]?.QualifiedItemId == item && who.Actor.Items[slot].Quality == quality &&
                who.Actor.Items[slot].Stack == before + amount && who.Actor.experiencePoints[2] == xp + gain, "award " + item);
            Console.WriteLine($"CHECK player {who.id} collected {item} x{amount} quality {quality} in {area.Name}");
        }
    }

    public static void Spring(int port, bool resume) => Spring(port, resume, null);

    private static void Spring(int port, bool resume, FarmVisit visit)
    {
        using var a = new Pair(visit?.Address);
        using var b = new Pair(visit?.Address);
        if (resume)
        {
            b.Join(port, 2, "Mountain");
            a.Join(port, 1, "Mountain");
        }
        else
        {
            a.Join(port, 1);
            b.Join(port, 2);
        }
        a.Peer(2);
        b.Peer(1);
        visit?.Check(a, b);
        var walk = new ForageWalk(a, b, resume ? a.outside.Value : a.Map);
        if (!resume)
        {
            walk.Stow(0);
            walk.Go("Farm");
            walk.Collect(0);
        }
        Require(a.Actor.Items[0]?.QualifiedItemId == "(O)16" && a.Actor.Items[9]?.QualifiedItemId == "(O)22" &&
            b.Actor.Items[0]?.QualifiedItemId == "(O)18" && b.Actor.Items[9]?.QualifiedItemId == "(O)20" &&
            b.Actor.Items[9].Quality == 1 && a.Actor.experiencePoints[2] == 14 && b.Actor.experiencePoints[2] == 14 &&
            !a.outside.Value.objects.ContainsKey(new Vector2(14, 37)) &&
            !b.outside.Value.objects.ContainsKey(new Vector2(14, 37)), "spring inventory and location");
        string transport = visit?.Address == null ? "loopback" : "LAN " + visit.Step;
        Console.WriteLine($"PASS {transport} fresh spring collection, four original actions and silver quality" +
            (resume ? " after restart and reverse login" : ""));
    }

    private void Notice(string contains) => Expect(10, -2, r =>
        Require(r.ReadInt64() == id && r.ReadInt16() == 0 && r.ReadString().Contains(contains), "private notice"));

    public static void ForageJourney(int port, string phase, int days) => ForageJourney(port, phase, days, null);

    private static void ForageJourney(int port, string phase, int days, FarmVisit visit)
    {
        if (phase.StartsWith("coop-")) Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
        if (phase == "cart-funds") ForageWalk.CheckCartCatalog();
        using var a = new Pair(visit?.Address);
        using var b = new Pair(visit?.Address);
        string start = phase switch
        {
            "spring-rest" or "spring-market" or "race-confirm" or "race-refresh" or "race-return" => "Mountain",
            "race-start" => null,
            "spring-rain" or "spring-intro" or "spring-wizard" or "income" or "vault-first" or "bus-trip" => null,
            "bus-confirm" or "spring-sow" => "BusStop",
            "coop-store" or "coop-ready" or "coop-care" or "coop-confirm" => null,
            "coop-build" or "well-build" => "ScienceHouse",
            "well-ready" or "well-confirm" => null,
            "coop-stock" => "AnimalShop",
            "ranch-funds" or "ranch-shop" => null,
            "ranch-confirm" => "AnimalShop",
            "rod-funds" or "rod-shop" or "lake-shop" or "cart-funds" or "cart-buy" => null,
            "cart-confirm" or "cart-reset" => "Forest",
            "market" or "parts" or "center-confirm" or "parts-confirm" or "dock-repair" or "embark" => null,
            "dock-pair" or "sail-pair" => "FishShop",
            "ferry-open" or "ferry-confirm" => "BoatTunnel",
            "mine-start" or "capital" or "capital-confirm" or "wheat-shop" or "hay-shop" => null,
            "mine-confirm" or "mine-refresh" or "mine-return" or "mine-offer" => "Mountain",
            "rod-confirm" or "rod-catch" or "catch-confirm" or "catch-stack" or "stack-confirm" or "lake-spring" => "Beach",
            "spring-harvest" or "summer-shop" or "summer-harvest" or "fall-shop" or "fall-harvest"
                or "gold-shop" or "gold-harvest" or "desert-harvest" or "crafts-confirm" => null,
            _ => "Town"
        };
        if (phase is "race-confirm" or "race-return" or "coop-confirm" or "well-confirm")
        {
            a.Join(port, 1, start);
            b.Join(port, 2, start);
        }
        else
        {
            b.Join(port, 2, start);
            a.Join(port, 1, start);
        }
        a.Peer(2);
        b.Peer(1);
        visit?.Check(a, b);
        var walk = new ForageWalk(a, b, start == null ? a.Home : a.outside.Value);
        if (phase == "spring-rest")
        {
            walk.Go("Backwoods");
            walk.Go("Farm");
            walk.Go("Cabin");
            while (a.host.Value.stats.DaysPlayed < 5) walk.Rest();
        }
        else if (phase == "spring-rain") walk.Rest();
        else if (phase == "spring-intro") walk.Opening();
        else if (phase == "spring-scroll") walk.Scrolls();
        else if (phase == "spring-wizard") walk.Wizard();
        else if (phase == "spring-donate") { walk.Donate(0); walk.Confirm(0); }
        else if (phase == "spring-confirm") walk.Confirm(0);
        else if (phase == "summer") walk.NextSeason(1);
        else if (phase == "fall") walk.NextSeason(2);
        else if (phase == "winter") walk.NextSeason(3);
        else if (phase == "winter-confirm") walk.Confirm(3);
        else if (phase == "spring-market") walk.Ship(0, 1);
        else if (phase == "race-start") walk.Race();
        else if (phase == "race-confirm") walk.VerifyRace(false);
        else if (phase == "race-refresh") walk.RefreshRace();
        else if (phase == "race-return") walk.VerifyRace(true);
        else if (phase is "income-start" or "income" or "capital-start" or "capital")
        {
            if (phase == "capital-start")
            {
                walk.Go("BusStop");
                walk.Go("Farm");
                walk.Go("Cabin");
            }
            walk.Earn(days);
        }
        else if (phase == "capital-confirm")
        {
            Require(a.team.Value.money.Value == b.team.Value.money.Value && a.team.Value.money.Value >= 100000,
                "missing shared earnings");
            foreach (var player in new[] { a, b })
                Require(player.world.Value.Bundles[21].All(v => v) && player.world.Value.Bundles[34][4] &&
                    player.world.Value.Bundles[32][3] && player.host.Value.mailReceived.Contains("ccVault") &&
                    player.host.Value.mailReceived.Contains("ccCraftsRoom"), "progress reset during earning");
        }
        else if (phase is "vault-first" or "vault-last") walk.Vault(phase == "vault-last");
        else if (phase == "vault-confirm") walk.VerifyPayments(2);
        else if (phase == "bus-repair") walk.Repair();
        else if (phase == "bus-trip") walk.RoundTrip();
        else if (phase == "bus-confirm") walk.VerifyBusProgress(285);
        else if (phase == "spring-sow") walk.SowSpring();
        else if (phase == "spring-harvest") walk.HarvestSpring();
        else if (phase == "pantry-confirm") walk.VerifyPantry();
        else if (phase == "summer-funds") walk.SummerFunds();
        else if (phase == "summer-shop") walk.SummerShop();
        else if (phase == "summer-crops") walk.SowSummer();
        else if (phase == "summer-harvest") walk.HarvestSummer();
        else if (phase == "fall-funds") walk.FallFunds();
        else if (phase == "fall-shop") walk.FallShop();
        else if (phase == "fall-crops") walk.SowFall();
        else if (phase == "fall-harvest") walk.HarvestFall();
        else if (phase == "gold-funds") walk.GoldFunds();
        else if (phase == "gold-shop") walk.GoldShop();
        else if (phase == "gold-crops") walk.SowGold();
        else if (phase == "gold-harvest") walk.HarvestGold();
        else if (phase == "crops-confirm") walk.VerifyProduce();
        else if (phase == "desert-funds") walk.DesertFunds();
        else if (phase == "desert-harvest") walk.DesertHarvest();
        else if (phase == "construction") walk.Construction();
        else if (phase is "timber-confirm" or "construction-confirm") walk.CheckMaterials(phase == "construction-confirm");
        else if (phase == "finish-crafts") walk.FinishCrafts();
        else if (phase == "crafts-confirm") walk.CheckCrafts();
        else if (phase is "rod-funds" or "ranch-funds") walk.CounterFunds();
        else if (phase.StartsWith("coop-")) walk.CoopJourney(phase);
        else if (phase == "well-build") { walk.OrderBlueprint(phase); walk.StartWell(); }
        else if (phase == "well-ready") walk.FinishWell(ordinary: true);
        else if (phase == "well-confirm") walk.CheckWell(0);
        else if (phase == "ranch-shop") { walk.BuyHay(); walk.VerifyRanch(); }
        else if (phase == "ranch-confirm") walk.VerifyRanch();
        else if (phase == "rod-shop") walk.RodShop();
        else if (phase == "rod-confirm") walk.CheckRod();
        else if (phase == "rod-catch") walk.RodCatch();
        else if (phase == "catch-confirm") walk.CheckCatch();
        else if (phase == "catch-stack") walk.RepeatCatch();
        else if (phase == "stack-confirm") walk.CheckCatch(2);
        else if (phase == "lake-funds") walk.Earn(3);
        else if (phase == "lake-shop") walk.RodShop();
        else if (phase == "lake-spring") walk.Lake(false);
        else if (phase == "lake-partial") walk.CheckLake(false);
        else if (phase == "lake-summer") walk.Lake(true);
        else if (phase == "lake-confirm") walk.CheckLake(true);
        else if (phase == "cart-funds") walk.CartFunds();
        else if (phase == "cart-buy") walk.CartBuy();
        else if (phase == "cart-confirm") walk.CheckCart();
        else if (phase == "cart-reset") walk.ResetCart();
        else if (phase == "mine-start") walk.Minerals();
        else if (phase is "mine-confirm" or "mine-return") walk.VerifyMinerals();
        else if (phase == "mine-refresh") walk.RefreshMinerals();
        else if (phase == "mine-offer") walk.OfferMinerals();
        else if (phase == "wheat-shop") walk.WheatShop();
        else if (phase == "grow-wheat") walk.Wheat();
        else if (phase == "hay-shop") walk.HayShop();
        else if (phase == "market") walk.Markets(days);
        else if (phase == "center-confirm") walk.VerifyCenter();
        else if (phase == "parts") walk.Markets(days, boat: true);
        else if (phase == "parts-confirm") walk.VerifyParts();
        else if (phase is "dock-repair" or "dock-pair")
        {
            walk.RepairDock();
            if (phase == "dock-pair") walk.OpenFerry();
        }
        else if (phase == "ferry-open") walk.OpenFerry();
        else if (phase is "embark" or "sail-pair") walk.FirstSailing();
        else if (phase == "ferry-confirm") walk.VerifyReturn();
        else throw new ArgumentOutOfRangeException(nameof(phase));
        string transport = visit?.Address == null ? "loopback " + phase : "LAN " + visit.Step;
        Console.WriteLine($"PASS {transport} day {a.host.Value.stats.DaysPlayed}");
    }
}
