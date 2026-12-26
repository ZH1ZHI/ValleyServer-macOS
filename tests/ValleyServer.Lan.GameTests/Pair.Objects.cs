using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Tools;

internal sealed partial class Pair
{
    public static void OutdoorMachines(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        foreach (var (player, x, device, id, price) in new[]
        {
            (a, 60, "(BC)10", "(O)340", 100), (b, 61, "(BC)9", "(O)787", 500)
        })
        {
            var tile = new Vector2(x, 18);
            foreach (var peer in new[] { a, b })
            {
                var obj = peer.Map.objects[tile];
                Require(obj.QualifiedItemId == device && obj.readyForHarvest.Value && obj.heldObject.Value?.QualifiedItemId == id
                    && obj.heldObject.Value.Price == price, "outdoor production missing " + id);
            }
            player.Activate();
            var machine = player.Map.objects[tile];
            player.Actor.currentLocation = player.Map;
            Game1.currentLocation = player.Map;
            Require(machine.checkForAction(player.Actor, false), "outdoor harvest " + id);
            player.SendFarm();
            foreach (var peer in new[] { a, b })
            {
                peer.ReceiveFarm();
                peer.ReceiveFarm();
                var current = peer.Map.objects[tile];
                Require(!current.readyForHarvest.Value && current.heldObject.Value == null, "ready after collection");
            }
            player.ReceiveBag();
            Require(player.Actor.Items.Count(i => i?.QualifiedItemId == id && i.Stack == 1) == 1, "lost product " + id);
        }
        a.Activate();
        Game1.currentLocation = a.Actor.currentLocation = a.Map;
        foreach (var (slot, y) in new[] { (9, 18), (10, 17) })
        {
            var tile = new Vector2(59, y);
            var item = (StardewValley.Object)a.Actor.Items[slot];
            Require(item.placementAction(a.Map, 59 * 64 + 32, y * 64 + 32, a.Actor), "outdoor placement " + item.QualifiedItemId);
            a.SendFarm();
            b.ReceiveFarm();
            a.ReceiveBag();
            Require(a.Actor.Items[slot] == null && b.Map.objects[tile].QualifiedItemId == item.QualifiedItemId &&
                !b.Map.objects[tile].readyForHarvest.Value, "paid placement in both views");
        }
        Console.WriteLine("PASS loopback hive and lightning rod, direct placement, shared collection and private inventory");
    }

    public static void Preserves(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        bool Matches(Item item, string id, string parent, int kind, int price) =>
            item is StardewValley.Objects.ColoredObject obj && obj.QualifiedItemId == "(O)" + id &&
            obj.preservedParentSheetIndex.Value == parent && (int)obj.preserve.Value == kind && obj.Price == price;

        a.Activate();
        Require(Matches(a.Actor.Items[0], "350", "Broccoli", 3, 157), "named ingredient");
        a.Actor.Items[1] = a.Actor.Items[0];
        a.Actor.Items[0] = null;
        a.SendBag();
        a.ReceiveBag();
        Require(Matches(a.Actor.Items[1], "350", "Broccoli", 3, 157), "move flavored object");
        foreach (var (player, x, id, parent, kind, price) in new[]
        {
            (b, 61, "348", "454", 0, 1650), (a, 60, "344", "613", 1, 250)
        })
        {
            var tile = new Vector2(x, 18);
            foreach (var peer in new[] { a, b })
            {
                var machine = peer.Map.objects[tile];
                Require(machine.readyForHarvest.Value && Matches(machine.heldObject.Value, id, parent, kind, price),
                    "wrong preserved output " + id);
            }
            player.Activate();
            var finished = player.Map.objects[tile];
            finished.heldObject.Value = null;
            finished.readyForHarvest.Value = finished.showNextIndex.Value = false;
            player.SendFarm();
            foreach (var peer in new[] { a, b })
            {
                peer.ReceiveFarm();
                peer.ReceiveFarm();
                Require(peer.Map.objects[tile].heldObject.Value == null, "preserved output still present");
            }
            player.ReceiveBag();
            Require(player.Actor.Items.Count(i => Matches(i, id, parent, kind, price)) == 1, "lost product " + id);
        }
        Console.WriteLine("PASS loopback flavored products, shared harvest and private inventories");
    }

