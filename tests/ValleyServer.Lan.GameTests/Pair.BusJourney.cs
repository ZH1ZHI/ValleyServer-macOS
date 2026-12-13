using System;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;

internal sealed partial class Pair
{
    // Gameplay responses normally queue on Game1.client. Route the original
    // OutgoingMessage (including its header) over this farmer's existing peer.
    private sealed class TravelClient : StardewValley.Network.Client
    {
        private readonly Pair peer;
        internal string Repair { get; private set; }
        internal TravelClient(Pair peer) { this.peer = peer; }

        public override void sendMessage(StardewValley.Network.OutgoingMessage message)
        {
            Require(message.FarmerID == peer.id, "wrong travel sender");
            if (message.MessageType == 22)
            {
                Require(Repair == null, "repeated repair mail");
                Repair = (string)message.Data[0];
            }
            using var data = new MemoryStream();
            using var output = new BinaryWriter(data);
            message.Write(output);
            peer.SendBytes(data.ToArray());
        }

        // This adapter never starts a second connection.
        protected override void connectImpl() => throw new NotSupportedException();
        protected override void receiveMessagesImpl() => throw new NotSupportedException();
        public override void disconnect(bool neatly) => throw new NotSupportedException();
        public override string getUserID() => peer.id.ToString();
        protected override string getHostUserName() => "host";
    }

    private sealed partial class ForageWalk
    {
        // Use the installed game's dialog checks against the current network
        // roots. No input, movies or game windows are created by this runner.
        private static Response TravelPrompt(Pair player, int x, int y, string question)
        {
            player.Activate();
            var map = player.outside.Value;
            Game1.currentLocation = player.Actor.currentLocation = map;
            Game1.dialogueUp = false;
            player.Actor.CanMove = true;
            Game1.timeOfDay = player.WorldField<Netcode.NetInt>("timeOfDay").Value;
            Game1.activeClickableMenu = null;
            bool returning = question is "LeaveIsland" or "DesertBus";
            if (returning)
            {
                string action = map.doesTileHaveProperty(x, y, "TouchAction", "Back");
                Require(action == question, "return trigger");
                map.performTouchAction(action, new Vector2(x, y));
            }
            else
                Require(map.checkAction(new xTile.Dimensions.Location(x, y), Game1.viewport, player.Actor),
                    "no ticket interaction " + question);
            // The clickable hitboxes are created on a later draw call. The
            // original response keys are available before any frame is drawn.
            Require(map.lastQuestionKey == question && Game1.activeClickableMenu is DialogueBox
                { isQuestion: true, responses: [{ responseKey: "Yes" }, { responseKey: var cancel }] } &&
                cancel == (returning ? "Not" : "No"),
                $"missing {question} for player {player.id} in {map.Name} at {x},{y} (got {map.lastQuestionKey} {Game1.activeClickableMenu?.GetType().Name})");
            Console.WriteLine($"PROMPT {player.id} {map.Name} {x},{y} {question}");
            var yes = ((DialogueBox)Game1.activeClickableMenu).responses[0];
            Game1.activeClickableMenu = null;
            return yes;
        }

        private static void ConfirmTravel(Pair p, int x, int y, string question, int fare = 0, string repair = null)
        {
            int before = p.team.Value.money.Value;
            Require(before >= fare, "insufficient earnings");
            p.team.MarkClean();
            p.team.TickTree();
            if (question == "Boat") Contracts.PrepareDeparture();
            var yes = TravelPrompt(p, x, y, question);
            var map = p.outside.Value;
            var connection = new TravelClient(p);
            var previous = Game1.client;
            // The bus answer looks up Pam by name in the local location list.
            Game1.locations.Add(map);
            foreach (var npc in map.characters) npc.currentLocation = map;
            try
            {
                Game1.client = connection;
                Require(map.answerDialogue(yes) && connection.Repair == repair &&
                    p.team.Value.money.Value == before - fare, "unexpected answer to " + question);
                // The headless session verifies boarding starts. The journey
                // driver sends the destination after skipping the animation.
                if (question == "Bus") Require(p.Actor.controller != null, "no path to bus");
                if (question == "Boat")
                {
                    Require(Game1.eventUp && map.currentEvent != null, "no ferry departure");
                    Game1.eventUp = false;
                    map.currentEvent = null;
                }
            }
            finally
            {
                Game1.client = previous;
                Game1.locations.Remove(map);
                p.Actor.controller = null;
                p.Actor.CanMove = true;
            }
            if (fare > 0)
            {
                // Only the validated warp may commit the ticket charge.
                p.SendTeam();
                p.ReceiveTeam();
                Require(p.team.Value.money.Value == before, "a predicted fare was not reversed");
            }
            Console.WriteLine($"ANSWER {p.id} {question} fare {fare} repair {repair ?? "-"}");
        }

