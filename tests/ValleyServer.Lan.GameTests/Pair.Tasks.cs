using System;
using System.Linq;
using StardewValley;

internal sealed partial class Pair
{
    private void Journal(params string[] rows)
    {
        Activate();
        ForageWalk.ApplyCalendar(this);
        Game1.currentLocation = Actor.currentLocation = outside?.Value ?? Map;
        using var preview = Contracts.Preview(Map, Game1.currentLocation, Actor);
        var entries = Contracts.OpenJournal();
        Require(entries.Count == rows.Length, $"journal size {entries.Count}, expected {rows.Length}");
        foreach (var title in rows)
        {
            var entry = entries.Single(q => q.GetName().Contains(title, StringComparison.Ordinal));
            var order = (StardewValley.SpecialOrders.SpecialOrder)entry;
            order.Update();
            order.MarkAsViewed();
            Require(!order.HasReward() && !order.CanBeCancelled() && !order.IsHidden() &&
                order.GetDaysLeft() == (title.StartsWith("Farm") ? 3 : 2) &&
                order.GetDescription().Contains(title.StartsWith("Farm") ? "!order" : "!quest") &&
                order.participants.Count() == 1 && order.participants.ContainsKey(id) &&
                !order.OnLeaveQuestPage(), "read-only journal " + title);
        }
        Console.WriteLine($"CHECK journal {id} " + string.Join(", ", entries.Select(q => q.GetName())));
    }

    public static void JournalCapacity(int port, bool resume)
    {
        using var a = new Pair();
        using var b = new Pair();
        var first = resume ? b : a;
        var second = resume ? a : b;
        first.Join(port, resume ? 2 : 1);
        second.Join(port, resume ? 1 : 2);
        second.Peer(first.id);
        first.Peer(second.id);
        string[] shared = { "Farm Wood 0/6", "Farm Harvest 0/4", "Farm Fish 0/4", "Farm Hunt 0/2" };
        string[] own = { "Personal Wood 0/3", "Personal Harvest 0/2", "Personal Fish 0/2", "Personal Hunt 0/1" };
        if (!resume)
        {
            foreach (var kind in new[] { "hunt", "wood", "fish", "harvest" })
            {
                b.Board("!order take " + kind, " active");
                a.ReceiveTeam();
                b.ReceiveTeam();
                a.Board("!quest take " + kind, " active");
                a.ReceiveTeam();
            }
            a.Journal(shared.Concat(own).ToArray());
            a.Board("!quest cancel fish", "cancelled");
            a.ReceiveTeam();
        }
        a.Journal(shared.Concat(own.Where(name => !name.Contains("Fish"))).ToArray());
        b.Journal(shared);
        Console.WriteLine("PASS loopback journal capacity, cancellation, viewer isolation and countdown" +
            (resume ? " on reconnect" : ""));
    }

    private void PrivateNotice(string command) => Expect(10, -2, r =>
        Require(r.ReadInt64() == id && r.ReadInt16() == 0 && r.ReadString().Contains(command),
            "private notice " + command));

    private void Board(string command, string expected, short language = 0)
    {
        Send(10, w => { w.Write(0L); w.Write(language); w.Write(command); });
        Expect(10, -2, r =>
        {
            Require(r.ReadInt64() == id && r.ReadInt16() == 0, "private board reply");
            string result = r.ReadString();
            Require(result.Contains(expected, StringComparison.Ordinal), command + " returned " + result);
        });
    }

    private sealed partial class ForageWalk
    {
        internal void CollectParcel(bool full = false, bool retry = false)
        {
            if (!retry)
            {
                Go("Farm");
                Approach(b, 44, 23, 0);
            }
            else b.Actor.Position = a.peer.Value.Position;
            b.Activate();
            Game1.currentLocation = b.Actor.currentLocation = b.Map;
            ApplyCalendar(b);
            using var preview = Contracts.Preview(b.Map, b.Map, b.Actor);
            var box = b.Map.buildings.Single(x => x.buildingType.Value == "Cabin").getMailboxPosition();
            Require(box.X == 44 && box.Y == 22 && b.Actor.getMailboxPosition() == box &&
                b.Actor.Tile.X == 44 && b.Actor.Tile.Y == 23, "cabin mailbox position");
            string key = b.Actor.mailbox.Single();
            b.Actor.FacingDirection = 0;
            b.owner.MarkClean();
            b.owner.TickTree();
            var used = b.Map.checkAction(new xTile.Dimensions.Location(box.X, box.Y), Game1.viewport, b.Actor);
            Require(used && b.Actor.mailbox.Count == 0, "original cabin mailbox action");
            b.SendBag();
            b.PrivateNotice(full ? "InventoryFull" : "3 wood");
            b.ReceiveBag();
            Require(!b.Actor.mailReceived.Contains(key) && b.Actor.mailbox.Count == (full ? 1 : 0),
                "clean up the local marker and restore deferred mail");
        }
    }

