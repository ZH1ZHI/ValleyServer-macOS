using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;

internal sealed partial class Pair
{
    private sealed partial class ForageWalk
    {
        private static readonly (int Number, int X, int Y, string Key, string Prompt)[] Repairs =
        {
            (787, 4, 9, "willyBoatTicketMachine", "WillyBoatDonateBatteries"),
            (709, 6, 8, "willyBoatHull", "WillyBoatDonateHardwood"),
            (337, 8, 10, "willyBoatAnchor", "WillyBoatDonateIridium")
        };

        internal void VerifyParts()
        {
            VerifyCenter();
            Require(HaveParts(a) && ShipParts.All(n => Held(b, n.Id) == 0), "missing or duplicated repair materials");
            CheckDock(0);
        }

        private void CheckDock(int parts, bool ready = false, bool sailed = false)
        {
            foreach (var p in new[] { a, b })
            {
                CheckCenterStatus(p, true);
                var hostMail = p.host.Value.mailReceived;
                var mail = p.Actor.mailReceived;
                Require(hostMail.Contains("willyBackRoomInvitation") && mail.Contains("willyBackRoomInvitation") &&
                    hostMail.Contains("willyBoatFixed") == ready && mail.Contains("willyBoatFixed") == ready &&
                    mail.Contains("seenBoatJourney") == sailed, "boat progress for " + p.id);
                for (int i = 0; i < Repairs.Length; i++)
                    Require(hostMail.Contains(Repairs[i].Key) == (i < parts) && mail.Contains(Repairs[i].Key) == (i < parts),
                        $"repair {Repairs[i].Number} player {p.id}");
            }
        }

        private void VisitDock()
        {
            if (here == a.Home)
            {
                // Skip festival closures and wait for the normal shop entrance.
                while ((a.host.Value.stats.DaysPlayed - 1) % 112 + 1 is 13 or 24 or 39 or 56 or 72 or 92 or 109)
                    Rest();
                WaitForTime(900, 1500);
                Go("Farm");
                Go("BusStop");
                Go("Town");
                Go("Beach");
                Go("FishShop");
            }
            Go("BoatTunnel");
        }

        // Use the installed game's dialog checks against the current network
        // roots. No input, movies or game windows are created by this runner.
        private static void CheckPrompt(Pair player, int x, int y, string question)
        {
            player.Activate();
            var map = player.outside.Value;
            Game1.currentLocation = player.Actor.currentLocation = map;
            Game1.timeOfDay = player.WorldField<Netcode.NetInt>("timeOfDay").Value;
            Game1.activeClickableMenu = null;
            if (question == "LeaveIsland")
            {
                string action = map.doesTileHaveProperty(x, y, "TouchAction", "Back");
                Require(action == question, "return trigger");
                map.performTouchAction(action, new Vector2(x, y));
            }
            else
                Require(map.checkAction(new xTile.Dimensions.Location(x, y), Game1.viewport, player.Actor),
                    "no dock interaction " + question);
            // The clickable hitboxes are created on a later draw call. The
            // original response keys are available before any frame is drawn.
            Require(map.lastQuestionKey == question && Game1.activeClickableMenu is DialogueBox
                { isQuestion: true, responses: [{ responseKey: "Yes" }, { responseKey: var cancel }] } &&
                cancel == (question == "LeaveIsland" ? "Not" : "No"),
                $"missing {question} for player {player.id} in {map.Name} at {x},{y} (got {map.lastQuestionKey} {Game1.activeClickableMenu?.GetType().Name})");
            Console.WriteLine($"PROMPT {player.id} {map.Name} {x},{y} {question}");
            Game1.activeClickableMenu = null;
        }

        internal void RepairDock()
        {
            VerifyParts();
            VisitDock();
            int progress = 0;
            foreach (var (number, x, y, key, prompt) in Repairs)
            {
                Approach(a, x, y + 1, 0);
                CheckPrompt(a, x, y, prompt);
                string id = "(O)" + number;
                var stack = a.Actor.Items.Single(i => i?.QualifiedItemId == id);
                // The normal Yes response is shared mail followed by a predicted bag edit.
                a.Send(22, w => { w.Write(key); w.Write(0); w.Write(true); });
                a.Actor.Items[a.Actor.Items.IndexOf(stack)] = null;
                a.SendBag();
                foreach (var p in new[] { a, b })
                {
                    p.Expect(0, -2, r => { Require(r.ReadInt64() == -2, "dock host"); p.host.Read(r); });
                    for (int i = 0; i < 20; i++) p.host.TickTree();
                    p.ReceiveBag();
                }
                a.ReceiveBag(); // Host acknowledgement of the predicted inventory.
                CheckDock(++progress);
                Require(Held(a, id) == 0, "lost debit " + id);
                Console.WriteLine($"DOCK {key} {id} x{stack.Stack} closed until tomorrow");
            }
        }

        internal void OpenFerry()
        {
            CheckDock(3);
            Go("FishShop");
            Go("Beach");
            Go("Town");
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
            Rest();
            CheckDock(3, ready: true);
        }

        internal void FirstSailing()
        {
            CheckDock(3, ready: true);
            VisitDock();
            int initial = a.team.Value.money.Value;
            Require(initial >= 2000 && initial == b.team.Value.money.Value, "insufficient ferry funds");
            foreach (var p in new[] { a, b })
            {
                Approach(p, 4, 10, 0);
                CheckPrompt(p, 4, 9, "Boat");
                PredictDebit(p, 1000);
            }
            Sail(false);
            CheckDock(3, ready: true, sailed: true);
            foreach (var p in new[] { a, b })
            {
                Approach(p, 20, 43, 0);
                p.Actor.FacingDirection = 2;
                Approach(p, 19, 43, 0);
                CheckPrompt(p, 19, 43, "LeaveIsland");
            }
            Sail(true);
            Require(a.team.Value.money.Value == initial - 2000 && b.team.Value.money.Value == initial - 2000,
                "two paid tickets and free return");
            VerifyReturn();
        }

        private void Sail(bool returning)
        {
            var destination = returning ? "BoatTunnel" : "IslandSouth";
            var landing = returning ? new Vector2(6, 9.25f) : new Vector2(21, 43.25f);
            foreach (var p in new[] { a, b })
            {
                p.Send(5, w =>
                {
                    w.Write((short)landing.X);
                    w.Write((short)landing.Y);
                    w.Write(destination);
                    w.Write((byte)(returning ? 36 : 12));
                });
                p.outside = p.ReceiveMap(true, destination);
                b.PeerEdit(1);
                if (p == b) a.PeerEdit(2);
                if (!returning)
                {
                    p.ReceiveBag();
                    a.ReceiveTeam();
                    b.ReceiveTeam();
                }
            }
            here = a.outside.Value;
            Require(Tile(a) == landing && Tile(b) == landing, "ferry landing " + destination);
            Console.WriteLine($"FERRY {destination} {landing} gold {a.team.Value.money.Value}");
        }

        internal void VerifyReturn()
        {
            Require(CompleteCenter() && here.Name == "BoatTunnel" && Tile(a) == new Vector2(6, 9.25f) &&
                Tile(a) == Tile(b) && ShipParts.All(n => Held(a, n.Id) + Held(b, n.Id) == 0),
                "ferry return, materials or rooms");
            CheckDock(3, ready: true, sailed: true);
        }
    }
}
