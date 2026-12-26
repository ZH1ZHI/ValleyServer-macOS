using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;

// Each instance has its own game loop, profile and socket. Files only coordinate
// when drivers act. Assertions read objects populated by the game's LAN client.
sealed partial class Client
{
    private static bool TestingRoster => Scenario is "capacity" or "capacity-resume" or "ninth-visit";
    private static bool Rejoining => Environment.GetEnvironmentVariable("REJOIN") == "1";
    private static int RoleNumber => int.Parse(Environment.GetEnvironmentVariable("ROLE"));
    private static int Capacity => int.Parse(Environment.GetEnvironmentVariable("CAPACITY"));

    private static bool IsNinth => TestingRoster && Capacity == 9 && RoleNumber == 9;

    // Exercise the game's own Join LAN Game callback, including address
    // parsing and the default port. No fallback to a prebuilt network client.
    private sealed class JoinMenu : CoopMenu
    {
        private int waited;
        internal JoinMenu() : base(false, initialTab: Tab.JOIN_TAB) { }

        internal FarmhandMenu JoinLan(string address)
        {
            var slot = MenuSlots.OfType<LanSlot>().SingleOrDefault();
            if (slot == null)
            {
                if (++waited > 600) throw new InvalidOperationException("Missing Join LAN Game entry");
                return null;
            }
            slot.Activate();
            Check(TitleMenu.subMenu is TitleTextInputMenu, "LAN address prompt");
            var input = (TitleTextInputMenu)TitleMenu.subMenu;
            input.textBox.Text = address;
            input.textBoxEnter(input.textBox);
            Check(TitleMenu.subMenu is FarmhandMenu, "LAN address opened character selection");
            return (FarmhandMenu)TitleMenu.subMenu;
        }
    }

    private bool ReadyToSelect()
    {
        if (IsNinth)
        {
            Check(TitleMenu.subMenu == menu && menu.MenuSlots.Count == 1, "only slot nine offered");
            return true;
        }
        if (Rejoining) return true;
        int other = (RoleNumber % 2 == 0) ? RoleNumber - 1 : RoleNumber + 1;
        string prefix = Path.Combine(Sync, "offer.");
        if (!File.Exists(prefix + RoleNumber))
        {
            Check(menu.MenuSlots.Count >= 2, "two simultaneous choices");
            using (File.Create(prefix + RoleNumber)) { }
        }
        return File.Exists(prefix + other);
    }

    private static IEnumerable<int> Gather(string step)
    {
        string prefix = Path.Combine(Sync, step + ".");
        using (File.Create(prefix + RoleNumber)) { }
        Console.WriteLine($"WAIT {step} {RoleNumber}/{Capacity}");
        while (Enumerable.Range(1, Capacity).Any(i => !File.Exists(prefix + i))) yield return 2;
        yield return 12;
    }

    private static IEnumerable<int> SeeEveryone(string location, string step)
    {
        var expected = Enumerable.Range(1, Capacity).Select(i => (long)i).ToArray();
        int attempts = 0;
        while (Map?.NameOrUniqueName != location || !Me.CanMove || Game1.fadeToBlack ||
               !Map.farmers.Select(f => f.UniqueMultiplayerID).OrderBy(i => i).SequenceEqual(expected))
        {
            if (++attempts % 180 == 0)
                Console.WriteLine($"WAIT {location} from {Map?.NameOrUniqueName} visible {Map?.farmers.Count()} " +
                    $"move {Me.CanMove} menu {Game1.activeClickableMenu?.GetType().Name} tile {Me.Tile}");
            yield return 2;
        }
        Check(Game1.netWorldState.Value.CurrentPlayerLimit == Capacity &&
              Game1.netWorldState.Value.HighestPlayerLimit == Capacity &&
              Game1.netWorldState.Value.farmhandData.Count() == Capacity, $"roster {Capacity} on {location}");
        if (Scenario != "ninth-visit")
            foreach (var delay in Gather(step)) yield return delay;
    }

