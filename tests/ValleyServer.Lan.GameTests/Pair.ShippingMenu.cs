using System;
using System.Linq;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Menus;

internal sealed partial class Pair
{
    private sealed partial class ForageWalk
    {
        // The shipping bin checks the right button even inside checkAction.
        // Only this managed call sees the press. No desktop input is used.
        private sealed class BinInput : InputState
        {
            public override MouseState GetMouseState() => new MouseState(0, 0, 0,
                ButtonState.Released, ButtonState.Released, ButtonState.Pressed, ButtonState.Released, ButtonState.Released);
            public override KeyboardState GetKeyboardState() => default;
        }

        private static void ClickBin(Pair who, Stop stop, int units)
        {
            var farm = who.Map;
            Game1.currentLocation = who.Actor.currentLocation = farm;
            Contracts.PrepareMenu();
            int day = ApplyCalendar(who);
            who.owner.MarkClean();
            who.owner.TickTree();
            Game1.locations.Add(farm);
            Game1.activeClickableMenu = null;
            var previousInput = Game1.input;
            try
            {
                // The normal update binds the building to this player's Farm.
                var building = farm.buildings.OfType<ShippingBin>().Single();
                Require(Game1.getFarm() == farm, "wrong shipping farm");
                building.resetLocalState();
                building.Update(Game1.currentGameTime);
                Game1.input = new BinInput();
                bool opened = farm.checkAction(new xTile.Dimensions.Location(64, 18), Game1.viewport, who.Actor);
                Game1.input = previousInput;
                Require(opened && Game1.activeClickableMenu is ItemGrabMenu, "inaccessible shipping bin");
                var menu = (ItemGrabMenu)Game1.activeClickableMenu;
                var point = menu.inventory.inventory[stop.Slot].bounds.Center;
                int before = farm.getShippingBin(who.Actor).Count;
                menu.receiveLeftClick(point.X, point.Y);
                var bin = farm.getShippingBin(who.Actor);
                Require(menu.heldItem == null && who.Actor.Items[stop.Slot] == null && bin.Count == before + 1 &&
                    bin.Last().QualifiedItemId == stop.Id && bin.Last().Stack == units && bin.Last().Quality == stop.Quality,
                    "shipping menu cursor, stack or quality");
                Console.WriteLine($"BIN {who.id} day {day} slot {stop.Slot} {stop.Id} x{units} grade {stop.Quality}");
            }
            finally
            {
                Game1.input = previousInput;
                Game1.activeClickableMenu = null;
                Game1.locations.Remove(farm);
            }
        }

        internal void Ship(int season, int units)
        {
            Go("Backwoods");
            Go("Farm");
            ShipStacks(Routes[season].Select(WithSlot).ToArray(), units);
        }

        private void ShipStacks(Stop[] shipments, int units, int changes = 0)
        {
            Approach(a, 64, 18, 1);
            Approach(b, 64, 18, 1);
            int gold = a.team.Value.money.Value;
            int count = 0, revenue = 0;
            foreach (var stop in shipments)
            {
                Pair who = stop.Player == 1 ? a : b;
                var other = who == a ? b : a;
                who.Activate();
                var product = (StardewValley.Object)who.Actor.Items[stop.Slot];
                int price = Game1.objectData[product.ItemId].Price;
                Require(product.QualifiedItemId == stop.Id && product.Stack == units && product.Quality == stop.Quality &&
                    product.Price == price, "shipment stack " + stop.Id);
                revenue += units * (stop.Quality == 1 ? price * 5 / 4 : price);
                ClickBin(who, stop, units);
                // Send the original inventory loss before the Farm edit.
                // The host must resolve the prediction and debit it once.
                who.SendBag();
                who.ReceiveBag();
                who.SendFarm();
                who.ReceiveFarm();
                who.ReceiveBag();
                other.ReceiveFarm();
                count++;
                foreach (var p in new[] { a, b })
                {
                    var bin = p.Map.getShippingBin(p.Actor);
                    Require(bin.Count == count && bin.Last().Stack == units && bin.Last().QualifiedItemId == stop.Id &&
                        bin.Last().Quality == stop.Quality && p.team.Value.money.Value == gold,
                        "shared bin projection before settlement");
                }
                Require(who.Actor.Items[stop.Slot] == null, "shipment left a second stack in the bag");
            }
            Go("Cabin");
            Rest(shipped: true, changes: changes);
            foreach (var p in new[] { a, b })
                Require(p.team.Value.money.Value == gold + revenue && p.Map.getShippingBin(p.Actor).Count == 0,
                    $"shared balance {gold} + {revenue}, got {p.team.Value.money.Value}");
            Console.WriteLine($"SHIPPED {units} {revenue} {gold + revenue}");
        }
    }
}
