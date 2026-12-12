using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using Lidgren.Network;
using Netcode;
using Microsoft.Xna.Framework;
using StardewValley.TerrainFeatures;
using StardewValley;
using StardewValley.Network;
using StardewValley.Tools;

// Independent Netcode roots and UDP peers using the user's installed managed
// libraries. No second copy of the server codecs is used for the payloads.
internal sealed class Pair : IDisposable
{
    private readonly NetClient client;
    private readonly IPAddress server;

    private Pair(IPAddress address = null)
    {
        server = address ?? IPAddress.Loopback;
        client = new NetClient(new NetPeerConfiguration("StardewValley")
        {
            LocalAddress = IPAddress.IsLoopback(server) ? IPAddress.Loopback : IPAddress.Any,
            UseMessageRecycling = false
        });
    }

    private readonly NetRoot<GameLocation> scene = new NetRoot<GameLocation>();
    private readonly Dictionary<long, NetFarmerRoot> peers = new();
    private NetFarmerRoot peer => peers.Values.Single();
    private readonly NetFarmerRoot host = new NetFarmerRoot();
    private readonly NetRoot<FarmerTeam> team = new NetRoot<FarmerTeam>();
    private readonly NetRoot<NetWorldState> world = new NetRoot<NetWorldState>();
    private NetFarmerRoot owner;
    private long id;
    private Farmer Actor => owner.Value;
    private Farm Map => (Farm)scene.Value;

    private static void Require(bool value, string detail)
    {
        if (!value) throw new InvalidDataException(detail);
    }

    private void Send(byte type, Action<BinaryWriter> write)
    {
        using var data = new MemoryStream();
        using var output = new BinaryWriter(data);
        output.Write(type);
        output.Write(id);
        output.Write(0);
        write(output);
        data.Position = 9;
        output.Write((int)data.Length - 13);
        var packet = client.CreateMessage();
        packet.Write(data.ToArray());
        client.SendMessage(packet, NetDeliveryMethod.ReliableOrdered);
    }

    private void Expect(int type, long from, Action<BinaryReader> parse, int timeout = 6000)
    {
        long end = Environment.TickCount64 + timeout;
        while (Environment.TickCount64 < end)
        {
            var packet = client.ReadMessage();
            if (packet == null) { Thread.Sleep(5); continue; }
            if (packet.MessageType == NetIncomingMessageType.StatusChanged &&
                packet.ReadByte() == (byte)NetConnectionStatus.Disconnected)
                throw new IOException("Disconnected " + packet.ReadString());
            if (packet.MessageType != NetIncomingMessageType.Data) continue;
            using var bytes = new MemoryStream(packet.ReadBytes(packet.LengthBytes));
            using var input = new BinaryReader(bytes);
            int kind = input.ReadByte();
            long sender = input.ReadInt64();
            if (type != 12 && kind == 12) continue;
            Require(type == kind && from == sender && input.ReadInt32() == bytes.Length - 13,
                $"peer {id} expected {type}/{from} received {kind}/{sender}");
            parse(input);
            Require(bytes.Position == bytes.Length, $"packet {type} trailing data");
            if (type != 14) Console.WriteLine($"CHECK peer {id} received {type} from {from}");
            return;
        }
        throw new TimeoutException($"Peer {id} waiting for {type}");
    }

    private void Join(int port, long actor, NetRoot<GameLocation> resumedShop = null)
    {
        id = actor;
        client.Start();
        client.Connect(new IPEndPoint(server, port));
        Expect(9, 0, r =>
        {
            r.ReadInt32(); r.ReadInt32(); r.ReadInt32();
            int count = r.ReadByte();
            for (int i = 0; i < count; i++)
            {
                var profile = new NetFarmerRoot();
                profile.ReadFull(r, default);
                if (profile.Value.UniqueMultiplayerID == actor) owner = profile;
            }
        });
        Require(owner != null, "missing available role");
        var selected = owner.Value;
        Require(selected.eventsSeen.Contains("100162") && selected.eventsSeen.Count == 1,
            "offered LAN farmhand skips only the mine introduction");
        owner.Value = null;
        // Assign to a new root after construction to establish the initial
        // single-peer version used when selecting an offered character.
        owner = new NetFarmerRoot();
        owner.Value = selected;
        Send(2, w => owner.CreateConnectionPacket(w, 2L));
        owner.MarkClean();
        Expect(3, 0, r =>
        {
            Require(!r.ReadBoolean(), "entry");
            scene.ReadConnectionPacket(r);
            scene.MarkClean();
            scene.TickTree();
        });
        if (resumedShop != null) ReceiveShop(resumedShop, false);
        Expect(1, -2, r =>
        {
            host.ReadConnectionPacket(r);
            team.ReadConnectionPacket(r);
            world.ReadConnectionPacket(r);
            Require(host.Value.UniqueMultiplayerID == -2, "host");
        });
        ReceiveBag();
    }

