using System;
using System.Linq;
using StardewValley;
using StardewValley.Menus;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

internal sealed partial class Pair
{
    public static void PowerTools(int port, int tier)
    {
        Contracts.PrepareMining();
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        a.Peer(2);
        b.Peer(1);
        void Use(Pair who)
        {
            who.Activate();
            Game1.currentLocation = who.Actor.currentLocation = who.Map;
            var tool = who.Actor.CurrentTool;
            Require(tool?.UpgradeLevel == tier, "equipped tier " + tier);
            who.Actor.Position = new Microsoft.Xna.Framework.Vector2(60, 17.25f) * 64;
            who.Actor.FacingDirection = 2;
            who.Actor.toolPower.Value = tier;
            tool.DoFunction(who.Map, 60 * 64 + 32, 18 * 64 + 32, tier, who.Actor);
            Console.WriteLine("CHECK used " + tool.ItemId + " stamina " + who.Actor.Stamina +
                " water " + (tool is WateringCan can ? can.WaterLeft : 0) + " by " + who.Actor.Tile + " with " + who.Map.debris.Count +
                " effects on " + string.Join(" ", who.Map.terrainFeatures.Pairs.Where(t => t.Value is HoeDirt).Select(t => t.Key)));
            bool effects = who.Map.debris.Count > 0;
            who.SendFarm();
            if (effects)
            {
                who.ReceiveFarm();
                Require(who.Map.debris.Count == 0, "no predicted dig loot");
            }
        }
        Use(a);
        var tiles = a.Map.terrainFeatures.Pairs.Where(t => t.Value is HoeDirt).Select(t => t.Key).ToArray();
        Require(tiles.Length == new[] {0, 3, 5, 9, 18}[tier], "client's charged shape");
        var hoeEnergy = a.Actor.Stamina;
        a.ReceiveBag();
        Require(a.Actor.Stamina == hoeEnergy, "hoe charged per swing");
        foreach (var tile in tiles) b.ReceiveFarm();
        Use(b);
        var canEnergy = b.Actor.Stamina;
        var remaining = ((WateringCan)b.Actor.CurrentTool).WaterLeft;
        b.ReceiveBag();
        Require(b.Actor.Stamina == canEnergy && ((WateringCan)b.Actor.CurrentTool).WaterLeft == remaining,
            "can charged per swing");
        foreach (var tile in tiles) a.ReceiveFarm();
        foreach (var who in new[] { a, b })
            Require(tiles.All(t => who.Map.terrainFeatures[t] is HoeDirt dirt && dirt.state.Value == 1), "dry tile after sweep");
        Console.WriteLine("PASS loopback charged hoe and watering can " + tier);
    }

    public static void Smith(int port, bool resume, bool native = false, bool separate = false, bool axes = false)
    {
        using var a = new Pair();
        using var b = new Pair();
        if (!resume)
        {
            a.Join(port, 1, "Blacksmith");
            b.Join(port, 2, "Blacksmith");
        }
        else
        {
            b.Join(port, 2, "Blacksmith");
            a.Join(port, 1, "Blacksmith");
        }
        a.Peer(2);
        b.Peer(1);
        if (!resume)
        {
            void Start(Pair who, int slot, int balance)
            {
                if (native) ForageWalk.OrderTool(who, slot);
                else
                {
                    who.Board("!smith " + slot, "2000g");
                    who.Board("!smith " + slot + " copper", "D3");
                }
                who.ReceiveBag();
                Require(who.Actor.toolBeingUpgraded.Value?.UpgradeLevel == 1 &&
                    who.Actor.daysLeftForToolUpgrade.Value == 2, "owner sees the pending tool and countdown");
                Require(who.Actor.Items[slot-1] == null && who.Actor.Items[8] == null && who.Actor.Items[9] == null,
                    "physical deposit of the tool and two stacks of bars");
                foreach (var peer in new[] { a, b })
                {
                    if (!separate || peer == who) peer.ReceiveTeam();
                    Require(separate ? peer.team.Value.individualMoney[peer.id].Value == (peer == b ? balance : 0) :
                        peer.team.Value.money.Value == balance, "upgrade cost per wallet");
                }
                who.Board("!smith " + slot + " copper", "D3");
            }
            Start(a, axes ? 7 : 4, 2000);
            Start(b, axes ? 8 : 3, 0);
            Console.WriteLine("PASS loopback two paid smith orders from four stacks and " +
                (separate ? "separate wallets" : "one shared wallet"));
            return;
        }
        foreach (var who in new[] { a, b })
            Require(who.Actor.toolBeingUpgraded.Value?.ItemId ==
                (axes ? who == a ? "CopperAxe" : "CopperPickaxe" : who == a ? "CopperWateringCan" : "CopperHoe") &&
                who.Actor.daysLeftForToolUpgrade.Value == 2 && who.peer.Value.toolBeingUpgraded.Value == null,
                "pending upgrade restored only to its owner");
        a.Board("!smith take", "D3");
        b.Board("!smith", "D3");
        new ForageWalk(a, b, a.outside.Value).CollectTools(native, axes);
        Console.WriteLine("PASS loopback reverse reconnect, two nights, individual tool collection and no duplicate");
    }

