using System;
using StardewValley;

internal sealed partial class Pair
{
    private void Board(string command, string expected)
    {
        Send(10, w => { w.Write(0L); w.Write((short)0); w.Write(command); });
        Expect(10, -2, r =>
        {
            Require(r.ReadInt64() == id && r.ReadInt16() == 0, "private board reply");
            string result = r.ReadString();
            Require(result.Contains(expected, StringComparison.Ordinal), command + " returned " + result);
        });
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
        if (!resume)
        {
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