    private void Peer(long other) => Expect(2, other, r =>
    {
        r.ReadString();
        var farmer = new NetFarmerRoot();
        farmer.ReadConnectionPacket(r);
        Require(farmer.Value.UniqueMultiplayerID == other, "peer introduction");
        peers.Add(other, farmer);
    });

    private void PeerEdit(long other)
    {
        Expect(0, other, r =>
        {
            Require(r.ReadInt64() == other, "peer");
            peers[other].Read(r);
        });
        for (int i = 0; i < 20; i++) peers[other].TickTree();
    }

    private void ReceiveBag()
    {
        Expect(0, -2, r => { Require(r.ReadInt64() == id, "bag owner"); owner.Read(r); });
        for (int i = 0; i < 20; i++) owner.TickTree();
        owner.MarkClean();
        owner.TickTree();
    }

    private void SendBag()
    {
        Send(0, w => { w.Write(id); owner.Write(w); });
        owner.MarkClean();
        owner.TickTree();
    }

    private void SendFarm()
    {
        Send(6, w => { w.Write(false); w.Write("Farm"); scene.Write(w); });
        scene.MarkClean();
        scene.TickTree();
    }

    private void ReceiveFarm(int timeout = 6000)
    {
        Expect(6, -2, r =>
        {
            Require(!r.ReadBoolean() && r.ReadString() == "Farm", "location header");
            scene.Read(r);
        }, timeout);
        for (int i = 0; i < 20; i++) scene.TickTree();
        scene.MarkClean();
        scene.TickTree();
    }

    private void ReceiveBin(int quantity)
    {
        ReceiveFarm();
        var bin = Map.getShippingBin(Actor);
        Require(quantity == 0 ? bin.Count == 0 : bin.Single().Stack == quantity, "shared bin contents");
    }

    public static void Test(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        var can = (WateringCan)b.Actor.Items[3];
        Require(can.WaterLeft == 0, "empty can");
        can.WaterLeft = 40;
        b.SendBag();
        b.ReceiveBag();
        Require(((WateringCan)b.Actor.Items[3]).WaterLeft == 6, "server can capacity");

        void Deposit()
        {
            a.Actor.Items[0].Stack -= 3;
            a.Map.getShippingBin(a.Actor).Add(ItemRegistry.Create("(O)388", 3));
            a.SendBag();
            a.SendFarm();
            a.ReceiveBin(3);
            a.ReceiveBag();
            b.ReceiveBin(3);
            Require(a.Actor.Items[0].Stack == 7 && b.Actor.Items[0].Stack == 10, "inventory after deposit");
        }

        Deposit();
        a.Map.getShippingBin(a.Actor).RemoveAt(0);
        a.SendFarm();
        a.ReceiveBin(0);
        a.ReceiveBag();
        b.ReceiveBin(0);
        Require(a.Actor.Items[0].Stack == 10, "returned stack");
        Deposit();
        Console.WriteLine("CHECK refill, deposit, undo and repeat");
        b.Send(5, w => { w.Write((short)62); w.Write((short)17); w.Write("Farm"); w.Write((byte)32); });
        a.PeerEdit(2);
        b.PeerEdit(1);
        Require(a.peer.Value.Position == new Vector2(62, 17.25f) * 64, "movement");

        var tile = new Vector2(63, 18);
        a.Map.terrainFeatures.Add(tile, new HoeDirt());
        a.Map.debris.Add(new Debris("(O)330", tile * 64 + new Vector2(32, 32), tile * 64));
        a.SendFarm();
        a.ReceiveFarm();
        Require(a.Map.debris.Count == 0, "client prediction still present");
        a.ReceiveBag();
        b.ReceiveFarm();
        var soil = (HoeDirt)b.Map.terrainFeatures[tile];
        Require(b.Map.debris.Count == 0 && soil.state.Value == 0 && a.Actor.Stamina == 268, "authoritative till");
        soil.state.Value = 1;
        b.SendFarm();
        b.ReceiveBag();
        a.ReceiveFarm();
        Require(((HoeDirt)a.Map.terrainFeatures[tile]).state.Value == 1 &&
            b.Actor.Stamina == 268 && ((WateringCan)b.Actor.Items[3]).WaterLeft == 5, "watering");
        Console.WriteLine("CHECK join, peer, refill, shipping, till and watering");
        a.Actor.CurrentToolIndex = 9;
        a.SendBag();
        a.ReceiveBag();
        b.PeerEdit(1);
        a.Actor.eatObject((StardewValley.Object)a.Actor.Items[9], false);
        a.SendBag();
        a.ReceiveBag();
        b.PeerEdit(1);
        Require(a.Actor.Items[9].Stack == 1 && a.Actor.Stamina == 270 && b.Actor.Stamina == 268, "meal");
        Console.WriteLine("CHECK eating, peer animation and stamina");
        Night(a, b, tile);
        Console.WriteLine("PASS loopback pair, inventory, farming, sleep and credit");
    }

