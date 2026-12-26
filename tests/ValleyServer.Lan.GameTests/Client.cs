using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Network;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

// This observer runs inside the installed game's normal update/render loop.
// It uses the LAN menu and game interactions. No packets are built by the test.
sealed partial class Client : GameComponent
{
    private sealed class Neutral : InputState
    {
        public override KeyboardState GetKeyboardState() => new KeyboardState();
        public override MouseState GetMouseState() => new MouseState();
    }

    private static readonly string Scenario = Environment.GetEnvironmentVariable("CASE");
    private static readonly string Sync = Environment.GetEnvironmentVariable("SYNC_DIR");
    private static readonly bool First = Environment.GetEnvironmentVariable("ROLE") == "1";
    private static Farmer Me => Game1.player;
    private static GameLocation Map => Game1.currentLocation;
    private static readonly Vector2 Tile = new Vector2(60, 18);
    private static int Quantity(string id) => Me.Items.Where(i => i?.QualifiedItemId == id).Sum(i => i.Stack);
    private int frames;
    private bool selected;
    private bool exiting;
    private FarmhandMenu menu;
    private IEnumerator<int> script;
    private int wait;

    private readonly bool keepInput;
    private Client(Game game, bool keepInput = false) : base(game) => this.keepInput = keepInput;