    public static void Smelting(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        a.Activate();
        var who = a.Actor;
        Require(who.craftingRecipes.ContainsKey("Furnace") && !who.craftingRecipes.ContainsKey("Keg") &&
            !b.Actor.craftingRecipes.ContainsKey("Furnace"), "ore discovery or unearned recipes");
        who.Items[1] = ItemRegistry.Create("(BC)13");
        who.Items[9].Stack -= 20;
        who.craftingRecipes["Furnace"]++;
        a.SendBag();
        a.ReceiveBag();
        Require(who.Items[1]?.QualifiedItemId == "(BC)13" && who.Items[9].Stack == 5 &&
            who.craftingRecipes["Furnace"] == 1, "native two-material furnace recipe");
        var tile = new Vector2(61, 18);
        var furnace = new StardewValley.Object(tile, "13");
        furnace.owner.Value = a.id;
        a.Map.objects.Add(tile, furnace);
        a.SendFarm();
        b.ReceiveFarm();
        a.ReceiveBag();
        Require(a.Actor.Items[1] == null && b.Map.objects[tile].QualifiedItemId == "(BC)13", "furnace placement");
        furnace.heldObject.Value = ItemRegistry.Create<StardewValley.Object>("(O)337");
        furnace.lastOutputRuleId.Value = "Default_CopperOre";
        furnace.lastInputItem.Value = ItemRegistry.Create("(O)378");
        furnace.MinutesUntilReady = 1;
        a.SendFarm();
        foreach (var p in new[] { a, b })
        {
            p.ReceiveFarm();
            p.ReceiveFarm();
            var started = p.Map.objects[tile];
            Require(started.heldObject.Value?.QualifiedItemId == "(O)334" && started.MinutesUntilReady == 30,
                "recipe decision must not trust predicted bar, quantity or duration");
        }
        a.ReceiveBag();
        Require(who.Items[9] == null && who.Items[10] == null, "five ore and one coal");
        for (int i = 2; i >= 0; i--)
            foreach (var p in new[] { a, b })
            {
                p.ReceiveFarm(12500);
                var active = p.Map.objects[tile];
                Require(active.MinutesUntilReady == i * 10 && active.readyForHarvest.Value == (i == 0), "furnace time");
            }
        b.Activate();
        var finished = b.Map.objects[tile];
        finished.heldObject.Value = null;
        finished.readyForHarvest.Value = finished.showNextIndex.Value = false;
        b.SendFarm();
        foreach (var p in new[] { a, b })
        {
            p.ReceiveFarm();
            p.ReceiveFarm();
            Require(p.Map.objects[tile].heldObject.Value == null, "empty furnace");
        }
        b.ReceiveBag();
        Require(b.Actor.Items.Single(t => t?.QualifiedItemId == "(O)334").Stack == 1, "missing copper bar");
        Console.WriteLine("PASS loopback multi-material crafting, native furnace, fuel, clock and peer collection");
    }

    public static void Signs(int port, bool resume)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        var tile = new Vector2(60, 18);
        StardewValley.Objects.Sign Sign(Pair p) => (StardewValley.Objects.Sign)p.Map.objects[tile];