    public static void Resume(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        // Reverse the login order to ensure saved IDs own the right state.
        b.Join(port, 2);
        a.Join(port, 1);
        a.Peer(2);
        b.Peer(1);
        foreach (var p in new[] { a, b })
        {
            Require(p.host.Value.stats.DaysPlayed == 2 && p.team.Value.money.Value == 6 &&
                p.Map.getShippingBin(p.Actor).Count == 0, "restart wallet and date");
            Require(((HoeDirt)p.Map.terrainFeatures[new Vector2(63, 18)]).state.Value == 0 &&
                p.Map.debris.Count == 0, "restart soil");
            Require(p.world.Value.farmhandData.ContainsKey(1) && p.world.Value.farmhandData.ContainsKey(2),
                "restart roster");
        }
        Require(a.Actor.Items[0].Stack == 7 && a.Actor.Items[9].Stack == 1 && a.Actor.CurrentToolIndex == 9 &&
            b.Actor.Items[0].Stack == 10 && b.Actor.Items[9] == null && ((WateringCan)b.Actor.Items[3]).WaterLeft == 5,
            "restart inventory or tool charge");
        Console.WriteLine("PASS loopback pair after server restart and reverse login order");
    }

    private void ReceiveTeam()
    {
        Expect(13, -2, team.Read);
        for (int i = 0; i < 20; i++) team.TickTree();
        team.MarkClean();
        team.TickTree();
    }

    private void SendTeam()
    {
        Send(13, team.Write);
        team.MarkClean();
        team.TickTree();
    }

    // The proposal API resolves NetFarmerRef against the current local roster.
    private void Activate()
    {
        Contracts.UsePlayer(Actor);
        Game1.serverHost = host;
        Game1.netWorldState = world;
        Actor.teamRoot = team;
        host.Value.teamRoot = team;
        Game1.otherFarmers = new NetRootDictionary<long, Farmer>();
        Game1.otherFarmers.Roots.Add(id, owner);
        Game1.otherFarmers.Roots.Add(host.Value.UniqueMultiplayerID, host);
        Game1.otherFarmers.Roots.Add(peer.Value.UniqueMultiplayerID, peer);
        Require(new NetFarmerRef { UID = id }.Value == Actor, "local farmer lookup");
    }

