using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;

internal sealed partial class Pair
{
    private sealed partial class ForageWalk
    {
        private static Stop Leek => Routes[0].Single(s => s.Item == 20);

        private void VisitMountain()
        {
            Go("Farm");
            Go("Backwoods");
            Go("Mountain");
        }

        internal void Race()
        {
            VisitMountain();
            var stop = Leek;
            var key = new Vector2(stop.X, stop.Y);
            var both = new[] { a, b };
            foreach (var p in both) Approach(p, stop.X, stop.Y, 1);
            // Both views still contain the object when each client's original
            // checkAction predicts its own reward. Neither has seen a removal.
            foreach (var p in both)
            {
                p.Activate();
                var map = p.outside.Value;
                Game1.currentLocation = map;
                p.Actor.currentLocation = map;
                p.owner.MarkClean();
                p.owner.TickTree();
                Require(map.objects[key].QualifiedItemId == stop.Id && map.objects[key].Quality == stop.Quality &&
                    map.checkAction(new xTile.Dimensions.Location(stop.X, stop.Y),
                        new xTile.Dimensions.Rectangle(), p.Actor) && !map.objects.ContainsKey(key) &&
                    p.Actor.Items[0]?.QualifiedItemId == stop.Id, "missing simultaneous pickup prediction");
                p.SendBag();
            }
            foreach (var p in both)
            {
                p.ReceiveBag();
                Require(p.Actor.Items[0] == null && p.Actor.experiencePoints[2] == 14, "unconfirmed award");
            }

            foreach (var p in both)
            {
                p.Send(6, w => { w.Write(false); w.Write(stop.Map); p.outside.Write(w); });
                p.outside.MarkClean();
                p.outside.TickTree();
            }
            // The loser sees a private correction when both requests arrive
            // in one server tick, otherwise the winning peer's removal.
            foreach (var p in both)
                p.Expect(0, -2, p.ReadBag, alternative: (6, r => ReadLocation(p.outside, r)));
            VerifyRace(false);
        }

        internal void VerifyRace(bool refreshed)
        {
            var stop = Leek;
            int total = 0;
            foreach (var p in new[] { a, b })
            {
                var item = p.Actor.Items[0];
                int units = item == null ? 0 : 1;
                Require((item == null || item.QualifiedItemId == stop.Id && item.Stack == 1 &&
                    item.Quality == stop.Quality) && p.Actor.Items.Count(i => i?.QualifiedItemId == stop.Id) == units &&
                    p.Actor.experiencePoints[2] == 14 + 7 * units &&
                    !p.outside.Value.objects.ContainsKey(new Vector2(stop.X, stop.Y)), "pickup, quality or XP mismatch");
                total += units;
                Console.WriteLine($"RACE player {p.id} silver {units} XP {p.Actor.experiencePoints[2]}");
            }
            Require(total == (refreshed ? 2 : 1), "wrong number of silver leeks");
        }

        internal void RefreshRace()
        {
            VerifyRace(false);
            var loser = a.Actor.Items[0] == null ? a : b;
            Go("Backwoods");
            Go("Farm");
            Go("Cabin");
            Rest();
            VisitMountain();
            Gather(loser, WithSlot(Leek with { Player = (int)loser.id }));
            VerifyRace(true);
        }
    }
}