    public static void Parcels(int port, bool resume, bool native = false, bool full = false)
    {
        using var a = new Pair();
        using var b = new Pair();
        if (!resume)
        {
            a.Join(port, 1);
            a.Board("!today", "Spring 1 Mon");
            a.Board("!tomorrow", "Spring 2 Tue");
            a.Board("!shops", "Carpenter 09:00");
            a.Board("!mail players", "#2");
            a.Board("!mail send 2 wood 3", "D2");
            a.ReceiveBag();
            a.Board("!mail send 2 wood 3", "PurchaseLimit");
            b.Join(port, 2);
            a.Peer(2);
            b.Peer(1);
            b.Board("!mail", "empty");
            Require(a.Actor.mailbox.Count == 0 && b.Actor.mailbox.Count == 0, "no premature mailbox marker");
            b.Board("!mail read 1", "No letter");
            Require(a.Actor.Items[0].Stack == 7 && b.Actor.Items[0].Stack == (full ? 99 : 10), "premature mail");
            MeetIndoors(a, b);
            a.Walk(5, 7.25f, b);
            b.Walk(6, 8, a);
            b.Walk(9, 7.25f, a);
            Settle(new[] { a, b }, null, false);
            var wake = a.peer.Value.Tile;
            b.Board("!where", $"Cabin · {(int)wake.X} {(int)wake.Y} ·");
            b.Board("!help mail", "!mail players");
            b.Board("!mail", "#1");
            b.Board("!mail claim 1", "read");
            Require(b.Actor.mailbox.Count == 1 && a.Actor.mailbox.Count == 0 && a.peer.Value.mailbox.Count == 0,
                "mailbox appears only for the recipient at dawn");
            if (full)
            {
                new ForageWalk(a, b, a.Home).CollectParcel(full: true);
                b.Board("!mail", "Read");
                Require(b.Actor.Items[0].Stack == 99, "no credit with full pack");
                Console.WriteLine("PASS loopback full bag keeps the original attachment and marker");
                return;
            }
            if (native) new ForageWalk(a, b, a.Home).CollectParcel();
            else
            {
                b.Board("!mail read 1", "3 wood");
                b.Board("!mail claim 1", "Claimed");
                b.ReceiveBag();
            }
        }
        else
        {
            b.Join(port, 2);
            a.Join(port, 1);
            a.Peer(2);
            b.Peer(1);
            if (full)
            {
                Require(b.Actor.mailbox.Count == 1 && b.Actor.Items[0].Stack == 99, "deferred mail on reconnect");
                b.Board("!mail send 1 wood 3", "D3");
                b.ReceiveBag();
                Require(b.Actor.Items[0].Stack == 96, "made room");
                new ForageWalk(a, b, b.Map).CollectParcel(retry: true);
            }
        }
        b.Board("!today", "Spring 2 Tue");
        b.Board("!shops tomorrow", "Ranch 09:00");
        b.Board("!me", "#2 · HP 100/100");
        a.Board("!me", "#1 · HP 100/100");
        b.Board("!mail claim 1", "already");
        Require(b.Actor.mailbox.Count == 0 && a.Actor.mailbox.Count == 0, "no stale mailbox marker after claim");
        a.Board("!mail read 1", "No letter");
        Require(a.Actor.Items[0].Stack == 7 && b.Actor.Items[0].Stack == (full ? 99 : 13), "supply parcel amount");
        Console.WriteLine("PASS loopback paid offline parcel, overnight delivery and one claim" +
            (resume ? " across restart" : ""));
    }

    public static void Tasks(int port, bool resume)
    {
        using var a = new Pair();
        using var b = new Pair();
        var first = resume ? b : a;
        var second = resume ? a : b;
        first.Join(port, resume ? 2 : 1);
        second.Join(port, resume ? 1 : 2);
        second.Peer(resume ? 2 : 1);
        first.Peer(resume ? 1 : 2);
        first.Board("!help", "!where");
        second.Board("!help tasks", "!quest take wood");
        // The headless driver has no local arrival animation. Use the
        // position delivered to the other client, then test a real move.
        var tile = second.peer.Value.Tile;
        first.Board("!where", $"Farm · {(int)tile.X} {(int)tile.Y} ·");
        if (!resume)
        {
            first.Walk(60, 17.75f, second);
            first.Board("!where", $"Farm · {(int)first.Actor.Tile.X} {(int)first.Actor.Tile.Y} ·");
            a.Board("!quest take wood", "wood 0/3 active");
            a.ReceiveTeam();
            a.Journal("Personal Wood 0/3");
            b.Journal();
            b.Board("!quest", "wood 0/3 open");
            b.Board("!quest submit wood", "InvalidPhase");
            a.Board("!quest submit wood", "wood 3/3 ready");
            a.ReceiveBag();
            a.ReceiveTeam();
            a.Journal();
            a.Board("!quest claim wood", "Salmonberry");
            a.ReceiveBag();
            b.Board("!order take wood", "wood 0/6 active");
            foreach (var who in new[] { a, b })
            {
                who.ReceiveTeam();
                who.Journal("Farm Wood 0/6");
            }
            a.Board("!order", "wood 0/6 active");
            b.Board("!order submit wood", "wood 6/6 ready");
            b.ReceiveBag();
            b.ReceiveTeam();
            a.ReceiveTeam();
            // The personal prize took farmer one's only empty slot.
            a.Board("!order claim wood", "InventoryFull");
            b.Board("!order claim wood", "Copper Ore");
            b.ReceiveBag();
            a.Board("!quest take hunt", "hunt 0/1 active");
            a.ReceiveTeam();
        }
        a.Journal("Personal Hunt 0/1");
        b.Journal();
        a.Board("!quest", "hunt 0/1 active");
        b.Board("!quest", "hunt 0/1 open");
        a.Board("!quest claim wood", "InvalidPhase");
        b.Board("!order claim wood", "InvalidPhase");
        Require(a.Actor.Items[0].Stack == 7 && b.Actor.Items[0].Stack == 4 &&
            a.Actor.Items[9]?.QualifiedItemId == "(O)296" && a.Actor.Items[9].Stack == 1 &&
            b.Actor.Items[9]?.QualifiedItemId == "(O)378" && b.Actor.Items[9].Stack == 2, "board receipts");
        Console.WriteLine("PASS loopback private task, shared order and full-bag recovery" +
            (resume ? " after restart in reverse join order" : ""));
    }
}