    // This action is performed by the installed client. Only the map-change
    // request uses the existing test helper's direct LAN transport.
    public static void Resident(int port, bool resume)
    {
        using var viewer = new Pair();
        viewer.Join(port, 1);
        var actor = viewer.Actor;
        if (resume)
        {
            Require(actor.friendshipData.TryGetValue("Pierre", out var saved) && saved.TalkedToToday &&
                saved.Points == 12 && saved.GiftsToday == 1 && saved.GiftsThisWeek == 1 &&
                saved.LastGiftDate?.DayOfMonth == 1 && actor.Items[0].Stack == 9, "saved private NPC friendship");
            Console.WriteLine("PASS loopback private resident dialogue, gifts and points after server restart");
            return;
        }

        using var observer = new Pair();
        observer.Join(port, 2);
        viewer.Peer(2);
        observer.Peer(1);
        viewer.Activate();
        Game1.characterData = DataLoader.Characters(Game1.content);
        Game1.NPCGiftTastes = DataLoader.NpcGiftTastes(Game1.content);
        Game1.dayOfMonth = 1;
        Game1.year = 1;
        Game1.timeOfDay = 1000;
        var shop = new NetRoot<GameLocation>();
        viewer.Send(5, w => { w.Write((short)5); w.Write((short)17); w.Write("SeedShop"); w.Write((byte)36); });
        viewer.Expect(3, 0, r =>
        {
            Require(r.ReadBoolean(), "active shop");
            shop.ReadConnectionPacket(r);
        });
        observer.PeerEdit(1);
        var resident = shop.Value.characters.Single();
        Game1.locations.Add(shop.Value);
        Game1.currentLocation = shop.Value;
        actor.currentLocation = shop.Value;
        actor.Position = resident.Position + new Vector2(64, 16);
        actor.FacingDirection = 3;
        void Interact()
        {
            viewer.owner.MarkClean();
            viewer.owner.TickTree();
            Require(resident.checkAction(actor, shop.Value), "resident interaction");
            viewer.SendBag();
            Game1.activeClickableMenu = null;
            actor.CanMove = true;
            Game1.currentSpeaker = null;
            Game1.dialogueUp = false;
            viewer.ReceiveBag();
        }
        Interact();
        Require(actor.friendshipData.TryGetValue(resident.Name, out var talked) && talked.TalkedToToday &&
            talked.Points == 2 && talked.GiftsToday == 0, "talk projection");
        actor.CurrentToolIndex = 0;
        viewer.SendBag();
        viewer.ReceiveBag();
        observer.PeerEdit(1);
        Interact();
        Require(actor.friendshipData.TryGetValue(resident.Name, out var gifted) &&
            gifted.TalkedToToday && gifted.Points == 12 && gifted.GiftsToday == 1 && gifted.GiftsThisWeek == 1 &&
            actor.Items[0].Stack == 9 && !observer.Actor.friendshipData.ContainsKey(resident.Name),
            "gift projection and role isolation");
        viewer.Send(5, w => { w.Write((short)60); w.Write((short)17); w.Write("Farm"); w.Write((byte)36); });
        viewer.Expect(3, 0, r =>
        {
            Require(r.ReadBoolean(), "farm return");
            new NetRoot<GameLocation>().ReadConnectionPacket(r);
        });
        Console.WriteLine("PASS loopback real NPC.checkAction talk and held gift with server correction");
    }

    public static void Gift(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        foreach (var p in new[] { a, b }) { p.team.MarkClean(); p.team.TickTree(); }
        a.Actor.CurrentToolIndex = 0;
        a.SendBag();
        a.ReceiveBag();
        b.PeerEdit(1);
        a.Activate();
        a.team.Value.SendProposal(b.Actor, ProposalType.Gift, a.Actor.Items[0].getOne());
        a.SendTeam();
        b.Activate();
        b.ReceiveTeam();
        var incoming = b.team.Value.GetIncomingProposal();
        Require(incoming?.sender.UID == 1 && incoming.receiver.UID == 2 && incoming.gift.Value.Stack == 1 &&
            incoming.gift.Value.QualifiedItemId == "(O)388", "incoming gift");
        incoming.response.Value = ProposalResponse.Accepted;
        b.SendTeam();
        b.ReceiveTeam();
        Require(b.team.Value.GetIncomingProposal() == null, "pending response");
        b.ReceiveBag();
        a.Activate();
        a.ReceiveTeam();
        Require(a.team.Value.GetOutgoingProposal().response.Value == ProposalResponse.Accepted, "accepted");
        a.team.Value.RemoveOutgoingProposal();
        a.SendTeam();
        a.ReceiveBag();
        Require(a.Actor.Items[0].Stack == 9 && b.Actor.Items[0].Stack == 11,
            $"transfer {a.Actor.Items[0].Stack}/{b.Actor.Items[0].Stack}");
        a.team.Value.SendProposal(b.Actor, ProposalType.Gift, a.Actor.Items[0].getOne());
        a.SendTeam();
        a.ReceiveTeam();
        Require(a.team.Value.GetOutgoingProposal().response.Value == ProposalResponse.Rejected, "daily gift limit");
        Console.WriteLine("PASS loopback pair with one accepted and one rejected gift");
    }