        void CheckBoth(string name, int type)
        {
            foreach (var p in new[] { a, b })
                Require(Sign(p).displayItem.Value?.QualifiedItemId == name && Sign(p).displayItem.Value.Stack == 1 &&
                    Sign(p).displayType.Value == type, "shared sign " + name);
        }
        if (resume)
        {
            CheckBoth("(BC)130", 3);
            Require(a.Actor.Items[10] == null && b.Actor.Items[4].Stack == 2, "sign rejoin inventory");
            Console.WriteLine("PASS loopback restored full sign reference, image type and item quantities");
            return;
        }
        a.Activate();
        a.Map.objects.Add(tile, new StardewValley.Objects.Sign(tile, "37"));
        a.SendFarm();
        b.ReceiveFarm();
        a.ReceiveBag();
        Require(a.Actor.Items[10] == null && Sign(b).displayItem.Value == null, "empty sign");
        void Show(Pair who, Pair observer, int slot, int type)
        {
            who.Activate();
            who.Actor.CurrentToolIndex = slot;
            who.SendBag();
            who.ReceiveBag();
            observer.PeerEdit(who.id);
            var held = who.Actor.Items[slot];
            int count = held.Stack;
            Require(Sign(who).checkForAction(who.Actor, false), "set sign");
            who.SendFarm();
            who.ReceiveFarm();
            observer.ReceiveFarm();
            CheckBoth(held.QualifiedItemId, type);
            Require(who.Actor.Items[slot].Stack == count, "display consumed inventory");
        }
        Show(a, b, 0, 1);
        Show(b, a, 1, 1);
        Show(b, a, 4, 3);
        Console.WriteLine("PASS loopback two players using original Sign actions, icon-only update and big craftable");
    }

    public static void Storage(int port, bool legacy = false)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        MeetIndoors(a, b);
        a.Walk(3, 7, b);
        a.Walk(3, 4, b);
        b.Walk(4, 7, a);
        b.Walk(4, 4, a);
        a.Activate();
        a.Starter.GetMutex().RequestLock(() => { });
        a.SendFarm();
        a.ReceiveFarm();
        b.ReceiveFarm();
        Require(a.Starter.GetMutex().IsLockHeld() && b.Starter.GetMutex().IsLocked(), "storage lock");

        void Apply()
        {
            a.SendFarm();
            a.ReceiveFarm();
            a.ReceiveBag();
            Require(b.Starter.GetItemsForPlayer().Count == 0, "storage privacy");
        }
        var items = a.Starter.GetItemsForPlayer();
        items[0].Stack += 4;
        items.Add(ItemRegistry.Create("(O)390", 3));
        a.Actor.Items[0].Stack -= 4;
        a.Actor.Items[1].Stack -= 3;
        // Force the two client deltas into different host updates. A backpack
        // prediction alone must be corrected before the chest request commits.
        a.SendBag();
        a.ReceiveBag();
        Require(a.Actor.Items[0].Stack == 10 && a.Actor.Items[1].Stack == 5 &&
            b.Starter.GetItemsForPlayer().Count == 0, "unpaired bulk prediction changed inventory");
        Console.WriteLine("CHECK rejected unpaired bag prediction before chest update");
        Apply();
        items = a.Starter.GetItemsForPlayer();
        Require(items.Count == 3 && items[0].Stack == 9 && items[1] is Hoe && items[2].Stack == 3 &&
            a.Actor.Items[0].Stack == 6 && a.Actor.Items[1].Stack == 2, "bulk deposit");

        if (legacy)
        {
            // A ninth item fits on the wire, but it must not expand an older eight-slot chest.
            for (int i = 0; i < 6; i++) items.Add(ItemRegistry.Create("(O)388"));
            Apply();
            items = a.Starter.GetItemsForPlayer();
            Require(items.Count == 3 && a.Actor.Items[0].Stack == 6 && a.Actor.Items[1].Stack == 2,
                "legacy chest silently expanded");
        }

        // New chests cross the NetList capacity boundary. Old ones fill up exactly.
        int end = legacy ? 8 : 11;
        for (int i = 3; i < end; i++) items.Add(ItemRegistry.Create(i < 9 ? "(O)388" : "(O)390"));
        Apply();
        items = a.Starter.GetItemsForPlayer();
        Require(items.Count == end && items[end - 1].Stack == 1 && (legacy
            ? a.Actor.Items[0].Stack == 1 && a.Actor.Items[1].Stack == 2
            : a.Actor.Items[0] == null && a.Actor.Items[1] == null), "chest expansion");
        for (int i = end - 1; i >= 3; i--) items.RemoveAt(i);
        Apply();
        items = a.Starter.GetItemsForPlayer();
        Require(items.Count == 3 && a.Actor.Items[0].Stack == 6 && a.Actor.Items[1].Stack == 2, "chest contraction");

        StardewValley.Menus.ItemGrabMenu.organizeItemsInList(items);
        Console.WriteLine("CHECK sorted " + string.Join(",", items.Select(item => item?.QualifiedItemId)));
        Apply();
        items = a.Starter.GetItemsForPlayer();
        Require(items[0] is Hoe && items[1].QualifiedItemId == "(O)390" && items[1].Stack == 3 &&
            items[2].QualifiedItemId == "(O)388" && items[2].Stack == 9, "chest layout");
        items[2].Stack += 1;
        items[1].Stack = 99;
        Apply();
        items = a.Starter.GetItemsForPlayer();
        Require(items[2].Stack == 9 && items[1].Stack == 3 &&
            a.Actor.Items[0].Stack == 6 && a.Actor.Items[1].Stack == 2, "invalid last stack must roll back");
        items[2].Stack -= 2;
        items[1].Stack -= 1;
        Apply();
        items = a.Starter.GetItemsForPlayer();
        Require(items[2].Stack == 7 && items[1].Stack == 2 && a.Actor.Items[0].Stack == 8 &&
            a.Actor.Items[1].Stack == 3, "bulk withdrawal");
        a.Starter.GetMutex().ReleaseLock();
        a.SendFarm();
        a.ReceiveFarm();
        b.ReceiveFarm();
        Require(a.Starter.GetItemsForPlayer().Count == 0 && !b.Starter.GetMutex().IsLocked(), "clear private items");
        b.Activate();
        b.Starter.GetMutex().RequestLock(() => { });
        b.SendFarm();
        b.ReceiveFarm();
        a.ReceiveFarm();
        items = b.Starter.GetItemsForPlayer();
        Require(items.Count == 3 && items[0] is Hoe && items[2].Stack == 7 && items[1].Stack == 2 &&
            b.Actor.Items[0].Stack == 10 && b.Actor.Items[1].Stack == 5, "handoff");
        Console.WriteLine("PASS loopback bulk deposit, reorder, rejection, withdrawal and private handoff");
    }

    public static void Cabin(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        MeetIndoors(a, b);
        a.Walk(3, 7, b);
        a.Walk(3, 4, b);
        b.Walk(4, 7, a);
        b.Walk(4, 4, a);
        a.Activate();
        Require(a.Starter.GetItemsForPlayer().Count == 0 && b.Starter.GetItemsForPlayer().Count == 0, "chest leaked on join");
        a.Starter.GetMutex().RequestLock(() => { });
        a.SendFarm();
        a.ReceiveFarm();
        b.ReceiveFarm();
        Require(a.Starter.GetMutex().IsLockHeld() && b.Starter.GetMutex().IsLocked(), "interior lock");
        Require(a.Starter.GetItemsForPlayer()[0].Stack == 5 && a.Starter.GetItemsForPlayer()[1] is Hoe &&
            b.Starter.GetItemsForPlayer().Count == 0, "private starter chest");
        a.Starter.playerChoiceColor.Value = new Color(7, 113, 195);
        a.Starter.GetItemsForPlayer()[0].Stack += 3;
        a.SendFarm();
        a.ReceiveFarm();
        a.ReceiveBag();
        b.ReceiveFarm();
        Require(a.Actor.Items[0].Stack == 7 && a.Starter.GetItemsForPlayer()[0].Stack == 8, "interior deposit");
        Require(b.Starter.playerChoiceColor.Value == new Color(7, 113, 195) && b.Starter.GetItemsForPlayer().Count == 0,
            "color or stock privacy");
        a.Starter.GetMutex().ReleaseLock();
        a.SendFarm();
        a.ReceiveFarm();
        b.ReceiveFarm();
        Require(a.Starter.GetItemsForPlayer().Count == 0 && !b.Starter.GetMutex().IsLocked(), "clear on release");
        b.Activate();
        b.Starter.GetMutex().RequestLock(() => { });
        b.SendFarm();
        b.ReceiveFarm();
        a.ReceiveFarm();
        Require(b.Starter.GetItemsForPlayer()[0].Stack == 8, "handoff");
        b.Starter.GetItemsForPlayer()[0].Stack -= 3;
        b.SendFarm();
        b.ReceiveFarm();
        b.ReceiveBag();
        Require(b.Starter.GetItemsForPlayer()[0].Stack == 5 && b.Actor.Items[0].Stack == 13, "interior withdrawal");
        b.Starter.GetMutex().ReleaseLock();
        b.SendFarm();
        b.ReceiveFarm();
        a.ReceiveFarm();
        Require(b.Starter.GetItemsForPlayer().Count == 0 && !a.Starter.GetMutex().IsLocked(), "second release");
        Console.WriteLine("CHECK cabin chest with private inventory, color and stock transfer");
        a.Activate();
        a.Actor.Items[1].Stack -= 2;
        var thrown = new Debris(ItemRegistry.Create("(O)390", 2), a.Actor.Position + new Vector2(32, 32), a.Actor.Position);
        thrown.DroppedByPlayerID.Value = a.id;
        a.Home.debris.Add(thrown);
        a.SendFarm();
        a.SendBag();
        a.ReceiveFarm();
        Require(a.Home.debris.Count == 0, "predicted drop cleanup");
        a.ReceiveFarm();
        a.ReceiveBag();
        b.ReceiveFarm();
        foreach (var p in new[] { a, b })
        {
            var drop = p.Home.debris.Single();
            Require(drop.item.Stack == 2 && drop.item.QualifiedItemId == "(O)390" && p.Map.debris.Count == 0,
                "interior drop location");
        }
        b.Walk(3, 4, a);
        a.ReceiveFarm();
        b.ReceiveFarm();
        b.ReceiveBag();
        Require(a.Home.debris.Count == 0 && b.Home.debris.Count == 0 &&
            a.Actor.Items[1].Stack == 3 && b.Actor.Items[1].Stack == 7, "cabin pickup");
        Console.WriteLine("PASS loopback cabin chest, private inventory, color, handoff, indoor discard and pickup");
    }

    public static void Craft(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        var who = a.Actor;
        var recipes = who.craftingRecipes;
        Require(recipes.Count() == 4 && recipes["Wood Fence"] == 0 && recipes["Gate"] == 0 &&
            recipes["Chest"] == 0 && recipes["Wood Sign"] == 0 && b.peer.Value.craftingRecipes.Count() == 0,
            "private recipe book");

        void CraftAmount(string name, int amount)
        {
            recipes[name] += amount;
            a.SendBag();
            a.ReceiveBag();
        }
        who.Items[0].Stack -= 6;
        who.Items[9] = ItemRegistry.Create("(O)322", 3);
        CraftAmount("Wood Fence", 3);
        Require(who.Items[0].Stack == 89 && who.Items[9].Stack == 3 && recipes["Wood Fence"] == 3,
            "batch with inventory prediction");
        // The last empty slot is now occupied. A gate requires a new slot.
        CraftAmount("Gate", 1);
        Require(who.Items[0].Stack == 89 && recipes["Gate"] == 0 &&
            !who.Items.Any(i => i?.QualifiedItemId == "(O)325"), "full inventory rollback");
        who.Items[0].Stack -= 4;
        a.SendBag();
        CraftAmount("Wood Fence", 2);
        Require(who.Items[0].Stack == 85 && who.Items[9].Stack == 5 && recipes["Wood Fence"] == 5,
            "two-packet material prediction");
        CraftAmount("Chest", 1);
        Require(who.Items[4].Stack == 3 && who.Items[0].Stack == 35, "wood-only chest");
        CraftAmount("Wood Sign", 1);
        Require(who.Items[10].Stack == 2 && who.Items[0].Stack == 10, "wood sign");
        CraftAmount("Gate", 1);
        Require(who.Items[0].QualifiedItemId == "(O)325" && recipes["Gate"] == 1, "freed slot available");
        CraftAmount("Gate", 1);
        Require(recipes["Gate"] == 1 && who.Items[0].Stack == 1 && b.Actor.craftingRecipes["Gate"] == 0 &&
            b.Actor.Items[0].Stack == 10, "insufficient materials or information leak");
        Console.WriteLine("PASS loopback batch crafting, split prediction, rollback, private counts and four recipes");
    }

    public static void CraftResume(int port)
    {
        using var a = new Pair();
        a.Join(port, 1);
        var who = a.Actor;
        Require(who.craftingRecipes["Wood Fence"] == 5 && who.craftingRecipes["Gate"] == 1 &&
            who.craftingRecipes["Wood Sign"] == 1 && who.craftingRecipes["Chest"] == 1 &&
            who.Items[0].QualifiedItemId == "(O)325" && who.Items[9].Stack == 5, "saved recipes and products");
        who.craftingRecipes["Wood Fence"] = 1;
        a.SendBag();
        a.ReceiveBag();
        Require(who.craftingRecipes["Wood Fence"] == 5 && who.Items[9].Stack == 5, "stale count rollback");
        Console.WriteLine("PASS loopback restored recipe counters and rejected stale count after restart");
    }

    public static void Barriers(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        var fence = new Vector2(60, 18);
        var gate = new Vector2(61, 18);
        void Make(Pair who, Pair other, Vector2 tile, string name, string item, bool door)
        {
            who.Activate();
            who.Actor.craftingRecipes[name]++;
            who.SendBag();
            who.ReceiveBag();
            Require(who.Actor.Items.Any(i => i?.ItemId == item), "missing " + name);
            who.Map.objects.Add(tile, new Fence(tile, item, door));
            who.SendFarm();
            who.ReceiveFarm();
            who.ReceiveBag();
            other.ReceiveFarm();
            foreach (var player in new[] { who, other })
                Require(player.Map.objects[tile] is Fence placed && placed.isGate.Value == door &&
                    placed.health.Value == 7, "fence placement");
        }
        Make(a, b, fence, "Wood Fence", "322", false);
        Make(b, a, gate, "Gate", "325", true);
        Console.WriteLine("CHECK crafted and placed barriers");
        foreach (var blocked in new[] { gate, new Vector2(60, 20), new Vector2(74, 17), new Vector2(-1, 17) })
        {
            a.Actor.Position = blocked * 64;
            a.SendBag();
            a.ReceiveBag();
            Require(a.Actor.Position == new Vector2(60, 17) * 64, "blocked position correction " + blocked);
        }
        Fence Gate(Pair p) => (Fence)p.Map.objects[gate];
        Gate(b).gatePosition.Value = 88;
        b.SendFarm();
        b.ReceiveFarm();
        a.ReceiveFarm();
        Require(Gate(a).gatePosition.Value == 88, "gate opened");
        a.Walk(61, 18, b);
        Gate(b).gatePosition.Value = 0;
        b.SendFarm();
        b.ReceiveFarm();
        Require(Gate(b).gatePosition.Value == 88, "occupied gate closed");
        a.Walk(60, 17, b);
        Gate(b).gatePosition.Value = 0;
        b.SendFarm();
        b.ReceiveFarm();
        a.ReceiveFarm();
        Require(Gate(a).gatePosition.Value == 0 && Gate(b).gatePosition.Value == 0, "gate close");
        MeetIndoors(a, b);
        a.Walk(5, 7.25f, b);
        b.Walk(6, 8, a);
        b.Walk(9, 7.25f, a);
        Settle(new[] { a, b }, null, false, extraObjects: 2);
        foreach (var p in new[] { a, b })
            Require(((Fence)p.Map.objects[fence]).health.Value == 6 && Gate(p).health.Value == 6, "barrier wear");
        Console.WriteLine("PASS loopback crafted fence and gate, occupancy, blocked movement and overnight wear");
    }

    public static void Workshop(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        MeetIndoors(a, b);
        var jar = new Vector2(4, 10);
        var sign = new Vector2(2, 10);
        a.Activate();
        var machine = new StardewValley.Object(jar, "15");
        machine.owner.Value = a.id;
        a.Home.objects.Add(jar, machine);
        a.SendFarm();
        b.ReceiveFarm();
        a.ReceiveBag();
        Require(a.Actor.Items[11] == null && b.Home.objects[jar].QualifiedItemId == "(BC)15", "jar placement");
        b.Activate();
        b.Home.objects.Add(sign, new StardewValley.Objects.Sign(sign, "37"));
        b.SendFarm();
        a.ReceiveFarm();
        b.ReceiveBag();
        Require(b.Actor.Items[10] == null && a.Home.objects[sign] is StardewValley.Objects.Sign, "sign");
        var placedSign = (StardewValley.Objects.Sign)b.Home.objects[sign];
        Require(placedSign.checkForAction(b.Actor, false), "display current tool");
        b.SendFarm();
        b.ReceiveFarm();
        a.ReceiveFarm();
        Require(((StardewValley.Objects.Sign)a.Home.objects[sign]).displayItem.Value is Hoe, "indoor sign icon");
        b.Home.objects.Remove(sign);
        b.SendFarm();
        a.ReceiveFarm();
        b.ReceiveBag();
        Require(!a.Home.objects.ContainsKey(sign) && b.Actor.Items.Any(i => i?.QualifiedItemId == "(BC)37"),
            "indoor recovery");
        Console.WriteLine("CHECK indoor placement and sign recovery");
        a.Activate();
        // Mark the same prediction fields a client serializes. Only the server
        // recipe decides the output, duration and inventory cost.
        machine.heldObject.Value = new StardewValley.Objects.ColoredObject("342", 1, Color.Green);
        machine.lastOutputRuleId.Value = "Default_Pickled";
        machine.lastInputItem.Value = ItemRegistry.Create("(O)24");
        machine.MinutesUntilReady = 1;
        a.SendFarm();
        foreach (var p in new[] { a, b })
        {
            p.ReceiveFarm();
            p.ReceiveFarm();
            var started = p.Home.objects[jar];
            Require(started.heldObject.Value?.QualifiedItemId == "(O)342" && started.MinutesUntilReady == 30,
                "server batch");
        }
        a.ReceiveBag();
        Require(a.Actor.Items[9].Stack == 1, "input");
        for (int step = 2; step >= 0; step--)
        {
            foreach (var p in new[] { a, b })
            {
                p.ReceiveFarm(12500);
                var active = p.Home.objects[jar];
                Require(active.MinutesUntilReady == step * 10 && active.readyForHarvest.Value == (step == 0),
                    "timer step " + step);
            }
        }
        b.Activate();
        var product = b.Home.objects[jar];
        product.heldObject.Value = null;
        product.readyForHarvest.Value = false;
        product.showNextIndex.Value = false;
        b.SendFarm();
        foreach (var p in new[] { a, b })
        {
            p.ReceiveFarm();
            p.ReceiveFarm();
            Require(p.Home.objects[jar].heldObject.Value == null && p.Map.objects.Count() == 4 &&
                p.Map.objects.Values.All(o => o.IsSpawnedObject), "cleared interior batch");
        }
        b.ReceiveBag();
        Require(b.Actor.Items.Single(i => i?.QualifiedItemId == "(O)342").Stack == 1, "collected output");
        Console.WriteLine("PASS loopback cabin sign, timed jar, shared progress and collection by second player");
    }
}
