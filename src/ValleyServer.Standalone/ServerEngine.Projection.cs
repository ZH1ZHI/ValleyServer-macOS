using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    // A projected baseline is a read model. Only the host snapshot can be validated as a complete save.
    private bool VisibleInventory(long viewer, string inventoryId) =>
        inventoryId.StartsWith("player:", StringComparison.Ordinal)
            ? inventoryId == InventoryModel.BackpackId(viewer)
            : _players[viewer].Access.Allows(PlayerPermissions.Containers);

    private WorldSnapshot ForViewer(long viewer)
    {
        var world = Capture();
        var entities = world.Entities!;
        string personal = InventoryModel.BackpackId(viewer);
        return world with
        {
            ViewerId = viewer,
            Restoration = world.Restoration.For(viewer),
            Bonds = world.Bonds.Where(b => b.PlayerId == viewer || b.Other.NpcId is not Guid npc ||
                ResidentSchedule.NameOf(npc) == null).ToImmutableArray(),
            Players = world.Players.Select(p => p.Id == viewer ? p : PublicProfile(p)).ToImmutableArray(),
            Entities = entities with
            {
                Inventories = entities.Inventories.Where(i => VisibleInventory(viewer, i.Id)).ToImmutableArray()
            },
            ItemFlows = world.ItemFlows!.Where(f => f.Change.InventoryId == personal).ToImmutableList()
        };
    }

    private static PlayerRecord PublicProfile(PlayerRecord player) => player with
    {
        Access = new(), Story = null, Arcade = new(), Discoveries = new(), Achievements = [], Lost = null, Upgrade = null,
        PersonalFlags = ImmutableDictionary<string, WorldFlagState>.Empty, Quests = [], Mail = []
    };

    private static OnlinePlayer VisibleActor(OnlinePlayer player, long viewer) => player.PlayerId == viewer ? player : player with
    {
        Dialogue = null, Minigame = null, Fishing = null, Power = PublicPower(player.Power)
    };
    private static ToolPower? PublicPower(ToolPower? power) => power is null ? null : power with { Slot = -1 };

    // Mixed public/private facts retain their identity, sequence and visible effects.
    // A blank inventory ID denotes an omitted private field, never an applicable slot delta.
    private static readonly InventoryState HiddenInventory = new("", 0, []);
    private static readonly InventoryVersion HiddenVersion = new("", 0, 0);
    private static readonly SlotChange HiddenSlot = new("", -1, null, null);

    private ServerEvent? VisibleEvent(ServerEvent fact, long viewer)
    {
        bool Visible(string id) => VisibleInventory(viewer, id);
        switch (fact)
        {
            case FriendshipChanged h when h.After.PlayerId != viewer && h.After.Other.NpcId is Guid npc &&
                ResidentSchedule.NameOf(npc) != null:
            case ItemsGranted g when !Visible(g.Flow.Change.InventoryId):
            case ItemsConsumed c when !Visible(c.Flow.Change.InventoryId):
            case ItemAttributesChanged a when !Visible(a.Change.InventoryId):
            case InventoryCapacityChanged i when !Visible(i.Version.InventoryId):
            case InventorySorted s when !Visible(s.Inventory.Id):
            case FridgeContentsChanged f when !Visible(f.InventoryId):
            case ItemsDiscarded d when d.PlayerId != viewer:
            case ItemForged forge when forge.PlayerId != viewer:
            case ItemUnforged undo when undo.PlayerId != viewer:
            case ToolUpgradeStarted begin when begin.PlayerId != viewer:
            case ToolUpgradeCompleted done when done.PlayerId != viewer:
            case ToolUpgradeCollected taken when taken.PlayerId != viewer:
            case ItemRecoveryCompleted recovered when recovered.PlayerId != viewer:
                return null;
            case ItemsTransferred t:
                var changes = t.Changes.Where(delta => Visible(delta.InventoryId)).ToImmutableArray();
                return changes.IsEmpty ? null : changes.Length == t.Changes.Length ? t : t with
                {
                    Changes = changes, Versions = t.Versions.Where(v => Visible(v.InventoryId)).ToImmutableArray()
                };
            case PlayerCreated created when created.Player.Id != viewer:
                return created with { Player = PublicProfile(created.Player), Backpack = HiddenInventory };
            case PlayerDeleted deleted when deleted.BeneficiaryId != viewer:
                return deleted with { RecipientBackpack = HiddenInventory };
            case PlayerGiftTransferred gift:
                if (gift.Sender == viewer) return gift with { Received = HiddenInventory };
                if (gift.Recipient == viewer) return gift with { Paid = HiddenSlot, SourceVersion = HiddenVersion };
                return null;
            case EquipmentChanged equip when equip.PlayerId != viewer:
                return equip with { BackpackChange = HiddenSlot, BackpackVersion = HiddenVersion };
            case ActiveItemChanged hand when hand.PlayerId != viewer:
                return hand with { BeforeSlot = null, AfterSlot = null, BackpackVersion = HiddenVersion,
                    Item = hand.Item is { } item ? item with { Quantity = 1 } : null };
            case WorldDropPickedUp pickup when pickup.PlayerId != viewer:
                return pickup with { Change = HiddenSlot, BackpackVersion = HiddenVersion };
            case ChestPlaced chest when chest.PlayerId != viewer:
                return chest with { ConsumedItem = HiddenSlot, BackpackVersion = HiddenVersion,
                    Inventory = Visible(chest.Inventory.Id) ? chest.Inventory : HiddenInventory };
            case ChestRemoved removed when removed.PlayerId != viewer:
                return removed with { ReturnedItem = HiddenSlot, BackpackVersion = HiddenVersion,
                    Inventory = Visible(removed.Inventory.Id) ? removed.Inventory : HiddenInventory };
            case ObjectPlaced placed when placed.PlayerId != viewer:
                return placed with { ConsumedItem = HiddenSlot, BackpackVersion = HiddenVersion };
            case ObjectRemoved obj when obj.PlayerId != viewer:
                return obj with { ReturnedItem = HiddenSlot, BackpackVersion = HiddenVersion };
            case ToolPowerChanged power when power.PlayerId != viewer:
                return power with { Before = PublicPower(power.Before), After = PublicPower(power.After) };
            case ToolChargeChanged charge when charge.PlayerId != viewer:
                return charge with { BackpackVersion = HiddenVersion };
            case ItemCrafted craft when craft.PlayerId != viewer:
                return craft with { BackpackVersion = HiddenVersion, FlowIds = [] };
            default: return fact;
        }
    }
}