        internal void Vault(bool second)
        {
            if (!second)
            {
                Go("Farm");
                Go("BusStop");
                Go("Town");
            }
            Go("CommunityCenter");
            var payer = second ? b : a;
            int first = second ? 25 : 23;
            int[] costs = { 2500, 5000, 10000, 25000 };
            foreach (int id in new[] { first, first + 1 })
            {
                Note(payer, menu =>
                {
                    int cost = costs[id - 23];
                    int balance = payer.team.Value.money.Value;
                    payer.team.MarkClean();
                    payer.team.TickTree();
                    payer.world.MarkClean();
                    payer.world.TickTree();
                    Require(!payer.world.Value.Bundles[id][0], "already paid " + id);
                    var bundle = OpenBundle(menu, id);
                    Require(bundle.ingredients.Single().stack == cost && menu.purchaseButton != null, "vault price " + id);
                    var pay = menu.purchaseButton.bounds.Center;
                    menu.receiveLeftClick(pay.X, pay.Y);
                    Require(payer.team.Value.money.Value == balance - cost && payer.world.Value.Bundles[id][0],
                        "missing native payment " + id);
                    payer.SendTeam();
                    payer.ReceiveTeam();
                    Require(payer.team.Value.money.Value == balance, "Vault prediction was not reversed");
                    payer.Send(12, payer.world.Write);
                    payer.world.MarkClean();
                    payer.world.TickTree();
                    foreach (var p in new[] { a, b })
                    {
                        p.Expect(12, -2, p.world.Read);
                        for (int i = 0; i < 20; i++) p.world.TickTree();
                        Require(p.world.Value.Bundles[id][0], "missing payment " + id);
                        if (id == 26)
                        {
                            p.ReceiveLocation(p.outside); // paid room
                            p.ReceiveLocation(p.outside); // host released the note
                        }
                        if (p == payer) p.ReceiveBag();
                        p.ReceiveTeam();
                        Require(p.team.Value.money.Value == balance - cost && !p.host.Value.mailReceived.Contains("ccVault"),
                            "payment amount or early bus repair " + id);
                    }
                    Console.WriteLine($"VAULT {id} player {payer.id} charge {cost} balance {balance - cost}");
                }, 4);
            }
            Go("Town");
        }

        internal void VerifyPayments(int paid)
        {
            foreach (var p in new[] { a, b })
                Require(p.team.Value.money.Value == a.team.Value.money.Value && !p.host.Value.mailReceived.Contains("ccVault") &&
                    Enumerable.Range(23, 4).All(id => p.world.Value.Bundles[id][0] == (id < 23 + paid)),
                    "inconsistent Vault progress before night");
        }

        internal void Repair()
        {
            VerifyPayments(4);
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
            Rest();
            foreach (var p in new[] { a, b })
                Require(p.host.Value.mailReceived.Contains("ccVault") && p.Actor.mailReceived.Contains("ccVault") &&
                    !p.Actor.hasCompletedCommunityCenter(), "bus repair or premature completion");
        }

        internal void RoundTrip(Action visit = null)
        {
            Require(a.host.Value.mailReceived.Contains("ccVault") && b.host.Value.mailReceived.Contains("ccVault"),
                "repaired bus did not survive restart");
            Go("Farm");
            Go("BusStop");
            foreach (var p in new[] { a, b })
                Require(!p.outside.Value.characters.Any(n => n.Name == "Pam"), "driver arrived before service");
            WaitForTime(1000, 1650);
            foreach (var p in new[] { a, b })
            {
                p.ReceiveLocation(p.outside);
                Require(p.outside.Value.characters.Single(n => n.Name == "Pam").Tile == new Vector2(21, 10),
                    "driver did not arrive at the stop");
            }
            int initial = a.team.Value.money.Value;
            Require(initial == b.team.Value.money.Value && initial >= 1000, "two bus tickets");
            foreach (var p in new[] { a, b })
            {
                Approach(p, 17, 11, 1);
                p.Actor.FacingDirection = 0;
                ConfirmTravel(p, 17, 11, "Bus", fare: 500);
            }
            foreach (var p in new[] { a, b }) Approach(p, 22, 9, 1);
            Ride(false);
            VerifyBusProgress(initial - 1000);
            visit?.Invoke();
            foreach (var p in new[] { a, b })
            {
                Approach(p, 18, 29, 0);
                p.Actor.FacingDirection = 0;
                Approach(p, 18, 27, 0);
                ConfirmTravel(p, 18, 27, "DesertBus");
            }
            Ride(true);
            VerifyBusProgress(initial - 1000);
        }

        private void Ride(bool returning)
        {
            string destination = returning ? "BusStop" : "Desert";
            var landing = returning ? new Vector2(22, 10.25f) : new Vector2(18, 28.25f);
            foreach (var p in new[] { a, b })
            {
                p.Send(5, w =>
                {
                    w.Write((short)(returning ? 22 : 16));
                    w.Write((short)(returning ? 10 : 24));
                    w.Write(destination);
                    w.Write((byte)36);
                });
                p.outside = p.ReceiveMap(true, destination);
                if (!returning)
                {
                    p.ReceiveBag(); // Host correction from the animation target to the actual exit.
                    Require(p.Actor.Position / 64 == landing, "desert exit correction");
                }
                b.PeerEdit(1);
                if (p == b) a.PeerEdit(2);
                if (!returning) { a.ReceiveTeam(); b.ReceiveTeam(); }
            }
            here = a.outside.Value;
            Require(Tile(a) == landing && Tile(b) == landing, "passenger location " + destination);
            Console.WriteLine($"BUS {destination} {landing} gold {a.team.Value.money.Value}");
        }

        internal void VerifyBusProgress(int amount)
        {
            foreach (var p in new[] { a, b })
                Require(p.team.Value.money.Value == amount && p.host.Value.mailReceived.Contains("ccVault") &&
                    p.Actor.mailReceived.Contains("canReadJunimoText") &&
                    Enumerable.Range(23, 4).All(id => p.world.Value.Bundles[id][0]), "ticket charge or lost progress");
        }
    }
}