    private static IEnumerable<int> WalkToTile(int x, int y)
    {
        for (int frame = 0; frame < 200 && Game1.activeClickableMenu == null; frame++)
        {
            float dx = x * 64 - Me.Position.X;
            float dy = (y + .25f) * 64 - Me.Position.Y;
            if (Math.Abs(dx) <= 6 && Math.Abs(dy) <= 6) break;
            Me.SetMovingLeft(dx < -6);
            Me.SetMovingRight(dx > 6);
            Me.SetMovingUp(Math.Abs(dx) <= 6 && dy < -6);
            Me.SetMovingDown(Math.Abs(dx) <= 6 && dy > 6);
            Me.MovePosition(Game1.currentGameTime, Game1.viewport, Map);
            yield return 0;
        }
        Me.Halt();
        Check(Me.Tile == new Vector2(x, y) && Game1.activeClickableMenu == null,
            $"walk to ({x},{y}) from actual tile {Me.Tile}, pixel {Me.Position}");
    }

    private static IEnumerable<int> CheckNinthVisit()
    {
        foreach (var delay in SeeEveryone("Farm", "visit")) yield return delay;
        int start = Rejoining ? 66 : 68, end = Rejoining ? 68 : 66;
        yield return 75;
        Check(RoleNumber == 9 && Me.Tile == new Vector2(start, 17) && Quantity("(O)388") == 10,
            $"visitor at {start} with private inventory");
        foreach (var delay in WalkToTile(end, 17)) yield return delay;
        yield return 75;
        Check(Me.Tile == new Vector2(end, 17) && Map.farmers.Count() == 9, $"visitor walked {start} to {end}");
    }

    private static IEnumerable<int> CheckRow(int offset, string phase)
    {
        // Each window waits on its own game state, including interpolated remote
        // movements. Files only prevent the next action racing a slower observer.
        bool Ready() => Map.NameOrUniqueName == "Farm" && Map.farmers.Count() == Capacity &&
            Map.farmers.Select(p => p.UniqueMultiplayerID).OrderBy(i => i)
                .SequenceEqual(Enumerable.Range(1, Capacity).Select(i => (long)i)) &&
            Map.farmers.All(p => p.Tile == new Vector2(offset + p.UniqueMultiplayerID, 17));
        for (int attempt = 0; attempt < 300 && !Ready(); attempt++) yield return 1;
        if (!Ready())
            Console.WriteLine("OBSERVED " + string.Join(", ", Map.farmers.Select(p => $"{p.UniqueMultiplayerID}={p.Tile}")));
        Check(Ready(), $"positions {phase} {Capacity}/{Capacity}");
        foreach (var delay in Gather(phase)) yield return delay;
    }