    public static void Separate(int port)
    {
        using var a = new Pair();
        using var b = new Pair();
        a.Join(port, 1);
        b.Join(port, 2);
        b.Peer(1);
        a.Peer(2);
        foreach (var player in new[] { a, b })
        {
            Require(player.team.Value.useSeparateWallets.Value && player.team.Value.individualMoney.Count() == 1 &&
                player.team.Value.individualMoney.ContainsKey(player.id), "wallet isolation");
            Require(player.Map.buildings.OfType<StardewValley.Buildings.ShippingBin>().Count() == 1, "missing bin");
            Require(player.Actor.personalShippingBin.Value.Count == 0, "initial personal bin");
        }

        void SendDeposit(Pair p, int slot, int amount)
        {
            var stack = p.Actor.Items[slot];
            stack.Stack -= amount;
            p.Actor.personalShippingBin.Value.Add(ItemRegistry.Create(stack.QualifiedItemId, amount));
            p.SendBag();
        }
        SendDeposit(a, 0, 3);
        SendDeposit(b, 1, 4);
        a.ReceiveBag();
        b.ReceiveBag();
        Require(a.Actor.personalShippingBin.Value.Single().Stack == 3 && a.Actor.Items[0].Stack == 7 &&
            b.Actor.personalShippingBin.Value.Single().Stack == 4 && b.Actor.Items[1].Stack == 1, "concurrent shipments");
        a.Actor.personalShippingBin.Value.RemoveAt(0);
        a.SendBag();
        a.ReceiveBag();
        Require(a.Actor.personalShippingBin.Value.Count == 0 && a.Actor.Items[0].Stack == 10, "private undo");
        SendDeposit(a, 0, 2);
        a.ReceiveBag();
        Require(a.Actor.personalShippingBin.Value.Single().Stack == 2 && a.Actor.Items[0].Stack == 8, "second shipment");
        Night(a, b, null);
        Console.WriteLine("PASS loopback pair with separate bins, concurrent deposits, personal undo and two payouts");
    }

