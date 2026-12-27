using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;

sealed partial class Client
{
    // Observation only. No skip callback, event start, story flags or input during the event.
    private static int introFrames;
    private static string introPrevious;
    private static bool introEvent;
    private static bool introTown;

    private static void ObserveIntro()
    {
        var evt = Game1.CurrentEvent;
        string id = evt?.id ?? "none";
        introFrames++;
        introEvent |= Game1.eventUp || evt != null;
        introTown |= Map?.NameOrUniqueName == "Town";
        var state = $"location={Map?.NameOrUniqueName} date={Game1.year}/{Game1.currentSeason}/{Game1.dayOfMonth} "
            + $"time={Game1.timeOfDay} rain={Game1.isRaining} player={Me?.UniqueMultiplayerID} "
            + $"master={Game1.MasterPlayer?.UniqueMultiplayerID} isMasterGame={Game1.IsMasterGame} "
            + $"eventUp={Game1.eventUp} eventId={id} move={Me?.CanMove} fade={Game1.fadeToBlack} "
            + $"pending={Game1.locationRequest != null} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"}";
        if (state != introPrevious || introFrames % 60 == 0)
        {
            Console.WriteLine($"OBSERVE frame={introFrames} {state} tile={Me?.Tile}");
            Console.Out.Flush();
            introPrevious = state;
        }
    }

    private static IEnumerable<int> RevisitCenter()
    {
        foreach (var delay in WaitScene("Town")) yield return delay;
        Check(Game1.MasterPlayer.eventsSeen.Contains("611439"), "community center persisted on the host after restart");
        foreach (var delay in Cross(53, 22, 0, "CommunityCenter")) yield return delay;
        foreach (var delay in Cross(32, 23, 2, "Town")) yield return delay;
    }

    private static IEnumerable<int> IntroProbe()
    {
        for (int i = 0; i < 240 && !(Me.CanMove && !Game1.fadeToBlack && !Game1.eventUp && Game1.locationRequest == null); i++)
            yield return 0;
        Check(Me.UniqueMultiplayerID == 1 && Map.NameOrUniqueName == "BusStop" && Me.Tile == new Vector2(42, 24)
            && Game1.year == 1 && Game1.currentSeason == "spring" && Game1.dayOfMonth == 5 && Game1.timeOfDay == 1000 &&
            !Game1.isRaining && !Game1.eventUp && Me.CanMove, "sunny spring day 5 at 10:00 on BusStop");
        foreach (var delay in WalkToExit(Map, 1)) yield return delay;
        if (Scenario == "intro-complete")
        {
            for (int i = 0; i < 420 && Game1.CurrentEvent?.id != "611439"; ++i) yield return 0;
            Check(Game1.CurrentEvent?.id == "611439", "dedicated host event reached joining player");
            for (int i = 0; i < 9000 && (Game1.CurrentEvent != null || Game1.eventUp); ++i)
            {
                if (i % 20 == 0 && Game1.activeClickableMenu is DialogueBox dialog)
                    dialog.receiveLeftClick(0, 0);
                yield return 0;
            }
            yield return 90;
            Check(Game1.CurrentEvent == null && !Game1.eventUp && Me.CanMove && Map.NameOrUniqueName == "Town",
                "ordinary host event completed with control restored");
            Check(Game1.MasterPlayer.eventsSeen.Contains("611439"), "shared host event recorded");
            foreach (var delay in Cross(53, 22, 0, "CommunityCenter")) yield return delay;
            foreach (var delay in Cross(32, 23, 2, "Town")) yield return delay;
            yield break;
        }
        for (int i = 0; i < 600; i++) yield return 0;
        Console.WriteLine($"RESULT observedTown={introTown} observedEvent={introEvent} frames={introFrames}");
        Check(introTown && Game1.multiplayerMode == 1, "observed LAN entry into Town");
    }

    private static IEnumerable<int> WaitScene(string name)
    {
        bool skipped = false;
        for (int i = 0; i < 240; ++i)
        {
            if (i % 60 == 59)
                Console.WriteLine($"WAIT scene={Map?.NameOrUniqueName} event={Game1.eventUp} menu={Game1.activeClickableMenu?.GetType().Name} move={Me?.CanMove} tile={Me?.Tile}");
            if (!skipped && Game1.eventUp && Game1.CurrentEvent is { skippable: true } cutscene)
            {
                Console.WriteLine("SKIP opening event in " + name);
                skipped = cutscene.skipped = true;
                cutscene.skipEvent();
                yield return 30;
                continue;
            }
            if (!Game1.eventUp && Map?.NameOrUniqueName == name && Me.CanMove && !Game1.fadeToBlack && Game1.locationRequest == null)
            {
                yield return 18;
                Check(Map?.NameOrUniqueName == name && Game1.multiplayerMode == 1 && Me.CanMove, "scene " + name);
                yield break;
            }
            yield return 1;
        }
        throw new InvalidOperationException($"FAILED waiting for {name}, got {Map?.NameOrUniqueName} {Me?.Tile}");
    }

    private static IEnumerable<int> WalkNear(int x, int y)
    {
        for (int n = 0; n < 40 && Me.Tile != new Vector2(x, y); n++)
        {
            var t = Me.Tile;
            Me.Position = new Vector2(t.X + Math.Clamp(x - t.X, -3, 3), t.Y + Math.Clamp(y - t.Y, -3, 3) + .25f) * 64;
            yield return 13;
        }
        Check(Me.Tile == new Vector2(x, y), "interaction position");
        Me.FacingDirection = 0;
        yield return 15;
    }

    private static IEnumerable<int> PayAtVault()
    {
        foreach (var d in WaitScene("Town")) yield return d;
        foreach (var d in Cross(53, 22, 0, "CommunityCenter")) yield return d;
        var center = (StardewValley.Locations.CommunityCenter)Map;
        Check(Me.mailReceived.Contains("canReadJunimoText"), "can read the Vault note");
        while (Me.Tile.X < 55 || Me.Tile.Y > 7)
        {
            Me.Position = new Vector2(Math.Min(55, Me.Tile.X + 3), Math.Max(7, Me.Tile.Y - 3) + 0.25f) * 64;
            yield return 18;
        }
        Me.FacingDirection = 0;
        yield return 30;
        Check(Map.checkAction(new xTile.Dimensions.Location(55, 6), Game1.viewport, Me), "open vault note");
        yield return 75;
        var note = (JunimoNoteMenu)Game1.activeClickableMenu;
        int balance = 50000;
        int[] prices = { 2500, 5000, 10000, 25000 };
        for (int id = 23; id <= 26; id++)
        {
            note = (JunimoNoteMenu)Game1.activeClickableMenu;
            var bundle = note.bundles.Single(b => b.bundleIndex == id);
            Check(bundle.depositsAllowed && !center.bundles[id].Any(b => b), "fresh vault bundle "+id);
            note.receiveLeftClick(bundle.bounds.Center.X, bundle.bounds.Center.Y);
            yield return 24;
            var pay = note.purchaseButton.bounds.Center;
            Check(Me.Money == balance, "vault balance");
            note.receiveLeftClick(pay.X, pay.Y);
            balance -= prices[id - 23];
            yield return 180;
            Console.WriteLine($"VAULT {Me.Money} {string.Join(',', center.bundles[id])} {Game1.activeClickableMenu?.GetType().Name}");
            Check(center.bundles[id][0] && Me.Money == balance, "vault payment "+id);
        }
        if (Game1.activeClickableMenu is JunimoNoteMenu current) current.exitThisMenu();
        yield return 90;
    }

    private static IEnumerable<int> DonateAtCenter()
    {
        foreach (var d in WaitScene("Town")) yield return d;
        foreach (var d in Cross(53, 22, 0, "CommunityCenter")) yield return d;
        var center = (StardewValley.Locations.CommunityCenter)Map;
        int wood = Scenario switch { "center-build" => 208, "center-offer" => 109, _ => 10 };
        Check(Me.mailReceived.Contains("canReadJunimoText") && Quantity("(O)388") == wood, "reader with saved inventory");
        while (Me.Tile.X > 14)
        {
            Me.Position = new Vector2(Math.Max(14, Me.Tile.X - 3), 23.25f) * 64;
            yield return 18;
        }
        Me.Position = new Vector2(14, 24.25f) * 64;
        Me.FacingDirection = 0;
        yield return 30;
        Check(Map.checkAction(new xTile.Dimensions.Location(14, 23), Game1.viewport, Me), "open crafts room note");
        yield return 75;
        var note = (JunimoNoteMenu)Game1.activeClickableMenu;
        var bundle = note.bundles.Single(b => b.bundleIndex == 17);
        if (Scenario == "center-return")
        {
            Check(center.bundles[17][0] && center.bundles[17].Count(b => b) == 1, "saved wood offering");
            note.exitThisMenu();
            yield return 40;
            yield break;
        }
        Check(bundle.depositsAllowed && !center.bundles[17].Any(b => b), "fresh construction bundle");
        note.receiveLeftClick(bundle.bounds.Center.X, bundle.bounds.Center.Y);
        yield return 24;
        if (Scenario == "center-build")
        {
            // Four consecutive withdrawals in the same menu. Replacing the whole
            // inventory after a click used to strand the menu on an obsolete bag.
            for (int i = 0; i < 4; i++)
            {
                var source = note.inventory.inventory[8 + i].bounds.Center;
                note.receiveLeftClick(source.X, source.Y);
                var slot = note.ingredientSlots[i].bounds.Center;
                note.receiveLeftClick(slot.X, slot.Y);
                yield return i == 3 ? 180 : 50;
                Check(center.bundles[17][i] && (i == 3 || center.bundles[17].Count(b => b) == i + 1),
                    "construction slot " + i);
            }
            Check(Quantity("(O)388") == 10 && Quantity("(O)709") == 0, "construction costs");
            if (Game1.activeClickableMenu is JunimoNoteMenu current) current.exitThisMenu();
            yield return 100;
            yield break;
        }
        var item = note.inventory.inventory[9].bounds.Center;
        note.receiveLeftClick(item.X, item.Y);
        var target = note.ingredientSlots[0].bounds.Center;
        note.receiveLeftClick(target.X, target.Y);
        yield return 70;
        Check(center.bundles[17][0] && center.bundles[17].Count(b => b) == 1 &&
            Quantity("(O)388") == 10, "one construction slot and wood charged once");
        note.exitThisMenu();
        yield return 40;
        foreach (var d in WalkNear(32, 23)) yield return d;
        foreach (var d in Cross(32, 23, 2, "Town")) yield return d;
    }

    private static IEnumerable<int> OpenDock()
    {
        foreach (var delay in WaitScene("FishShop")) yield return delay;
        foreach (var delay in WalkNear(4, 4)) yield return delay;
        Check(Me.mailReceived.Contains("willyBackRoomInvitation"), "Willy's invitation");
        // The original door requests a warp and can still return false.
        Map.checkAction(new xTile.Dimensions.Location(4, 3), Game1.viewport, Me);
        foreach (var delay in WaitScene("BoatTunnel")) yield return delay;
    }

    private static IEnumerable<int> ConfirmDock(int x, int y, string key)
    {
        foreach (var delay in WalkNear(x, y + 1)) yield return delay;
        Check(Map.checkAction(new xTile.Dimensions.Location(x, y), Game1.viewport, Me), key + " interaction");
        yield return 65;
        Check(Map.lastQuestionKey == key && Game1.activeClickableMenu is DialogueBox { responseCC.Count: 2 }, key);
        var dialogue = (DialogueBox)Game1.activeClickableMenu;
        var yes = dialogue.responseCC[0].bounds.Center;
        dialogue.performHoverAction(yes.X, yes.Y);
        dialogue.receiveLeftClick(yes.X, yes.Y);
    }

    private static IEnumerable<int> PassengerFerry()
    {
        foreach (var delay in OpenDock()) yield return delay;
        Check(Game1.MasterPlayer.mailReceived.Contains("willyBoatFixed") && Me.Money == 2500, "working ferry");
        foreach (var delay in ConfirmDock(4, 9, "Boat")) yield return delay;
        // The first crossing includes a real BoatJourney minigame after the
        // departure cutscene. Let the normal client finish it and request the map.
        for (int step = 0; step < 900 && Map?.NameOrUniqueName != "IslandSouth"; step++)
        {
            // During a cross-machine warp the old map can be unloaded for a
            // frame while the new location root is still in transit.
            if (Map != null && Game1.CurrentEvent is { skippable: true, skipped: false } departure)
            {
                departure.skipped = true;
                departure.skipEvent();
            }
            yield return 6;
        }
        foreach (var delay in WaitScene("IslandSouth")) yield return delay;
        yield return 40;
        Check(Me.Money == 1500 && Me.Tile == new Vector2(21, 43), "landed on island, fare paid once");
        foreach (var delay in WalkNear(19, 42)) yield return delay;
        Me.FacingDirection = 2;
        Me.Position = new Vector2(19, 43.25f) * 64;
        yield return 65;
        Check(Map.lastQuestionKey == "LeaveIsland" && Game1.activeClickableMenu is DialogueBox { responseCC.Count: 2 },
            "original return prompt");
        var dialogue = (DialogueBox)Game1.activeClickableMenu;
        var yes = dialogue.responseCC[0].bounds.Center;
        dialogue.performHoverAction(yes.X, yes.Y);
        dialogue.receiveLeftClick(yes.X, yes.Y);
        foreach (var delay in WaitScene("BoatTunnel")) yield return delay;
        yield return 40;
        Check(Me.Money == 1500 && Me.Tile == new Vector2(6, 9), "free return to the dock");
    }

    private static IEnumerable<int> RepairDock()
    {
        foreach (var delay in OpenDock()) yield return delay;
        foreach (var (x, y, item, cost, prompt, mail) in new[]
        {
            (4, 9, "(O)787", 5, "WillyBoatDonateBatteries", "willyBoatTicketMachine"),
            (6, 8, "(O)709", 200, "WillyBoatDonateHardwood", "willyBoatHull"),
            (8, 10, "(O)337", 5, "WillyBoatDonateIridium", "willyBoatAnchor")
        })
        {
            Check(Quantity(item) == cost, "supplies " + item);
            foreach (var delay in ConfirmDock(x, y, prompt)) yield return delay;
            for (int i = 0; i < 180 && !Game1.MasterPlayer.mailReceived.Contains(mail); i++) yield return 1;
            yield return 48;
            Check(Game1.MasterPlayer.mailReceived.Contains(mail) && Quantity(item) == 0, "accepted " + item);
            if (Game1.activeClickableMenu is DialogueBox dialog)
            {
                dialog.receiveLeftClick(0, 0);
                yield return 24;
            }
        }
        Check(!Game1.MasterPlayer.mailReceived.Contains("willyBoatFixed"), "await overnight boat repair");
    }

    private static IEnumerable<int> CenterScroll()
    {
        foreach (var delay in WaitScene("Town")) yield return delay;
        foreach (var delay in Cross(53, 22, 0, "CommunityCenter")) yield return delay;
        foreach (var delay in WalkNear(14, 24)) yield return delay;
        bool read = Map.checkAction(new xTile.Dimensions.Location(14, 23), Game1.viewport, Me);
        yield return 120;
        Console.WriteLine($"SCROLL {read} menu={Game1.activeClickableMenu?.GetType().Name} mail={string.Join(",",Me.mailReceived)} tomorrow={string.Join(",",Me.mailForTomorrow)}");
        Check(read && Game1.activeClickableMenu is JunimoNoteMenu, "read first note");
        Game1.activeClickableMenu.exitThisMenu();
        if (Game1.activeClickableMenu is DialogueBox dialog) dialog.receiveLeftClick(0, 0);
        yield return 80;
        Check(ChatMessages().Any(line => string.Concat(line.message.Select(part => part.message)).Contains("Wizard")), "server confirms scroll");
    }

    private static IEnumerable<int> WizardVisit()
    {
        foreach (var delay in WaitScene("Forest")) yield return delay;
        Console.WriteLine($"INVITE {string.Join(",", Me.mailReceived)}");
        Check(Me.mailReceived.Contains("seenJunimoNote") && !Me.mailReceived.Contains("canReadJunimoText"), "previous-day note");
        Me.FacingDirection = 0;
        yield return 30;
        Check(Map.checkAction(new xTile.Dimensions.Location(5, 26), Game1.viewport, Me), "tower door");
        for (int frames = 0; frames < 450 && Game1.CurrentEvent == null; frames++) yield return 1;
        Console.WriteLine($"WIZARD {Map?.NameOrUniqueName} event={Game1.CurrentEvent?.id} menu={Game1.activeClickableMenu?.GetType().Name}");
        Check(Game1.CurrentEvent?.id == "112", "wizard translation event");
        for (int frames = 0; frames < 13000 && (Game1.CurrentEvent != null || Game1.eventUp); frames++)
        {
            if (frames % 450 == 0) Console.WriteLine($"STEP {frames} event={Game1.CurrentEvent?.id} menu={Game1.activeClickableMenu?.GetType().Name}");
            if (frames % 18 == 0 && Game1.activeClickableMenu is DialogueBox dialogue)
                dialogue.receiveLeftClick(0, 0);
            yield return 1;
        }
        yield return 60;
        Console.WriteLine($"LEARNED {string.Join(",", Me.mailReceived)}");
        Check(Me.mailReceived.Contains("canReadJunimoText") && Me.eventsSeen.Contains("112"), "can translate");
    }

    private static IEnumerable<int> PassengerBus()
    {
        static void Confirm(string key)
        {
            Check(Map.lastQuestionKey == key && Game1.activeClickableMenu is DialogueBox { responseCC.Count: > 0 },
                "vanilla ticket question " + key);
            var dialog = (DialogueBox)Game1.activeClickableMenu;
            var yes = dialog.responseCC[0].bounds.Center;
            dialog.performHoverAction(yes.X, yes.Y);
            dialog.receiveLeftClick(yes.X, yes.Y);
        }

        static IEnumerable<int> Arrive(string name, int x, int y)
        {
            // CanMove briefly becomes true before the bus finishes driving across the screen.
            for (int frame = 0; frame < 1400; ++frame)
            {
                if (Map?.NameOrUniqueName == name && Me.Tile == new Vector2(x, y) &&
                    Me.CanMove && !Game1.fadeToBlack && Game1.locationRequest == null) break;
                yield return 1;
            }
            foreach (var delay in WaitScene(name)) yield return delay;
            yield return 30;
            Check(Me.Tile == new Vector2(x, y) && Me.Money == 500, "arrived at " + name + " with 500g");
        }

        foreach (var delay in WaitScene("BusStop")) yield return delay;
        Check(Game1.MasterPlayer.mailReceived.Contains("ccVault") && Me.Money == 1000 &&
            !Map.characters.Any(n => n.Name == "Pam"), "repaired stop before service");
        for (int i = 0; i < 1000 && !Map.characters.Any(n => n.Name == "Pam"); i++) yield return 1;
        Check(Map.characters.Any(n => n.Name == "Pam" && n.Tile == new Vector2(21, 10)), "driver arrived");
        Me.FacingDirection = 0;
        yield return 20;
        Check(Map.checkAction(new xTile.Dimensions.Location(17, 11), Game1.viewport, Me), "bus ticket machine");
        yield return 80;
        Confirm("Bus");
        foreach (var delay in Arrive("Desert", 18, 27)) yield return delay;
        // Leave the disembarkation tile, then step back onto the stock DesertBus trigger.
        Me.Position = new Vector2(18, 29.25f) * 64;
        yield return 55;
        Me.FacingDirection = 0;
        Me.Position = new Vector2(18, 27.25f) * 64;
        yield return 85;
        Confirm("DesertBus");
        foreach (var delay in Arrive("BusStop", 22, 10)) yield return delay;
    }

    private static IEnumerable<int> MineFloor()
    {
        foreach (var delay in WaitScene("Mine")) yield return delay;
        bool duo = Scenario != "mine-floor";
        bool race = Scenario == "mine-race", resume = Scenario == "mine-resume";
        if (resume)
        {
            Check(Me.Tile == new Vector2(23, 8), "restart in mine lobby");
            Me.Position = new Vector2(23, 10.25f) * 64;
        }
        if (duo) foreach (var delay in Meet("stairs")) yield return delay;
        Me.FacingDirection = 0;
        yield return 24;
        Check(Me.Tile == new Vector2(23, 10), "at mine entrance");
        Check(Map.checkAction(new xTile.Dimensions.Location(23, 9), Game1.viewport, Me), "use mine entrance");
        yield return 90;
        Console.WriteLine($"ENTRY {Map?.NameOrUniqueName} {Map?.lastQuestionKey} menu={Game1.activeClickableMenu?.GetType().Name} move={Me.CanMove} hp={Me.health}");
        foreach (var delay in WaitScene("UndergroundMine1")) yield return delay;
        Console.WriteLine($"MINE tile={Me.Tile} name={Map.NameOrUniqueName} type={Map.GetType().Name} npc={Map.characters.Count}");
        Check(Map is StardewValley.Locations.MineShaft && Me.Tile == new Vector2(10, 4), "entered first shaft");
        if (resume)
        {
            Check(Map.characters.Count == 0 && !Map.debris.Any(d => d.item != null), "no duplicate monster or loot");
            foreach (var delay in DescendMine()) yield return delay;
            yield break;
        }
        var target = Map.characters.OfType<StardewValley.Monsters.Monster>().Single();
        Check(target.Tile == new Vector2(10, 6) && target.Health == 2 && Me.health == 100, "fresh combat state");
        Me.CurrentToolIndex = 2;
        yield return 24;
        if (duo)
        {
            foreach (var delay in Meet("underground")) yield return delay;
            Check(Map.farmers.Count() == 2, "two players on one floor");
        }
        if (First)
        {
            Me.Position = target.Position + new Vector2(0, 4);
            yield return 8;
            Me.Position = target.Position + new Vector2(0, 80);
        }
        yield return 30;
        if (duo) foreach (var delay in Meet("contact")) yield return delay;
        Check(Me.health == (First ? 99 : 100), "contact damage is private");
        Check(ChatMessages().Any(line => string.Concat(line.message.Select(part => part.message))
            .Contains("P1 HP 99/100")), "both clients see the server health notice");
        for (int remaining = 1; remaining >= 0; remaining--)
        {
            if (race && remaining == 0)
            {
                if (!First) Me.Position = new Vector2(9, 6.25f) * 64;
                Me.FacingDirection = First ? 0 : 1;
                yield return 28;
                foreach (var delay in Meet("final-blow")) yield return delay;
            }
            if (!duo || First == (remaining == 1) || race && remaining == 0)
            {
                if (!First && !race)
                {
                    Me.Position = new Vector2(11, 6.25f) * 64;
                    yield return 24;
                }
                Me.FacingDirection = First ? 0 : race ? 1 : 3;
                Check(Me.CurrentTool is StardewValley.Tools.Hoe, "equipped hoe");
                Me.CurrentTool.DoFunction(Map, (int)target.Position.X + 32, (int)target.Position.Y + 32, 0, Me);
            }
            yield return 50;
            if (duo) foreach (var delay in Meet("strike-" + remaining)) yield return delay;
            Console.WriteLine($"HIT {remaining} remaining={target.Health} hp={Me.health} count={Map.characters.Count}");
            Check(remaining > 0 ? Map.characters.Contains(target) && target.Health == 1 :
                !Map.characters.Contains(target), "client monster health");
        }
        if (race)
        {
            Console.WriteLine($"LOOT items={Map.debris.Count(d => d.item != null)} ore={Quantity("(O)378")} combat={Me.experiencePoints[4]}");
            Check(Map.debris.Count(d => d.item?.QualifiedItemId == "(O)378") == 1, "one shared ore on ground");
            foreach (var delay in Meet("pickup")) yield return delay;
            Me.Position = new Vector2(10, 6.25f) * 64;
            yield return 65;
            Check(!Map.debris.Any(d => d.item != null), "ore picked up");
            foreach (var delay in DescendMine()) yield return delay;
            yield break;
        }
        foreach (var delay in LeaveMine(10, 3, duo)) yield return delay;
    }

    private static IEnumerable<int> DescendMine()
    {
        foreach (var delay in Meet("down")) yield return delay;
        Me.Position = new Vector2(11, 7.25f) * 64;
        Me.FacingDirection = 0;
        yield return 30;
        int? tile = Map.Map.GetLayer("Buildings").Tiles[11, 6]?.TileIndex;
        Console.WriteLine($"MINE ladder={tile} depth={Me.deepestMineLevel} xp={Me.experiencePoints[3]}");
        Check(tile == 173 && Map.checkAction(new xTile.Dimensions.Location(11, 6), Game1.viewport, Me), "use ladder down");
        yield return 100;
        foreach (var delay in WaitScene("UndergroundMine2")) yield return delay;
        foreach (var delay in Meet("second-floor")) yield return delay;
        Console.WriteLine($"MINE second tile={Me.Tile} depth={Me.deepestMineLevel} shared={Game1.netWorldState.Value.LowestMineLevel}");
        Check(Me.Tile == new Vector2(4, 5) && Map.farmers.Count() == 2 &&
            Map.characters.OfType<StardewValley.Monsters.Monster>().Single().Health == 2, "second shaft and fresh target");
        Console.WriteLine($"REWARDS {Quantity("(O)378")} {Me.experiencePoints[4]} {Me.experiencePoints[3]} {Me.deepestMineLevel}");
        Check(Me.deepestMineLevel == 2 && Game1.netWorldState.Value.LowestMineLevel == 2 && Me.experiencePoints[3] == 10,
            "mine progress");
        foreach (var delay in LeaveMine(4, 4, true)) yield return delay;
    }

    private static IEnumerable<int> LeaveMine(int x, int y, bool duo)
    {
        if (duo) foreach (var delay in Meet("leave-shaft")) yield return delay;
        Me.Position = new Vector2(x, y + 1.25f) * 64;
        Me.FacingDirection = 0;
        yield return 30;
        Check(Map.checkAction(new xTile.Dimensions.Location(x, y), Game1.viewport, Me), "activate ladder up");
        yield return 30;
        Console.WriteLine($"QUESTION {Map.lastQuestionKey} menu={Game1.activeClickableMenu?.GetType().Name}");
        if (Game1.activeClickableMenu is DialogueBox question)
        {
            yield return 55;
            Check(Map.lastQuestionKey == "ExitMine", "leave mine question");
            var leave = question.responseCC[0].bounds.Center;
            question.performHoverAction(leave.X, leave.Y);
            question.receiveLeftClick(leave.X, leave.Y);
        }
        yield return 90;
        foreach (var delay in WaitScene("Mine")) yield return delay;
        Check(Me.Tile == new Vector2(23, 8), "mine lobby landing");
        if (duo) foreach (var delay in Meet("mine-return")) yield return delay;
    }

    private static IEnumerable<int> EnterStore(bool blocked)
    {
        foreach (var delay in WaitScene("Town")) yield return delay;
        Check(Me.Tile == new Vector2(44, 57), "outside store");
        Me.FacingDirection = 0;
        Check(Map.checkAction(new xTile.Dimensions.Location(44, 56), Game1.viewport, Me), "open general store");
        yield return 120;
        foreach (var delay in WaitScene(blocked ? "Town" : "SeedShop")) yield return delay;
        if (blocked)
        {
            Check(Me.Tile == new Vector2(44, 57), "unavailable door retains position");
            yield break;
        }
        Check(Me.Tile == new Vector2(6, 29), "shop landing");
        var owner = Map.characters.Single(n => n.Name == "Pierre");
        // Each step is shorter than the normal server displacement limit.
        foreach (var y in new[] { 26, 23, 20, 17 })
        {
            Me.Position = new Vector2(5, y + .25f) * 64;
            yield return 18;
        }
        Me.FacingDirection = 3;
        Check(owner.checkAction(Me, Map), "storekeeper interaction");
        yield return 36;
        Check(Game1.activeClickableMenu is DialogueBox && Game1.currentSpeaker == owner, "storekeeper dialogue");
        foreach (var delay in FinishConversation()) yield return delay;
        if (Scenario == "resident-gift")
        {
            foreach (var delay in GiveWood(owner, retry: false)) yield return delay;
            yield break;
        }
        Me.Position = new Vector2(4, 19.25f) * 64;
        Me.FacingDirection = 0;
        yield return 42;
        Check(Me.Money == 100 && Quantity("(O)472") == 10, "before purchase");
        foreach (var delay in BuySeed("(O)472", 5, 80, 11)) yield return delay;
    }

    private static IEnumerable<int> GiftAfterRestart()
    {
        foreach (var delay in WaitScene("SeedShop")) yield return delay;
        Check(Me.Tile == new Vector2(5, 17) && Game1.dayOfMonth == 1, "same day and spot after restart");
        var owner = Map.characters.Single(n => n.Name == "Pierre");
        foreach (var delay in GiveWood(owner, retry: true)) yield return delay;
    }

    private static IEnumerable<int> GiveWood(NPC owner, bool retry)
    {
        // The client's local predictions use different points. Wait for the
        // authoritative response before selecting the gift or exiting the game.
        bool Matches(bool gifted) =>
            Me.friendshipData.TryGetValue(owner.Name, out var bond) && bond.TalkedToToday &&
            bond.Points == (gifted ? 300 : 50) && bond.GiftsToday == (gifted ? 1 : 0) &&
            bond.GiftsThisWeek == bond.GiftsToday && (!gifted || bond.LastGiftDate?.DayOfMonth == 1) &&
            Quantity("(O)388") == (gifted ? 9 : 10);
        for (int i = 0; i < 100 && !Matches(retry); i++) yield return 2;
        Check(Matches(retry), retry ? "saved greeting, gift and score" : "server acknowledged greeting");
        Me.CurrentToolIndex = 0;
        Me.FacingDirection = 3;
        yield return 48;
        Check(Me.ActiveObject?.QualifiedItemId == "(O)388", "selected wood");
        bool handled = owner.checkAction(Me, Map);
        yield return 48;
        if (!retry)
            Check(handled && Game1.activeClickableMenu is DialogueBox && Game1.currentSpeaker == owner, "gift dialogue");
        // A second offer can be refused locally with a short HUD message.
        foreach (var delay in FinishConversation()) yield return delay;
        yield return 48;
        for (int i = 0; i < 100 && !Matches(true); i++) yield return 2;
        Check(Matches(true), retry ? "same-day repeat kept one gift" : "one wood consumed and friendship saved");
        Console.WriteLine($"RESIDENT retry={retry} points={Me.friendshipData[owner.Name].Points} wood={Quantity("(O)388")}");
    }

    private static IEnumerable<int> Vendor()
    {
        bool fish = Scenario == "fish-counter";
        foreach (var delay in WaitScene(fish ? "FishShop" : "Blacksmith")) yield return delay;
        Me.FacingDirection = 0;
        yield return 24;
        string id = fish ? "(O)685" : "(O)378";
        Check(Me.Money == 500 && Quantity(id) == 0 && Me.Items[9] == null, "vendor starting state");
        var tile = fish ? new xTile.Dimensions.Location(5, 5) : new xTile.Dimensions.Location(3, 14);
        Check(Map.checkAction(tile, Game1.viewport, Me), "open vendor");
        yield return 45;
        Console.WriteLine($"MENU {Game1.activeClickableMenu?.GetType().Name} {Map.lastQuestionKey}");
        if (!fish && Game1.activeClickableMenu is DialogueBox)
        {
            Check(Map.lastQuestionKey == "Blacksmith", "vendor question");
            Game1.exitActiveMenu();
            Check(Map.answerDialogue(new Response("Shop", "")), "select shop");
            yield return 50;
        }
        Check(Game1.activeClickableMenu is ShopMenu, "shop menu " + id);
        var shop = (ShopMenu)Game1.activeClickableMenu;
        int index = shop.forSale.FindIndex(item => item.QualifiedItemId == id);
        Console.WriteLine($"LIST index={index} slots={shop.forSaleButtons.Count}");
        Check(index >= 0 && index < shop.forSaleButtons.Count, "vendor product");
        var buy = shop.forSaleButtons[index].bounds.Center;
        shop.receiveLeftClick(buy.X, buy.Y);
        yield return 24;
        Check(shop.heldItem?.QualifiedItemId == id && shop.heldItem.Stack == 1, "vendor purchase on cursor");
        var slot = shop.inventory.inventory[9].bounds.Center;
        shop.receiveLeftClick(slot.X, slot.Y);
        yield return 90;
        Console.WriteLine($"SHOP gold={Me.Money} quantity={Quantity(id)} held={shop.heldItem?.Stack}");
        Check(shop.heldItem == null && Me.Money == (fish ? 495 : 425) && Quantity(id) == 1, "vendor settlement");
        Game1.exitActiveMenu();
        yield return 30;
    }

    private static IEnumerable<int> Retail()
    {
        foreach (var delay in WaitScene("SeedShop")) yield return delay;
        Me.FacingDirection = 0;
        yield return 24;
        Check(Me.Tile == new Vector2(4, 19) && Me.Money == 500 && Quantity("(O)24") == 2 &&
              Quantity("(O)472") == 10, "retail initial state");
        foreach (var delay in BuySeed("(O)472", 5, 480, 11)) yield return delay;
        Check(Map.checkAction(new xTile.Dimensions.Location(4, 18), Game1.viewport, Me), "reopen counter");
        yield return 48;
        Check(Game1.activeClickableMenu is ShopMenu, "sale menu");
        var shop = (ShopMenu)Game1.activeClickableMenu;
        Check(Me.Items[9]?.QualifiedItemId == "(O)24", "two parsnips in sale slot");
        var slot = shop.inventory.inventory[9].bounds.Center;
        shop.receiveLeftClick(slot.X, slot.Y);
        yield return 120;
        Console.WriteLine($"SALE gold={Me.Money} parsnips={Quantity("(O)24")} held={shop.heldItem?.Stack}");
        Check(shop.heldItem == null && Me.Money == 550 && Quantity("(O)24") == 0 &&
              Quantity("(O)472") == 11, "one purchase and one two-item sale");
        Game1.exitActiveMenu();
        yield return 30;
    }

    private static IEnumerable<int> ShopAfterRestart()
    {
        foreach (var delay in WaitScene("SeedShop")) yield return delay;
        Check(Me.Tile == new Vector2(4, 19) && Me.Money == 80 && Quantity("(O)472") == 11 &&
            Quantity("(O)473") == 3, "one saved purchase on rejoin");
        Me.FacingDirection = 0;
        yield return 24;
        foreach (var delay in BuySeed("(O)473", 6, 20, 4)) yield return delay;
    }

    private static IEnumerable<int> LeaveCenter()
    {
        foreach (var delay in WaitScene("CommunityCenter")) yield return delay;
        Check(Map is StardewValley.Locations.CommunityCenter, "restored the interactive Community Center");
        foreach (var delay in Cross(32, 23, 2, "Town")) yield return delay;
    }

    private static IEnumerable<int> BuySeed(string id, int bagSlot, int gold, int seeds)
    {
        Check(Map.checkAction(new xTile.Dimensions.Location(4, 18), Game1.viewport, Me), "counter action");
        yield return 48;
        Check(Game1.activeClickableMenu is ShopMenu, "vanilla shop menu");
        var shop = (ShopMenu)Game1.activeClickableMenu;
        int index = shop.forSale.FindIndex(item => item.QualifiedItemId == id);
        Check(index >= 0 && index < shop.forSaleButtons.Count, "seed listing");
        var buy = shop.forSaleButtons[index].bounds.Center;
        shop.receiveLeftClick(buy.X, buy.Y);
        yield return 24;
        Check(shop.heldItem?.QualifiedItemId == id && shop.heldItem.Stack == 1, "one seed on cursor");
        var slot = shop.inventory.inventory[bagSlot].bounds.Center;
        shop.receiveLeftClick(slot.X, slot.Y);
        yield return 90;
        Console.WriteLine($"SHOP after gold={Me.Money} seeds={Quantity(id)} held={shop.heldItem?.Stack}");
        Check(shop.heldItem == null && Me.Money == gold && Quantity(id) == seeds, "purchased one seed");
        Game1.exitActiveMenu();
        yield return 30;
    }

    private static IEnumerable<int> Cross(int x, int y, int facing, string to)
    {
        var start = Map;
        Console.WriteLine($"CROSS {start.NameOrUniqueName} -> {to} from {x},{y}");
        Me.Position = new Vector2(x, y + .25f) * 64;
        Me.FacingDirection = facing;
        yield return 14;
        foreach (var delay in WalkToExit(start, facing)) yield return delay;
        foreach (var delay in WaitScene(to)) yield return delay;
    }

    private static IEnumerable<int> WalkToExit(GameLocation start, int facing)
    {
        for (int i = 0; i < 90 && Map == start && Me.CanMove && !Game1.fadeToBlack; ++i)
        {
            Me.SetMovingUp(facing == 0);
            Me.SetMovingRight(facing == 1);
            Me.SetMovingDown(facing == 2);
            Me.SetMovingLeft(facing == 3);
            Me.MovePosition(Game1.currentGameTime, Game1.viewport, start);
            yield return 0;
        }
        Me.Halt();
    }

    private static IEnumerable<int> LockedExit(string from, int x, int y, int facing, string destination, string hint)
    {
        foreach (var delay in WaitScene(from)) yield return delay;
        Check(Me.Tile == new Vector2(x, y) && Me.Money == 5000 && Map.warps.Any(w => w.TargetName == destination),
            "start at locked exit " + destination);
        var inventory = Me.Items.Select(item => (item?.QualifiedItemId, item?.Stack, item?.Quality)).ToArray();
        var initialMessages = ChatMessages().ToArray();
        Me.FacingDirection = facing;
        yield return 14;
        foreach (var delay in WalkToExit(Map, facing)) yield return delay;
        yield return 120;
        Check(Map?.NameOrUniqueName == from, "refuse " + destination);
        foreach (var delay in WaitScene(from)) yield return delay;
        Console.WriteLine($"RESTORED {from} {Me.Position} tile={Me.Tile}");
        foreach (var line in ChatMessages().Except(initialMessages))
            Console.WriteLine("NOTICE " + string.Concat(line.message.Select(part => part.message)));
        Check(ChatMessages().Except(initialMessages).Any(line =>
            string.Concat(line.message.Select(part => part.message)).Contains(hint, StringComparison.OrdinalIgnoreCase)),
            "private notice for " + destination);
        Check(Me.Tile.X == x && Math.Abs(Me.Tile.Y - y) <= 1, "restored beside " + destination);
        Check(Me.Money == 5000 && inventory.SequenceEqual(Me.Items.Select(item =>
            (item?.QualifiedItemId, item?.Stack, item?.Quality))), "money and bag unchanged");
        // Move back from the trigger. A successful reload alone does not prove that control was released.
        var before = Me.Position;
        for (int i = 0; i < 10; ++i)
        {
            Me.SetMovingUp(facing == 2);
            Me.SetMovingDown(facing == 0);
            Me.MovePosition(Game1.currentGameTime, Game1.viewport, Map);
            yield return 0;
        }
        Me.Halt();
        yield return 40;
        Check(Me.CanMove && Game1.multiplayerMode == 1 && Map.NameOrUniqueName == from &&
            (facing == 0 ? Me.Position.Y > before.Y : Me.Position.Y < before.Y), "move after denial");
        Console.WriteLine($"POSITION {Me.Position.X / 64} {Me.Position.Y / 64}");
    }

    private static IEnumerable<int> FinishConversation()
    {
        for (int i = 0; i < 18 && Game1.activeClickableMenu is DialogueBox dialog; i++)
        {
            dialog.receiveLeftClick(0, 0);
            yield return 22;
        }
        yield return 25;
        Check(Me.CanMove && !Game1.dialogueUp && Game1.activeClickableMenu == null, "dialogue released player");
    }

    private static IEnumerable<int> Visit(string name, int doorX, int doorY, int insideX, int insideY)
    {
        var street = Map.NameOrUniqueName;
        Console.WriteLine($"DOOR {street} -> {name}");
        Me.Position = new Vector2(doorX, doorY + 1.25f) * 64;
        Me.FacingDirection = 0;
        yield return 18;
        Check(Map.checkAction(new xTile.Dimensions.Location(doorX, doorY), Game1.viewport, Me), "open " + name);
        foreach (var delay in WaitScene(name)) yield return delay;
        Check(Me.Tile == new Vector2(insideX, insideY), "landing " + name);
        if (name != "SeedShop")
        {
            var npc = Map.characters.Single();
            Me.Position = npc.Position + new Vector2(64, 16);
            Me.FacingDirection = 3;
            yield return 18;
            Check(npc.checkAction(Me, Map), "interact " + npc.Name);
            yield return 36;
            Check(Game1.activeClickableMenu is DialogueBox && Game1.currentSpeaker == npc, "dialogue " + npc.Name);
            foreach (var delay in FinishConversation()) yield return delay;
        }
        foreach (var delay in Cross(insideX, insideY, 2, street)) yield return delay;
    }

    private static IEnumerable<int> Tour()
    {
        foreach (var delay in WaitScene("Town")) yield return delay;
        if (Scenario == "town-tour")
        {
            foreach (var delay in Visit("SeedShop", 44, 56, 6, 29)) yield return delay;
            foreach (var delay in Visit("Hospital", 36, 55, 10, 19)) yield return delay;
            foreach (var delay in Visit("SamHouse", 10, 85, 4, 23)) yield return delay;
            foreach (var delay in Visit("HaleyHouse", 20, 88, 2, 24)) yield return delay;
            foreach (var delay in Visit("Blacksmith", 94, 81, 5, 19)) yield return delay;
            foreach (var delay in Visit("Saloon", 45, 70, 14, 24)) yield return delay;
            foreach (var delay in Cross(53, 22, 0, "CommunityCenter")) yield return delay;
            foreach (var delay in Cross(32, 23, 2, "Town")) yield return delay;
        }
        else if (Scenario == "coast")
        {
            foreach (var delay in Cross(2, 54, 3, "BusStop")) yield return delay;
            foreach (var delay in Cross(29, 16, 0, "Desert")) yield return delay;
            foreach (var delay in Cross(33, 29, 0, "BusStop")) yield return delay;
            foreach (var delay in Cross(42, 24, 1, "Town")) yield return delay;
            foreach (var delay in Cross(54, 107, 2, "Beach")) yield return delay;
            foreach (var delay in Visit("FishShop", 30, 33, 5, 9)) yield return delay;
            foreach (var delay in Cross(12, 37, 2, "IslandSouth")) yield return delay;
            foreach (var delay in Cross(21, 41, 2, "Beach")) yield return delay;
            foreach (var delay in Cross(38, 2, 0, "Town")) yield return delay;
        }
        else
        {
            foreach (var delay in Cross(81, 2, 0, "Mountain")) yield return delay;
            foreach (var delay in Visit("ScienceHouse", 12, 25, 6, 24)) yield return delay;
            foreach (var delay in Cross(54, 5, 0, "Mine")) yield return delay;
            var monster = Map.characters.OfType<StardewValley.Monsters.Monster>().Single();
            Check(monster.Health == 2, "training target");
            Game1.chatBox.textBoxEnter("!attack");
            yield return 76;
            Check(monster.Health == 1, "first hit");
            Game1.chatBox.textBoxEnter("!attack");
            yield return 60;
            Check(!Map.characters.OfType<StardewValley.Monsters.Monster>().Any(), "target defeated");
            foreach (var delay in Cross(18, 13, 2, "Mountain")) yield return delay;
            foreach (var delay in Cross(15, 38, 2, "Town")) yield return delay;
            foreach (var delay in Cross(2, 91, 3, "Forest")) yield return delay;
            foreach (var delay in Visit("AnimalShop", 90, 15, 13, 19)) yield return delay;
            foreach (var delay in Cross(2, 7, 3, "Woods")) yield return delay;
            foreach (var delay in Cross(57, 15, 1, "Forest")) yield return delay;
            foreach (var delay in Cross(117, 25, 1, "Town")) yield return delay;
        }
    }
}