    private static void ObserveConnection()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.WriteLine($"ASSEMBLY {typeof(Game1).Assembly.GetName().Version}");
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            var stack = e.Exception.StackTrace;
            if (stack?.Contains("processIncomingMessage") == true || stack?.Contains("readActiveLocation") == true)
                Console.WriteLine("NETWORK_ERROR " + e.Exception);
        };
    }

    public static void Main()
    {
        ObserveConnection();
        using var game = new GameRunner();
        GameRunner.instance = game;
        game.Components.Add(new Client(game));
        game.Run();
    }

    public override void Update(GameTime time)
    {
        if (exiting)
        {
            if (Game1.gameMode == 0 && Game1.activeClickableMenu is TitleMenu)
            {
                Console.WriteLine("RETURNED_TO_TITLE");
                Console.Out.Flush();
                Game.Exit();
            }
            return;
        }
        frames++;
        // A newly created profile can still be applying its display settings
        // when the title screen first appears, especially under SMAPI.
        if (TestingRoster && Game1.options != null) Game1.options.pauseWhenOutOfFocus = false;
        if (menu == null && (TestingRoster
                ? frames >= 120 && Game1.gameMode == 0 && Game1.activeClickableMenu is TitleMenu
                : frames == 30))
        {
            if (!keepInput && Game1.input is not Neutral) Game1.input = new Neutral();
            string address = TestingRoster ? Environment.GetEnvironmentVariable("TEST_SERVER") : "127.0.0.1";
            if (IsNinth)
            {
                // Let the game populate the Join tab on its next update.
                if (TitleMenu.subMenu is not JoinMenu join)
                {
                    TitleMenu.subMenu = new JoinMenu();
                    return;
                }
                menu = join.JoinLan(address);
                if (menu == null) return;
            }
            else TitleMenu.subMenu = menu = new FarmhandMenu(new LidgrenClient(address));
        }
        if (!selected && menu != null && menu.MenuSlots.Count > 0)
        {
            if (TestingRoster && !ReadyToSelect()) return;
            selected = true;
            menu.MenuSlots[TestingRoster && !Rejoining ? (RoleNumber - 1) % 2 : 0].Activate();
        }
        if (script == null)
        {
            if (frames % 600 == 0)
                Console.WriteLine($"JOIN WAIT selected={selected} offer={menu?.MenuSlots.Count} current={menu != null && TitleMenu.subMenu == menu} mode={Game1.gameMode} multiplayer={Game1.multiplayerMode} menu={Game1.activeClickableMenu?.GetType().Name}");
            if (Game1.gameMode != 3 || Game1.multiplayerMode != 1) return;
            Console.WriteLine($"JOINED {Me.UniqueMultiplayerID} {Map.NameOrUniqueName} day={Game1.dayOfMonth}");
            Check(Me.UniqueMultiplayerID == (TestingRoster ? RoleNumber : First ? 1 : 2), "role");
            script = Run().GetEnumerator();
        }
        if (Scenario is "intro-probe" or "intro-complete") ObserveIntro();
        if (wait > 0) { wait--; return; }
        if (script.MoveNext()) { wait = script.Current; return; }
        exiting = true;
        Game1.ExitToTitle(null);
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("FAILED " + label);
        Console.WriteLine("CHECK " + label);
    }

    // Files coordinate the two test drivers only. State assertions read game objects.
    private static IEnumerable<int> Meet(string step)
    {
        string prefix = Path.Combine(Sync, step);
        using (File.Create(prefix + (First ? ".1" : ".2"))) { }
        Console.WriteLine("WAIT " + step);
        while (!File.Exists(prefix + (First ? ".2" : ".1"))) yield return 1;
        yield return 12;
    }

    private static IEnumerable<int> Run()
    {
        var solo = Scenario switch
        {
            "capacity" or "capacity-resume" => CheckFullFarm(),
            "ninth-visit" => CheckNinthVisit(),
            "store" or "unavailable" or "demo" or "resident-gift" => EnterStore(Scenario == "unavailable"),
            "vault-menu" => PayAtVault(),
            "center-offer" or "center-build" or "center-return" => DonateAtCenter(),
            "boat-ferry" => PassengerFerry(),
            "boat-repair" => RepairDock(),
            "center-scroll" => CenterScroll(),
            "wizard-visit" => WizardVisit(),
            "passenger-bus" or "passenger-bus-separate" => PassengerBus(),
            "mine-floor" or "mine-duo" or "mine-race" or "mine-resume" => MineFloor(),
            "fish-counter" or "smith-counter" => Vendor(),
            "retail" or "retail-separate" => Retail(),
            "store-resume" => ShopAfterRestart(),
            "resident-gift-resume" => GiftAfterRestart(),
            "intro-probe" or "intro-complete" => IntroProbe(),
            "intro-return" => RevisitCenter(),
            "center-resume" => LeaveCenter(),
            "locked-center" => LockedExit("Town", 53, 22, 0, "CommunityCenter", "Community Center"),
            "locked-desert" => LockedExit("BusStop", 29, 16, 0, "Desert", "Desert"),
            "unticketed-desert" => LockedExit("BusStop", 29, 16, 0, "Desert", "Ticket required"),
            "unticketed-island" => LockedExit("Beach", 12, 37, 2, "IslandSouth", "Ticket required"),
            "locked-island" => LockedExit("Beach", 12, 37, 2, "IslandSouth", "Island"),
            "town-tour" or "coast" or "inland" => Tour(),
            _ => null
        };
        if (solo != null)
        {
            foreach (var delay in solo) yield return delay;
            Console.WriteLine("PASS " + Scenario);
            yield break;
        }
        while (Map == null || Map.farmers.Count() < 2 || !Me.CanMove || Game1.fadeToBlack) yield return 2;
        foreach (var delay in Meet("ready")) yield return delay;
        Check(Map.NameOrUniqueName == "Farm" && Map.farmers.Any(p => p.UniqueMultiplayerID == (First ? 2 : 1)), "peer");
        var actions = Scenario switch
        {
            "cultivate" => Cultivate(true),
            "rejoin" => Cultivate(false),
            "chest" => Transfer(),
            "drop" => Discard(),
            "overnight" => Overnight(),
            "harvest" => Harvest(),
            "forced" => Forced(false),
            "mixed" => Forced(true),
            "travel" => Travel(),
            "machines" => Machines(),
            "chat" => Chat(),
            _ => throw new InvalidOperationException(Scenario)
        };
        foreach (var delay in actions) yield return delay;
        foreach (var delay in Meet("complete")) yield return delay;
        Console.WriteLine("PASS " + Scenario);
    }

    private static List<ChatMessage> ChatMessages() =>
        (List<ChatMessage>)typeof(ChatBox).GetField("messages",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Public).GetValue(Game1.chatBox);

    private static IEnumerable<int> Chat()
    {
        var messages = ChatMessages();
        int Lines(string marker) => messages.Count(m => string.Concat(m.message.Select(part => part.message)).Contains(marker));
        var other = Map.farmers.Single(f => f != Me);
        if (First) Game1.chatBox.textBoxEnter("一起种田 orchard-team");
        yield return 42;
        Check(Lines("一起种田 orchard-team") == 1, "one team message");
        foreach (var delay in Meet("chat-team")) yield return delay;
        if (!First) Game1.chatBox.textBoxEnter("/message Farmhand orchard-whisper");
        yield return 44;
        foreach (var line in messages) Console.WriteLine("CHAT " + string.Concat(line.message.Select(p => p.message)));
        Check(Lines("orchard-whisper") == 1, "one private message");
        foreach (var delay in Meet("private")) yield return delay;
        Me.netDoEmote(First ? "heart" : "happy");
        for (int i = 0; i < 100 && other.CurrentEmote != (First ? 32 : 20); i++) yield return 1;
        Check(Me.CurrentEmote == (First ? 20 : 32) && other.CurrentEmote == (First ? 32 : 20), "peer emote");
    }

    private static void Place(int x, int y)
    {
        var item = Me.ActiveObject;
        Check(item.placementAction(Map, x * 64 + 32, y * 64 + 32, Me), "place " + item.QualifiedItemId);
        Me.reduceActiveItemByOne();
    }

    private static IEnumerable<int> Cultivate(bool plant)
    {
        if (plant)
        {
            int x = First ? 60 : 61;
            Me.CurrentToolIndex = 2;
            yield return 24;
            ((Hoe)Me.Items[2]).DoFunction(Map, x * 64 + 32, 18 * 64 + 32, 0, Me);
            yield return 34;
            Me.CurrentToolIndex = First ? 7 : 8;
            yield return 24;
            Place(x, 18);
            yield return 34;
            Me.CurrentToolIndex = First ? 5 : 6;
            yield return 24;
            Place(x, 18);
            foreach (var delay in Meet("planted")) yield return delay;
            Me.CurrentToolIndex = 3;
            yield return 32;
            ((WateringCan)Me.Items[3]).DoFunction(Map, (First ? 61 : 60) * 64 + 32, 18 * 64 + 32, 0, Me);
            foreach (var delay in Meet("watered")) yield return delay;
        }
        yield return 64;
        for (int i = 0; i < 2; i++)
        {
            var soil = (HoeDirt)Map.terrainFeatures[Tile + new Vector2(i, 0)];
            Check(soil.state.Value == 1 && soil.fertilizer.Value == (i == 0 ? "(O)368" : "(O)370")
                && soil.crop?.netSeedIndex.Value == (i == 0 ? "472" : "473"), "crop " + i);
        }
        Check(Me.Stamina == 266 && ((WateringCan)Me.Items[3]).WaterLeft == 5, "tool costs");
        Check(Quantity("(O)472") == (First ? 9 : 10) && Quantity("(O)473") == (First ? 3 : 2)
            && Quantity("(O)368") == (First ? 4 : 5) && Quantity("(O)370") == (First ? 3 : 2), "inventory");
    }

    private static IEnumerable<int> Transfer()
    {
        if (First)
        {
            Me.CurrentToolIndex = 4;
            yield return 30;
            Place(60, 18);
        }
        foreach (var delay in Meet("placed")) yield return delay;
        yield return 38;
        Me.CurrentToolIndex = 2;
        var chest = (Chest)Map.objects[Tile];
        var mutex = chest.GetMutex();
        if (First) mutex.RequestLock(chest.performOpenChest);
        yield return 52;
        foreach (var delay in Meet("locked")) yield return delay;
        Check(mutex.IsLocked() && mutex.IsLockHeld() == First, "exclusive lock");
        if (!First) mutex.RequestLock(chest.performOpenChest);
        yield return 40;
        Check((Game1.activeClickableMenu is ItemGrabMenu) == First, "exclusive menu");
        if (First)
        {
            chest.playerChoiceColor.Value = new Color(7, 123, 190);
            var stack = Me.Items[0];
            Me.Items[0] = null;
            chest.grabItemFromInventory(stack, Me);
            yield return 68;
            Game1.exitActiveMenu();
        }
        foreach (var delay in Meet("closed")) yield return delay;
        yield return 42;
        Check(!mutex.IsLocked() && chest.playerChoiceColor.Value == new Color(7, 123, 190), "closed and colored");
        if (!First)
        {
            mutex.RequestLock(chest.performOpenChest);
            yield return 60;
            Check(mutex.IsLockHeld() && Game1.activeClickableMenu is ItemGrabMenu, "new owner");
            var stack = chest.GetItemsForPlayer().Single(i => i != null);
            Check(stack.QualifiedItemId == "(O)388" && stack.Stack == 10, "contents");
            chest.grabItemFromChest(stack, Me);
            Me.addItemToInventoryBool(stack);
            yield return 65;
            Game1.exitActiveMenu();
        }
        foreach (var delay in Meet("withdrawn")) yield return delay;
        yield return 40;
        Check(!mutex.IsLocked() && Quantity("(O)388") == (First ? 0 : 20), "transfer");
    }

    private static IEnumerable<int> GoHome()
    {
        Game1.warpFarmer("Cabin", 3, 8, 2, true);
        while (Map?.NameOrUniqueName != "Cabin" || !Me.CanMove || Game1.fadeToBlack) yield return 3;
    }

    private static IEnumerable<int> RequestSleep(bool fromDoor)
    {
        int x = First ? 5 : 9;
        var spot = new Vector2(x, 7);
        Check(Map.furniture.OfType<BedFurniture>().Any(b => b.GetBedSpot() == new Point(x, 7)), "bed " + x);
        if (fromDoor)
        {
            Me.Position = new Vector2(3, 8) * 64;
            yield return 24;
            Me.Position = new Vector2(First ? 5 : 6, 8) * 64;
        }
        else Me.Position = new Vector2(x - 1, 9) * 64;
        yield return 30;
        Me.Position = new Vector2(x - 2, 7.25f) * 64;
        yield return 15;
        // Use the same tile collision and touch-action path for both windows.
        for (int step = 0; step < 58 && Game1.activeClickableMenu == null && Me.Tile.X <= x; step++)
        {
            Me.SetMovingRight(true);
            Me.MovePosition(Game1.currentGameTime, Game1.viewport, Map);
            yield return 0;
        }
        Me.SetMovingRight(false);
        yield return 26;
        Console.WriteLine($"BED {Me.Tile} {Me.Position} {Game1.activeClickableMenu} {Map.lastQuestionKey}");
        Check(Me.isInBed.Value && Me.Tile == spot, "in bed");
        Check(Game1.activeClickableMenu is DialogueBox && Map.lastQuestionKey == "Sleep", "sleep dialogue");
        ((DialogueBox)Game1.activeClickableMenu).receiveKeyPress(Keys.Y);
    }

    private static IEnumerable<int> Wake(int day)
    {
        int x = First ? 5 : 9;
        while (Game1.dayOfMonth != day || Game1.newDay || Game1.fadeToBlack || !Me.CanMove ||
            Game1.activeClickableMenu != null || !Game1.netReady.IsReady("wakeup")) yield return 4;
        foreach (var delay in Meet("awake-" + day)) yield return delay;
        yield return 46;
        Check(Game1.MasterPlayer.stats.DaysPlayed == day && Game1.timeOfDay >= 600 && Game1.timeOfDay < 700,
            "morning " + day);
        var peer = Map.farmers.Single(f => f.UniqueMultiplayerID == (First ? 2 : 1));
        Console.WriteLine($"WAKE {Me.Position} peer={peer.Position}");
        Check(Me.Position == new Vector2(x - 1, 7.5f) * 64 &&
            peer.Position == new Vector2(First ? 8 : 4, 7.5f) * 64, "wake positions");
        Console.WriteLine($"MORNING {day} {Game1.isRaining} {Game1.weatherForTomorrow} {Me.DailyLuck}");
    }

    private static IEnumerable<int> GoOutside(int day)
    {
        Game1.warpFarmer("Farm", First ? 60 : 61, 17, 2, false);
        while (Map?.NameOrUniqueName != "Farm" || !Me.CanMove || Game1.fadeToBlack) yield return 3;
        foreach (var delay in Meet("returned-" + day)) yield return delay;
    }

    private static IEnumerable<int> Overnight()
    {
        foreach (var delay in GoHome()) yield return delay;
        foreach (int day in new[] { 2, 3 })
        {
            foreach (var delay in Meet("home-" + day)) yield return delay;
            foreach (var delay in RequestSleep(day == 2)) yield return delay;
            foreach (var delay in Wake(day)) yield return delay;
        }
        foreach (var delay in GoOutside(3)) yield return delay;
        Me.CurrentToolIndex = 2;
        yield return 24;
        ((Hoe)Me.Items[2]).DoFunction(Map, (First ? 60 : 61) * 64 + 32, 18 * 64 + 32, 0, Me);
        Console.WriteLine($"TILL stamina={Me.Stamina} inBed={Me.isInBed.Value} moving={Me.CanMove}");
        foreach (var delay in Meet("tilled")) yield return delay;
        yield return 65;
        Console.WriteLine($"FARM stamina={Me.Stamina} tile={Me.Tile} soil={string.Join(" ", Map.terrainFeatures.Pairs.Where(f => f.Value is HoeDirt).Select(f => f.Key))}");
        Check(Map.terrainFeatures.TryGetValue(Tile, out var left) && left is HoeDirt &&
            Map.terrainFeatures.TryGetValue(Tile + Vector2.UnitX, out var right) && right is HoeDirt, "post-sleep farming");
        Check(Me.Stamina == 268, "post-sleep tool cost");
    }

    private static IEnumerable<int> Forced(bool mixed)
    {
        Check(Game1.dayOfMonth == 1 && Game1.timeOfDay >= 2530, "late arrival");
        if (mixed && First)
        {
            foreach (var delay in GoHome()) yield return delay;
            foreach (var delay in RequestSleep(true)) yield return delay;
            yield return 48;
            Check(Game1.activeClickableMenu is ReadyCheckDialog && Game1.dayOfMonth == 1, "waiting alone");
        }
        foreach (var delay in Wake(2)) yield return delay;
        Check(Map.NameOrUniqueName == "Cabin" && Map.farmers.Count() == 2 && Me.CanMove, "forced return");
    }

    private static HoeDirt Soil(Vector2 tile) => (HoeDirt)Map.terrainFeatures[tile];

    private static IEnumerable<int> Harvest()
    {
        foreach (var delay in Cultivate(true)) yield return delay;
        for (int day = 2; day <= 5; day++)
        {
            foreach (var delay in GoHome()) yield return delay;
            foreach (var delay in Meet("home-" + day)) yield return delay;
            foreach (var delay in RequestSleep(true)) yield return delay;
            foreach (var delay in Wake(day)) yield return delay;
            foreach (var delay in GoOutside(day)) yield return delay;
            yield return 42;
            var a = Soil(Tile);
            var b = Soil(Tile + Vector2.UnitX);
            Console.WriteLine($"GROW {day} phase={a.crop?.currentPhase.Value},{b.crop?.currentPhase.Value} wet={a.state.Value},{b.state.Value}");
            Check(a.crop?.currentPhase.Value == (day >= 4 ? 4 : day - 1) &&
                  b.crop?.currentPhase.Value == (day >= 5 ? 5 : day - 1), "growth " + day);
            Check(b.state.Value == 1 && (day != 3 || a.state.Value == 1), "moisture " + day);
            if (day < 4 && First && a.state.Value == 0)
            {
                Me.CurrentToolIndex = 3;
                yield return 26;
                ((WateringCan)Me.Items[3]).DoFunction(Map, 60 * 64 + 32, 18 * 64 + 32, 0, Me);
            }
            foreach (var delay in Meet("field-" + day)) yield return delay;
            yield return 42;
            if (day < 4) Check(Soil(Tile).state.Value == 1, "water " + day);
        }

        var target = First ? Tile : Tile + Vector2.UnitX;
        Check(Soil(target).performUseAction(target), "harvest interaction");
        foreach (var delay in Meet("picked")) yield return delay;
        yield return 124;
        Console.WriteLine($"HARVEST xp={Me.experiencePoints[0]} turnip={Quantity("(O)24")} beans={Quantity("(O)188")}");
        Check(Soil(Tile).crop == null && Soil(Tile + Vector2.UnitX).crop?.dayOfCurrentPhase.Value == 2,
            "once-only harvest and regrowth");
        Check(Quantity("(O)24") == (First ? 1 : 0) && Quantity("(O)188") == (First ? 0 : 2) &&
              Me.experiencePoints[0] == (First ? 8 : 9), "harvested items and experience");
    }

    private static IEnumerable<int> Travel()
    {
        var building = Map.buildings.Single(b => b.GetIndoors()?.NameOrUniqueName == "Cabin");
        var door = building.getPointForHumanDoor();
        Me.Position = new Vector2(door.X, door.Y + 1.25f) * 64;
        Me.FacingDirection = 0;
        yield return 24;
        Check(Map.checkAction(new xTile.Dimensions.Location(door.X, door.Y), Game1.viewport, Me), "open cabin door");
        while (Map?.NameOrUniqueName != "Cabin" || !Me.CanMove || Game1.fadeToBlack) yield return 2;
        foreach (var delay in Meet("inside")) yield return delay;
        yield return 24;
        Check(Map.farmers.Count() == 2 && Me.Tile == new Vector2(3, 11), "cabin door landing");
        // Start a few tiles before each exit. The actual transition must be
        // triggered by the client's movement and warp collision code.
        var route = new (int X, int Y, int Direction, string To)[]
        {
            (3,10,2,"Farm"),
            (40,2,0,"Backwoods"), (47,30,1,"BusStop"), (13,8,3,"Backwoods"),
            (47,13,1,"Mountain"), (15,38,2,"Town"), (2,91,3,"Forest"), (69,2,0,"Farm"),
            (77,17,1,"BusStop"), (42,24,1,"Town"), (54,107,2,"Beach"), (38,2,0,"Town"),
            (81,2,0,"Mountain"), (9,2,0,"Railroad"), (29,59,2,"Mountain"), (2,13,3,"Backwoods"),
            (14,37,2,"Farm"), (40,62,2,"Forest"), (117,25,1,"Town"), (2,54,3,"BusStop"),
            (12,24,3,"Farm")
        };
        int step = 0;
        foreach (var (x, y, facing, to) in route)
        {
            var start = Map;
            var trigger = start.warps.First(w => w.TargetName == to);
            Console.WriteLine($"EXIT {start.NameOrUniqueName} -> {to} at {x},{y}");
            Me.Position = new Vector2(x, y + 0.25f) * 64;
            yield return 12;
            while (!Me.CanMove || Game1.fadeToBlack) yield return 1;
            for (int i = 0; i < 85 && Map == start && Me.CanMove && !Game1.fadeToBlack; i++)
            {
                Me.SetMovingUp(facing == 0);
                Me.SetMovingRight(facing == 1);
                Me.SetMovingDown(facing == 2);
                Me.SetMovingLeft(facing == 3);
                Me.MovePosition(Game1.currentGameTime, Game1.viewport, start);
                yield return 0;
            }
            Me.Halt();
            for (int i = 0; i < 160 && (Map?.NameOrUniqueName != to || !Me.CanMove || Game1.fadeToBlack); i++)
                yield return 2;
            Console.WriteLine($"ARRIVE {Map?.NameOrUniqueName} {Me.Position} rain={Game1.isRaining}");
            Check(Map?.NameOrUniqueName == to && Me.CanMove && Me.Tile == new Vector2(trigger.TargetX, trigger.TargetY),
                "exit to " + to);
            foreach (var delay in Meet("map-" + step++)) yield return delay;
            yield return 22;
            Check(Map.farmers.Count() == 2 && Map.farmers.All(f => f.Tile == Me.Tile), "peer on " + to);
            Check(Game1.isRaining == (to is "Town" or "Mountain" or "Beach" or "Railroad"), "weather on " + to);
        }
    }

    private static IEnumerable<int> Machines()
    {
        Me.CurrentToolIndex = First ? 11 : 10;
        yield return 43;
        Place(First ? 60 : 61, 18);
        foreach (var delay in Meet("placed")) yield return delay;
        yield return 56;
        var right = Tile + Vector2.UnitX;
        Check(Map.objects[Tile].QualifiedItemId == "(BC)15" && Map.objects[right] is Sign, "placed objects");
        Check(Quantity("(BC)15") == (First ? 0 : 1) && Quantity("(BC)37") == (First ? 1 : 0), "placement costs");
        Me.CurrentToolIndex = First ? 9 : 2;
        yield return 40;
        if (First)
            Check(Map.objects[Tile].performObjectDropInAction(Me.ActiveObject, false, Me, false), "machine input");
        else
            ((Hoe)Me.Items[2]).DoFunction(Map, 61 * 64 + 32, 18 * 64 + 32, 0, Me);
        foreach (var delay in Meet("started")) yield return delay;
        yield return 68;
        var jar = Map.objects[Tile];
        Console.WriteLine($"BATCH time={jar.MinutesUntilReady} held={jar.heldObject.Value?.QualifiedItemId} sign={Quantity("(BC)37")} turnip={Quantity("(O)24")} stamina={Me.Stamina}");
        Check(!Map.objects.ContainsKey(right) && Soil(right) != null && Quantity("(BC)37") == 1 &&
              Me.Stamina == (First ? 270 : 268) && !Map.debris.Any(d => d.item != null), "remove sign and till");
        Check(jar.heldObject.Value?.QualifiedItemId == "(O)342" && jar.MinutesUntilReady is > 0 and <= 30 &&
              Quantity("(O)24") == (First ? 1 : 0), "server processing");
        while (!Map.objects[Tile].readyForHarvest.Value) yield return 4;
        foreach (var delay in Meet("finished")) yield return delay;
        Check(Map.objects[Tile].MinutesUntilReady == 0, "processing complete");
        if (!First) Check(Map.objects[Tile].checkForAction(Me, false), "collect output");
        foreach (var delay in Meet("claimed")) yield return delay;
        yield return 75;
        Check(Map.objects[Tile].heldObject.Value == null && !Map.objects[Tile].readyForHarvest.Value &&
              Quantity("(O)342") == (First ? 0 : 1) && Quantity("(BC)37") == 1, "one output to collector");
    }

    private static IEnumerable<int> Discard()
    {
        if (First)
        {
            Me.CurrentToolIndex = 0;
            yield return 30;
            var raw = Me.Items[0];
            var stack = raw.getOne();
            stack.Stack = 3;
            raw.Stack -= 3;
            var drop = Game1.createItemDebris(stack, Me.Position + new Vector2(32, 32), 2, Map);
            drop.DroppedByPlayerID.Value = Me.UniqueMultiplayerID;
        }
        foreach (var delay in Meet("dropped")) yield return delay;
        yield return 82;
        var debris = Map.debris.Single(d => d.item != null);
        Check(debris.item.QualifiedItemId == "(O)388" && debris.item.Stack == 3, "debris");
        Console.WriteLine("POSITION " + debris.Chunks[0].position.Value);
        foreach (var delay in Meet("seen")) yield return delay;
        if (!First) Me.Position = new Vector2(3840, 1088);
        yield return 110;
        Check(!Map.debris.Any(d => d.item != null) && Quantity("(O)388") == (First ? 7 : 13), "pickup");
    }
}