    private GameLocation Home => Map.buildings.Single(b => b.indoors.Value != null).indoors.Value;
    private StardewValley.Objects.Chest Starter => (StardewValley.Objects.Chest)Home.objects[new Vector2(3, 3)];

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
        a.Actor.Position = gate * 64;
        a.SendBag();
        a.ReceiveBag();
        Require(a.Actor.Position == new Vector2(60, 17) * 64, "blocked position correction");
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
            Require(p.Home.objects[jar].heldObject.Value == null && p.Map.objects.Count() == 0, "cleared interior batch");
        }
        b.ReceiveBag();
        Require(b.Actor.Items.Single(i => i?.QualifiedItemId == "(O)342").Stack == 1, "collected output");
        Console.WriteLine("PASS loopback cabin sign, timed jar, shared progress and collection by second player");
    }

    private void ReceiveShop(NetRoot<GameLocation> shop, bool activate)
    {
        Expect(3, 0, r =>
        {
            Require(r.ReadBoolean() == activate, "wrong activation state on shop load");
            shop.ReadConnectionPacket(r);
        });
        for (int i = 0; i < 20; i++) shop.TickTree();
        Require(shop.Value.Name == "SeedShop", "expected shop");
    }

    private void EnterShop(NetRoot<GameLocation> shop)
    {
        Send(5, w => { w.Write((short)4); w.Write((short)19); w.Write("SeedShop"); w.Write((byte)36); });
        ReceiveShop(shop, true);
    }

    private void ReceiveResident(NetRoot<GameLocation> shop)
    {
        Expect(6, -2, r =>
        {
            Require(!r.ReadBoolean() && r.ReadString() == "SeedShop", "wrong room for NPC move");
            shop.Read(r);
        }, 14000);
        for (int i = 0; i < 30; i++) shop.TickTree();
    }

    public static void Residents(int port, bool resume)
    {
        Game1.characterData = DataLoader.Characters(Game1.content);
        using var a = new Pair();
        using var b = new Pair();
        var first = new NetRoot<GameLocation>();
        var second = new NetRoot<GameLocation>();
        void Compare(int x)
        {
            var p = first.Value.characters.Single();
            var q = second.Value.characters.Single();
            Require(p != q && p.Name == "Pierre" && p.Name == q.Name && p.Tile == new Vector2(x, 17) &&
                p.Position == q.Position, $"different shopkeeper positions {p.Tile}, {q.Tile} expected {x},17");
        }
        if (resume)
        {
            b.Join(port, 2, second);
            a.Join(port, 1, first);
            a.Peer(2);
            b.Peer(1);
            Require(a.host.Value.stats.DaysPlayed == 2 && b.host.Value.stats.DaysPlayed == 2, "saved day");
            Compare(5);
            Console.WriteLine("PASS loopback scheduled residents after restart and reverse login");
            return;
        }

        a.Join(port, 1);
        b.Join(port, 2);
        a.Peer(2);
        b.Peer(1);
        void Visit()
        {
            a.EnterShop(first);
            b.PeerEdit(1);
            b.EnterShop(second);
            b.PeerEdit(1);
            a.PeerEdit(2);
        }
        Visit();
        Compare(3);
        var residentA = first.Value.characters.Single();
        var residentB = second.Value.characters.Single();
        a.ReceiveResident(first);
        b.ReceiveResident(second);
        Compare(4);
        Require(first.Value.characters.Single() == residentA && second.Value.characters.Single() == residentB,
            "NPC replaced at opening");
        MeetIndoors(a, b);
        a.Walk(5, 7.25f, b);
        b.Walk(6, 8, a);
        b.Walk(9, 7.25f, a);
        Settle(new[] { a, b }, null, false);
        first = new NetRoot<GameLocation>();
        second = new NetRoot<GameLocation>();
        Visit();
        Compare(5);
        Console.WriteLine("PASS loopback two independent residents at dawn, opening and next morning");
    }

    private void EnterCabin()
    {
        Send(5, w => { w.Write((short)3); w.Write((short)8); w.Write("Cabin"); w.Write((byte)33); });
    }

    private void Walk(int x, float y, Pair observer)
    {
        Actor.Position = new Vector2(x, y) * 64;
        SendBag();
        observer.PeerEdit(id);
        Require(observer.peer.Value.Position == Actor.Position, "peer walk");
    }

    private static void Vote(Pair[] players, string name)
    {
        int waiting = 0;
        foreach (var sender in players)
        {
            sender.Send(31, w => { w.Write(name); w.Write((byte)0); });
            waiting++;
            foreach (var p in players)
                p.Expect(31, -2, r => Require(r.ReadString() == name && r.ReadByte() == 6 &&
                    r.ReadInt32() == waiting && r.ReadInt32() == players.Length, "readiness " + name));
        }
        int token = 0;
        foreach (var p in players)
        {
            p.Expect(31, -2, r =>
            {
                Require(r.ReadString() == name && r.ReadByte() == 2, "lock");
                int sent = r.ReadInt32();
                Require(sent > 0 && (token == 0 || sent == token), "shared lock ID");
                token = sent;
            });
            p.Send(31, w => { w.Write(name); w.Write((byte)4); w.Write(token); });
        }
        foreach (var p in players)
            p.Expect(31, -2, r => Require(r.ReadString() == name && r.ReadByte() == 8, "vote end"));
        Console.WriteLine($"CHECK {players.Length} ready for {name}");
    }

    private void Barrier(string name, long sender) =>
        Expect(14, sender, r => Require(r.ReadByte() == 1 && r.ReadString() == name, "night step " + name));

    private void Variable(string name) => Expect(14, -2, r =>
    {
        Require(r.ReadByte() == 0 && r.ReadString() == name && r.ReadByte() == 0 && r.ReadString().Length > 0, name);
        r.BaseStream.Position = r.BaseStream.Length;
    });

    public static void Four(int port, IPAddress server = null)
    {
        using var one = new Pair(server);
        using var two = new Pair(server);
        using var three = new Pair(server);
        using var four = new Pair(server);
        var players = new[] { one, two, three, four };
        for (int i = 0; i < players.Length; i++)
        {
            var current = players[i];
            current.Join(port, i + 1);
            foreach (var other in players.Take(i))
            {
                other.Peer(current.id);
                current.Peer(other.id);
            }
            var home = current.Map.buildings.Single(b => b.indoors.Value != null).indoors.Value;
            Require(current.host.Value.stats.DaysPlayed == 1, "Use a fresh four-player test farm on day one");
            Require(current.world.Value.farmhandData.Count() == 4 &&
                home.furniture.OfType<StardewValley.Objects.BedFurniture>().Count() == 4, "four beds or profiles");
        }
        for (int i = 0; i < players.Length; i++)
        {
            var current = players[i];
            current.EnterCabin();
            foreach (var p in players.Where(p => p != current)) p.PeerEdit(current.id);
            foreach (var p in players.Take(i)) current.PeerEdit(p.id);
        }
        for (int i = 0; i < players.Length; i++)
        {
            var current = players[i];
            var bed = new Vector2(5 + i % 2 * 4, 5.25f + i / 2 * 4);
            foreach (var tile in new[] { new Vector2(6, 8), bed })
            {
                current.Actor.Position = tile * 64;
                current.SendBag();
                foreach (var p in players.Where(p => p != current))
                {
                    p.PeerEdit(current.id);
                    Require(p.peers[current.id].Value.Position == tile * 64, "peer movement");
                }
            }
        }
        Settle(players, null, false);
        string transport = server == null ? "loopback" : "LAN";
        Console.WriteLine($"PASS {transport} four occupied beds, 12 peer roots and synchronized morning");
    }

    private static void MeetIndoors(Pair a, Pair b)
    {
        a.EnterCabin();
        b.PeerEdit(1);
        b.EnterCabin();
        b.PeerEdit(1);
        a.PeerEdit(2);
    }

    private static void Night(Pair a, Pair b, Vector2? tile)
    {
        var players = new[] { a, b };
        MeetIndoors(a, b);
        a.Walk(5, 7.25f, b);
        b.Walk(6, 8, a);
        b.Walk(9, 7.25f, a);
        Settle(players, tile, true);
    }

    private static void Settle(Pair[] players, Vector2? tile, bool payouts, int extraObjects = 0)
    {
        Vote(players, "sleep");
        foreach (var p in players)
        {
            if (tile.HasValue) p.ReceiveBin(0);
            else if (payouts)
            {
                p.ReceiveBag();
                Require(p.Actor.personalShippingBin.Value.Count == 0, "unsettled bin");
            }
            p.Expect(30, -2, _ => { });
            p.Barrier("start", -2);
        }
        string[] steps =
        {
            "start", "date", "sleep", "dishOfTheDay", "handleMiniShippingBins", "player.dayupdate",
            "player.divorce", "player.finishDivorce", "updateFarmLayout", "player.wallets", "clearShipping",
            "sendFarmhands", "saveFarmhands", "specialOrders", "processOrders", "questOfTheDay",
            "updateWeather", "buildingUpgrades", "removeItemsFromWorld", "mail", "checkcompletion"
        };
        foreach (string step in steps)
        {
            foreach (var p in players) p.Send(14, w => { w.Write((byte)1); w.Write(step); });
            foreach (var p in players)
            {
                if (step == "start")
                {
                    p.Expect(12, -2, p.world.Read);
                    p.Expect(13, -2, p.team.Read);
                    p.Expect(0, -2, r => { Require(r.ReadInt64() == -2, "host"); p.host.Read(r); });
                }
                else p.Barrier(step, -2);
                foreach (var other in players.Where(other => other != p)) p.Barrier(step, other.id);
                switch (step)
                {
                    case "date": p.Variable("seed"); break;
                    case "dishOfTheDay": p.Variable("weddingsToday"); p.Variable("additional_shipped_items"); break;
                    case "removeItemsFromWorld": p.Variable("farmEvent"); break;
                    case "checkcompletion": p.Variable("finished"); p.Variable("saved"); break;
                }
            }
        }
        Vote(players, "ready_for_save");
        Vote(players, "wakeup");
        foreach (var p in players)
        {
            if (tile.HasValue) p.ReceiveFarm();
            for (int i = 0; i < extraObjects; i++) p.ReceiveFarm();
            p.ReceiveBag();
            if (payouts) p.Expect(13, -2, p.team.Read);
            foreach (var other in players.Where(other => other != p)) p.PeerEdit(other.id);
            for (int i = 0; i < 20; i++) { p.team.TickTree(); p.host.TickTree(); p.world.TickTree(); }
            Require(p.Actor.Stamina == 270 && p.host.Value.stats.DaysPlayed == 2, "morning");
            if (tile.HasValue)
                Require(p.team.Value.money.Value == 6 && ((HoeDirt)p.Map.terrainFeatures[tile.Value]).state.Value == 0,
                    "single shared credit and dry soil");
            else if (payouts) Require(p.team.Value.money.Value == 0 && p.team.Value.individualMoney.Count() == 1 &&
                p.team.Value.individualMoney[p.id].Value == (p.id == 1 ? 4 : 12), "individual balance");
        }
    }

    public void Dispose() => client.Shutdown("done");
}
