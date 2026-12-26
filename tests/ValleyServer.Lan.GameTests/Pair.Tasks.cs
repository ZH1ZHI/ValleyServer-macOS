using System;
using StardewValley;

internal sealed partial class Pair
{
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

    public static void Parcels(int port, bool resume)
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
            b.Board("!mail read 1", "No letter");
            Require(a.Actor.Items[0].Stack == 7 && b.Actor.Items[0].Stack == 10, "premature mail");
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
            b.Board("!mail read 1", "3 wood");
            b.Board("!mail claim 1", "Claimed");
            b.ReceiveBag();
        }
        else
        {
            b.Join(port, 2);
            a.Join(port, 1);
            a.Peer(2);
            b.Peer(1);
        }
        b.Board("!today", "Spring 2 Tue");
        b.Board("!shops tomorrow", "Ranch 09:00");
        b.Board("!me", "#2 · HP 100/100");
        a.Board("!me", "#1 · HP 100/100");
        b.Board("!mail claim 1", "already");
        a.Board("!mail read 1", "No letter");
        Require(a.Actor.Items[0].Stack == 7 && b.Actor.Items[0].Stack == 13, "supply parcel amount");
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
            b.Board("!quest", "wood 0/3 open");
            b.Board("!quest submit wood", "InvalidPhase");
            a.Board("!quest submit wood", "wood 3/3 ready");
            a.ReceiveBag();
            a.Board("!quest claim wood", "Salmonberry");
            a.ReceiveBag();
            b.Board("!order take wood", "wood 0/6 active");
            a.Board("!order", "wood 0/6 active");
            b.Board("!order submit wood", "wood 6/6 ready");
            b.ReceiveBag();
            // The personal prize took farmer one's only empty slot.
            a.Board("!order claim wood", "InventoryFull");
            b.Board("!order claim wood", "Copper Ore");
            b.ReceiveBag();
            a.Board("!quest take hunt", "hunt 0/1 active");
        }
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
