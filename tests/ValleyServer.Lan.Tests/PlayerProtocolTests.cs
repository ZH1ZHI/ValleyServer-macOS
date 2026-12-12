using System.Text;
using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class PlayerProtocolTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void CheckBag(byte[] bytes, long id, int water)
    {
        var frame = NetReader.Frame(bytes, 0, LobbyProtocol.HostId, out _);
        Check(frame.Int64() == id, "private recipient");
        var fields = frame.Root(NetSchema.Farmer, out var version);
        Check(fields.Has(39) && frame.Boolean(), "no private bag");
        var bag = frame.Block();
        Check(bag.Version() == version && bag.Match("StardewValley.Inventories.Inventory"u8) &&
            bag.Int32() == 12 && bag.Version() == default && bag.Match("Netcode.NetArray`2"u8) &&
            bag.Match("StardewValley.Item"u8) && bag.Match("Netcode.NetRef`1"u8) &&
            bag.Match("StardewValley.Item"u8) && bag.Int32() == 20, "invalid inventory ref or size");
        Check(bag.Version() == version && bag.Match("StardewValley.Object"u8) && bag.Int32() == 0 &&
            bag.Int32() == -16 && bag.Boolean() && bag.Match("Wood"u8) && bag.Int32() == 388 &&
            !bag.Boolean() && bag.Boolean() && bag.Match("388"u8) && bag.Int32() == 10, "wood");
        var items = bag.Take(bag.Left);
        var can = "StardewValley.Tools.WateringCan"u8;
        int start = items.IndexOf(can);
        Check(start >= 0 && BitConverter.ToInt32(items[(start + can.Length + 305)..]) == water &&
            items.IndexOf("Parsnip Seeds"u8) > start && items.IndexOf("Basic Fertilizer"u8) > start, "water or crops lost");
    }

    public static byte[] Select(long id, uint tick, uint ack, int slot) => LobbyProtocol.Frame(0, w =>
    {
        w.Write(id);
        w.Root(new(tick, ack), fields =>
        {
            fields.Fields(NetSchema.Farmer, 39, 40, 74);
            // Sprite refresh bundled with a tool change by the local 1.6.15 client.
            fields.Write(Convert.FromHexString("001900000001010C000000000E0000001408000000050000001710000001"));
            fields.Write(slot);
            fields.Write(700L);
        });
    }, id);

    public static void Run()
    {
        var raw = Select(1, 173, 5, 3);
        Check(FarmerDelta.ReadFrame(raw, 1, 5) == new FarmerDelta(173, null, null, 5, 3) &&
            FarmerDelta.ReadFrame(raw, 1, 4) == null && FarmerDelta.ReadFrame(raw, 2, 5) == null &&
            FarmerDelta.ReadFrame(Select(1, 174, 5, 36), 1, 5) == null, "selection, identity or future acknowledgement");
        for (int i = 0; i < raw.Length; i++) Check(FarmerDelta.ReadFrame(raw.AsSpan(0, i), 1, 5) == null, "short selection");
        Console.WriteLine("PASS combined selection and cosmetic fields, client clocks, session binding and truncation");

        var world = LobbySnapshot.NewFarm();
        var player = world.Players[0];
        var bag = world.Entities!.Inventories.Single(b => b.Id == InventoryModel.BackpackId(player.Id));
        var state = new PrivatePlayerState(player.Id, bag, player.Vitals!, player.Skills, player.Equipment, WalletMode.Shared, 300);
        var initial = new NetVersion(24, 1);
        var fields = LobbyProtocol.PlayerChanges(null, state, initial);
        CheckBag(LobbyProtocol.PrivateUpdate(player.Id, initial, fields), player.Id, 6);
        Check(LobbyProtocol.PlayerChanges(state, state, initial).Empty && !LobbyProtocol.Mapped(new("unknown", 2)),
            "identical farmer or unmapped stack");
        var paid = state with { Backpack = bag with { Slots = bag.Slots.SetItem(0, null), Version = bag.Version + 1 } };
        Check(LobbyProtocol.PlayerChanges(state, paid, initial, predictedBackpack: true).Empty &&
            !LobbyProtocol.PlayerChanges(state, paid, initial).Empty &&
            !LobbyProtocol.PlayerChanges(null, paid, initial, predictedBackpack: true).Empty,
            "acknowledge an exact offering without replacing the open menu's inventory");
        var view = PublicLoadout.From(state with { Backpack = bag with { ActiveSlot = 0 } });
        Check(view.Hand == new ItemStack("wood", 1) &&
            PublicLoadout.From(state with { Backpack = bag with { ActiveSlot = 3 } }).Hand?.Instance?.Charge == null,
            "private quantities leaked");
        var version = new NetVersion(30, 2);
        var after = state with { Vitals = state.Vitals with { Stamina = 152.25m },
            Skills = state.Skills.SetItem(SkillKind.Fishing, new(120, 1, 1)) };
        var bytes = LobbyProtocol.PrivateUpdate(player.Id, version, LobbyProtocol.PlayerChanges(state, after, version));
        var r = NetReader.Frame(bytes, 0, LobbyProtocol.HostId, out _);
        Check(r.Int64() == player.Id && r.Root(NetSchema.Farmer, out var actual).Only(85, 98, 101) &&
            actual == version && r.Fields(6).Has(1) && r.Int32() == 120 && r.Int32() == 1 &&
            r.Single() == 152.25f && r.End, "mixed xp, skill and stamina");
        var lobby = LobbyProtocol.Encode(new(world.Calendar, [new(player.Id, "test", "Cabin", 2, Health: 75, MaxHealth: 105)]));
        Check(Encoding.UTF8.GetString(lobby).Contains("<health>75</health><maxHealth>105</maxHealth>"),
            "health missing from XML");
        Console.WriteLine("PASS item mapping, slot privacy, health XML and selective stamina and skill replication");

        var separate = state with { WalletMode = WalletMode.Separate, Gold = 150 };
        var create = new NetVersion(2, 0);
        var money = NetReader.Frame(LobbyProtocol.MoneyUpdate(state, separate, create, default), 13, LobbyProtocol.HostId, out _);
        Check(money.Root(77, out _).Only(0, 16, 17) && money.Int32() == -300 && money.Boolean() &&
            NetDictionary.Single(ref money, out var add) && add == NetEdit.Add && money.Int64() == player.Id &&
            money.Version() == create && money.Version() == default && money.Match("Netcode.NetIntDelta"u8) &&
            money.Int32() == 150 && money.Count(0) == 0 && money.End, "separate wallet");
        money = NetReader.Frame(LobbyProtocol.MoneyUpdate(separate, separate with { Gold = 115 }, new(3, 0), create),
            13, LobbyProtocol.HostId, out _);
        Check(money.Root(77, out _).Only(17) && NetDictionary.Single(ref money, out var delta) && delta == NetEdit.Update &&
            money.Int64() == player.Id && money.Version() == create, "wallet update version");
        var amount = money.Block();
        Check(!amount.Boolean() && amount.Block().Int32() == -35 && amount.End && money.End, "signed balance");
        money = NetReader.Frame(LobbyProtocol.MoneyUpdate(separate, state, new(4, 0), create), 13, LobbyProtocol.HostId, out _);
        Check(money.Root(77, out _).Only(0, 16, 17) && money.Int32() == 300 && !money.Boolean() &&
            NetDictionary.Single(ref money, out var remove) && remove == NetEdit.Remove && money.Int64() == player.Id &&
            money.Version() == create && money.Count(0) == 0 && money.End, "wallet merge");
        Console.WriteLine("PASS shared and individual wallet switching, creation versions and signed gold updates");
    }
}