    private sealed partial class ForageWalk
    {
        internal static void OrderTool(Pair who, int slot)
        {
            using var preview = AtCounter(who);
            var shop = who.outside.Value;
            who.Actor.FacingDirection = 0;
            who.Actor.Position = new Microsoft.Xna.Framework.Vector2(2 + who.id, 15.25f) * 64;
            Require(shop.checkAction(new xTile.Dimensions.Location(3, 14), Game1.viewport, who.Actor) &&
                shop.lastQuestionKey == "Blacksmith", "open smith counter " + shop.lastQuestionKey + " " + Game1.activeClickableMenu?.GetType().Name);
            var upgrade = ((DialogueBox)Game1.activeClickableMenu).responses.Single(r => r.responseKey == "Upgrade");
            Game1.activeClickableMenu = null;
            Require(shop.answerDialogue(upgrade), "open tool upgrade menu");
            var menu = (ShopMenu)Game1.activeClickableMenu;
            Game1.dialogueUp = false;
            menu.update(new Microsoft.Xna.Framework.GameTime(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(350)));
            // The fixture has already placed the player at this counter.
            who.owner.MarkClean();
            who.owner.TickTree();
            who.team.MarkClean();
            who.team.TickTree();
            string id = "Copper" + who.Actor.Items[slot - 1].ItemId;
            Console.WriteLine("CHECK smith rows " + string.Join(" ", menu.forSale.Select(s => s.QualifiedItemId)));
            int index = menu.forSale.FindIndex(s => s.QualifiedItemId == "(T)" + id);
            Require(index >= 0 && index < menu.forSaleButtons.Count, "available upgrade " + id);
            var button = menu.forSaleButtons[index].bounds.Center;
            int before = who.Actor.Money;
            menu.receiveLeftClick(button.X, button.Y, false);
            Require(who.Actor.toolBeingUpgraded.Value?.ItemId == id &&
                who.Actor.daysLeftForToolUpgrade.Value == 2 && who.Actor.Money == before - 2000,
                $"client predicted one upgrade {id} {who.Actor.toolBeingUpgraded.Value?.ItemId} {before} {who.Actor.Money}");
            Game1.activeClickableMenu = null;
            if (who.id == 1) who.SendBag();
            who.SendTeam();
            if (who.id == 2) who.SendBag();
            who.ReceiveTeam();
            Require(who.Actor.Money == before, "undo local debit once");
        }

        internal void CollectTools(bool native, bool axes)
        {
            Go("Town");
            Go("BusStop");
            Go("Farm");
            Go("Cabin");
            Rest();
            Require(a.Actor.daysLeftForToolUpgrade.Value == 1 && b.Actor.daysLeftForToolUpgrade.Value == 1,
                "one day remaining");
            a.Board("!smith", "D3");
            Rest();
            b.Board("!smith take", "counter");
            a.Board("!smith", "ready");
            Go("Farm");
            Go("BusStop");
            Go("Town");
            WaitForTime(900, 1540);
            Go("Blacksmith");
            foreach (var who in new[] { a, b })
            {
                Approach(who, 2 + (int)who.id, 15, 0);
                Require(who.Actor.daysLeftForToolUpgrade.Value == 0 && who.Actor.toolBeingUpgraded.Value != null,
                    "ready at the counter");
                if (native)
                {
                    using var preview = AtCounter(who);
                    who.Actor.FacingDirection = 0;
                    who.owner.MarkClean();
                    who.owner.TickTree();
                    Require(who.outside.Value.checkAction(new xTile.Dimensions.Location(3, 14), Game1.viewport, who.Actor)
                        && who.Actor.toolBeingUpgraded.Value == null, "client collected the tool");
                    who.SendBag();
                }
                else who.Board("!smith take", "collected");
                who.ReceiveBag();
                Require(who.Actor.toolBeingUpgraded.Value == null, "escrow cleared");
                who.Board("!smith take", "quote");
            }
            if (axes)
            {
                var axe = a.Actor.Items.OfType<Axe>().Single();
                var pick = b.Actor.Items.OfType<Pickaxe>().Single();
                Require(axe.QualifiedItemId == "(T)CopperAxe" && axe.UpgradeLevel == 1 &&
                    pick.QualifiedItemId == "(T)CopperPickaxe" && pick.UpgradeLevel == 1 &&
                    a.Actor.Items.OfType<Pickaxe>().Single().UpgradeLevel == 0 &&
                    b.Actor.Items.OfType<Axe>().Single().UpgradeLevel == 0, "incorrect axe or pickaxe collection");
                return;
            }
            var can = a.Actor.Items.OfType<WateringCan>().Single();
            var hoe = b.Actor.Items.OfType<Hoe>().Single();
            Require(can.QualifiedItemId == "(T)CopperWateringCan" && can.waterCanMax == 55 && can.WaterLeft == 40 &&
                hoe.QualifiedItemId == "(T)CopperHoe" && hoe.UpgradeLevel == 1, "collected grades and can contents");
        }
    }
}