    private static IEnumerable<int> CheckFullFarm()
    {
        var resumed = Scenario == "capacity-resume";
        // Joining the scene precedes the private inventory update.
        Console.WriteLine($"ENTRY role {RoleNumber} wood {Quantity("(O)388")}");
        foreach (var delay in SeeEveryone("Farm", Rejoining ? "rejoined" : "arrived")) yield return delay;
        Check(Game1.dayOfMonth == (resumed && Capacity != 9 ? 2 : 1) && Game1.MasterPlayer.stats.DaysPlayed == Game1.dayOfMonth,
            "farm date " + Game1.dayOfMonth);
        Check(Quantity("(O)388") == 10, "personal wood stack");
        if (Capacity == 9 && !Rejoining)
        {
            foreach (var delay in CheckRow(resumed ? 58 : 59, resumed ? "restored" : "spawn")) yield return delay;
            foreach (var delay in WalkToTile((resumed ? 59 : 58) + RoleNumber, 17)) yield return delay;
            foreach (var delay in CheckRow(resumed ? 59 : 58, resumed ? "east" : "west")) yield return delay;
            if (resumed) yield break;
        }
        if (!resumed)
        {
            if (!Rejoining)
            {
                if (RoleNumber == Capacity)
                {
                    Console.WriteLine("CHECK leave while others stay");
                    yield break;
                }
                while (Map.farmers.Any(f => f.UniqueMultiplayerID == Capacity)) yield return 2;
                Check(Map.farmers.Count() == Capacity - 1, "only final slot left");
                using (File.Create(Path.Combine(Sync, "left." + RoleNumber))) { }
                foreach (var delay in SeeEveryone("Farm", "rejoined")) yield return delay;
            }
            if (Capacity == 9)
                foreach (var delay in CheckRow(58, "reclaimed")) yield return delay;
            foreach (var delay in GoHome()) yield return delay;
            foreach (var delay in SeeEveryone("Cabin", "inside")) yield return delay;
            if (Capacity == 9)
            {
                Game1.warpFarmer("Farm", 58 + RoleNumber, 17, 2, false);
                foreach (var delay in SeeEveryone("Farm", "outside")) yield return delay;
                foreach (var delay in CheckRow(58, "returned")) yield return delay;
                yield break;
            }
            var beds = Map.furniture.OfType<BedFurniture>().Select(b => b.GetBedSpot()).ToArray();
            Check(beds.Length == Capacity && beds.ToHashSet().SetEquals(ExpectedCabin.Beds(Capacity)),
                $"distinct beds {beds.Length}");
            var spot = ExpectedCabin.Beds(Capacity)[RoleNumber - 1];
            int aisle = spot.X switch { 2 or 5 => 3, 9 => 7, _ => 8 };
            foreach (var delay in WalkToTile(3, 7)) yield return delay;
            foreach (var delay in WalkToTile(aisle, 7)) yield return delay;
            foreach (var delay in WalkToTile(aisle, spot.Y)) yield return delay;
            for (int i = 0; i < 70 && Game1.activeClickableMenu == null; i++)
            {
                Me.SetMovingLeft(aisle > spot.X);
                Me.SetMovingRight(aisle < spot.X);
                Me.MovePosition(Game1.currentGameTime, Game1.viewport, Map);
                yield return 0;
            }
            Me.Halt();
            yield return 26;
            Console.WriteLine($"BED {RoleNumber} {Me.Tile} {Me.Position} {Game1.activeClickableMenu} {Map.lastQuestionKey}");
            // Walking in from the right triggers Sleep on the opposite half
            // of this same two-column bed. Check the exact tile on each side.
            int sleepX = aisle > spot.X ? spot.X - 1 : spot.X;
            Check(Me.isInBed.Value && Me.Tile == new Vector2(sleepX, spot.Y), "in assigned bed");
            Check(Game1.activeClickableMenu is DialogueBox && Map.lastQuestionKey == "Sleep", "sleep dialogue");
            foreach (var delay in Gather("sleep")) yield return delay;
            ((DialogueBox)Game1.activeClickableMenu).receiveKeyPress(Keys.Y);
            while (Game1.dayOfMonth != 2 || Game1.newDay || Game1.fadeToBlack || !Me.CanMove ||
                   Game1.activeClickableMenu != null || !Game1.netReady.IsReady("wakeup")) yield return 4;
            foreach (var delay in SeeEveryone("Cabin", "awake")) yield return delay;
            yield return 50;
            Check(Game1.MasterPlayer.stats.DaysPlayed == 2 && Game1.timeOfDay >= 600 && Game1.timeOfDay < 700,
                "single morning");
            foreach (var player in Map.farmers)
            {
                Check(player.Position == ExpectedCabin.Wake(Capacity, player.UniqueMultiplayerID),
                    $"wake position {player.UniqueMultiplayerID} {player.Position}");
            }
            foreach (var delay in Gather("checked")) yield return delay;
            foreach (var delay in WalkToTile(aisle, 7)) yield return delay;
            foreach (var delay in WalkToTile(3, 7)) yield return delay;
            foreach (var delay in Gather("unblocked")) yield return delay;
            Game1.warpFarmer("Farm", 59 + RoleNumber, 17, 2, false);
            foreach (var delay in SeeEveryone("Farm", "returned")) yield return delay;
        }
        yield return 36;
        foreach (var player in Map.farmers)
            Check(player.Tile == new Vector2(59 + player.UniqueMultiplayerID, 17),
                $"farm slot {player.UniqueMultiplayerID} {player.Tile}");
        foreach (var delay in Gather("complete")) yield return delay;
    }
}
