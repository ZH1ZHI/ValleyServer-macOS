using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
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
internal sealed partial class Pair : IDisposable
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

    private NetRoot<GameLocation> scene;
    private NetRoot<GameLocation> outside;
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
        SendBytes(data.ToArray());
    }

    private void SendBytes(byte[] bytes)
    {
        var packet = client.CreateMessage();
        packet.Write(bytes);
        client.SendMessage(packet, NetDeliveryMethod.ReliableOrdered);
    }

    private long Expect(int type, long from, Action<BinaryReader> parse, int timeout = 6000, bool morningSoil = false,
        (int Type, Action<BinaryReader> Parse)? alternative = null, HashSet<long> introductions = null)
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
            // Rain and residual moisture determine which fields change at
            // dawn. Read every such update into the normal cached farm root.
            if (morningSoil && kind == 6)
            {
                Require(sender == -2 && input.ReadInt32() == bytes.Length - 13, "overnight soil frame");
                ReadLocation(scene, input);
                Require(bytes.Position == bytes.Length, "overnight soil trailing data");
                continue;
            }
            if (alternative is { } other && kind == other.Type) (type, parse) = other;
            if (introductions != null)
            {
                Require(type == 2 && kind == 2 && introductions.Remove(sender), $"unexpected or duplicate peer {sender}");
                from = sender;
            }
            Require(type == kind && from == sender && input.ReadInt32() == bytes.Length - 13,
                $"peer {id} expected {type}/{from} received {kind}/{sender}");
            parse(input);
            Require(bytes.Position == bytes.Length, $"packet {type} trailing data");
            if (type != 14) Console.WriteLine($"CHECK peer {id} received {type} from {from}");
            return sender;
        }
        throw new TimeoutException($"Peer {id} waiting for {type}/{from} after {timeout}ms, state {client.ConnectionStatus}");
    }

    private void Join(int port, long actor, string resume = null)
    {
        Offer(port, actor);
        SelectRole();
        EnterFarm(resume);
    }

    private void Offer(int port, long actor)
    {
        id = actor;
        client.Start();
        long start = Environment.TickCount64;
        client.Connect(new IPEndPoint(server, port));
        Console.WriteLine($"CHECK peer {id} connecting");
        Expect(9, 0, r =>
        {
            Console.WriteLine($"CHECK peer {id} roster in {Environment.TickCount64 - start}ms");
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
    }

    private void SelectRole()
    {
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
    }

    private void EnterFarm(string resume = null)
    {
        scene = ReceiveMap(false);
        if (resume != null) outside = ReceiveMap(false, resume);
        Expect(1, -2, r =>
        {
            host.ReadConnectionPacket(r);
            team.ReadConnectionPacket(r);
            world.ReadConnectionPacket(r);
            Require(host.Value.UniqueMultiplayerID == -2, "host");
        });
        ReceiveBag();
    }

    private void Peer(long other, HashSet<long> introductions = null)
    {
        var farmer = new NetFarmerRoot();
        long sender = Expect(2, other, r =>
        {
            r.ReadString();
            farmer.ReadConnectionPacket(r);
        }, introductions: introductions);
        Require(farmer.Value.UniqueMultiplayerID == sender, "peer introduction");
        peers.Add(sender, farmer);
    }

    private void PeerEdit(long other)
    {
        Expect(0, other, r =>
        {
            Require(r.ReadInt64() == other, "peer");
            peers[other].Read(r);
        });
        for (int i = 0; i < 20; i++) peers[other].TickTree();
    }

    private void ReceiveBag(bool morningSoil = false) =>
        Expect(0, -2, ReadBag, morningSoil: morningSoil);

    private void ReadBag(BinaryReader reader)
    {
        Require(reader.ReadInt64() == id, "bag owner");
        owner.Read(reader);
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

    private NetRoot<GameLocation> ReceiveMap(bool activate, string name = "Farm")
    {
        var loaded = new NetRoot<GameLocation>();
        Expect(3, 0, r =>
        {
            Require(r.ReadBoolean() == activate, "scene activation");
            loaded.ReadConnectionPacket(r);
            Require(loaded.Value.Name == name, "wrong map " + name);
            loaded.MarkClean();
            loaded.TickTree();
        });
        return loaded;
    }

    private void SendFarm()
    {
        Send(6, w => { w.Write(false); w.Write("Farm"); scene.Write(w); });
        scene.MarkClean();
        scene.TickTree();
    }

    private void ReceiveFarm(int timeout = 6000) => ReceiveLocation(scene, timeout);

    private void ReceiveLocation(NetRoot<GameLocation> root, int timeout = 6000) =>
        Expect(6, -2, r => ReadLocation(root, r), timeout);

    private static void ReadLocation(NetRoot<GameLocation> root, BinaryReader r)
    {
        Require(!r.ReadBoolean() && r.ReadString() == root.Value.Name, "location header");
        root.Read(r);
        for (int i = 0; i < 20; i++) root.TickTree();
        root.MarkClean();
        root.TickTree();
    }

    private void ReceiveBin(int quantity)
    {
        ReceiveFarm();
        var bin = Map.getShippingBin(Actor);
        Require(quantity == 0 ? bin.Count == 0 : bin.Single().Stack == quantity, "shared bin contents");
    }

    // The two fixture clients always share an explicit endpoint. All other
    // suites retain their own loopback, capacity or four-player setup.
    public static void RunP1(int port, string scenario, IPAddress address)
    {
        Func<int, Pair, Pair, string> run = scenario switch
        {
            "field" => Field,
            "orchard" => Orchard,
            "woodlot" => Woodlot,
            "greenhouse" => Greenhouse,
            "well-menu-resume" => WellResume,
            "well-layout" or "well-layout-resume" => (p, a, b) => WellLayout(p, a, b, scenario == "well-layout-resume"),
            "well-menu" or "carpenter-menu" or "barn-menu" or "carpenter-separate" or
                "upgrade-coop" or "upgrade-barn" or "deluxe-coop" or "deluxe-barn" =>
                (p, a, b) => BuildMenu(p, a, b, scenario),
            "ranch-supplies" => RanchSupplies,
            "ranch-supplies-resume" => RanchSuppliesResume,
            "ranch-supplies-dawn" => RanchSuppliesDawn,
            "barn-tools" => BarnTools,
            "barn-tools-resume" => BarnToolsResume,
            "layout" or "layout-resume" => (p, a, b) => RanchLayout(p, a, b, scenario == "layout-resume"),
            "incubation" or "incubation-resume" => (p, a, b) => Incubation(p, a, b, scenario == "incubation-resume"),
            "incubator-input" or "incubator-input-resume" => (p, a, b) =>
                Incubation(p, a, b, scenario == "incubator-input-resume", direct: true),
            "incubation-hatch" or "incubation-rejoin" => (p, a, b) => HatchChick(p, a, b, scenario == "incubation-rejoin"),
            "calf-name" or "calf-name-resume" => (p, a, b) => NameCalf(p, a, b, scenario == "calf-name-resume"),
            "breeding" or "breeding-resume" => (p, a, b) => Birth(p, a, b, scenario == "breeding-resume"),
            "ranch" => Ranch,
            "pasture" => Pasture,
            "scythe" => Scythe,
            "cut-crops" or "cut-wheat" or "cut-rice" or "cut-fiber" or "cut-full" or "cut-race" or "cut-indoor"
                or "cut-mixed" or "cut-mixed-full" =>
                (p, a, b) => CutCrops(p, a, b, scenario),
            "grass-starter" or "grass-bag" => (s, x, y) => GrassStarter(s, x, y, scenario == "grass-bag"),
            "ranch-resume" => RanchResume,
            "animal-race" => LastStall,
            "menu-chicken" or "menu-chicken-resume" or "menu-duck" or "menu-rabbit" or "menu-cow" or
                "menu-goat" or "menu-sheep" or "menu-pig" or "animal-separate" =>
                (p, a, b) => LivestockMenu(p, a, b, scenario),
            "buy-animal" => RanchShop,
            "workshop" => Workshop,
            "smelting" => Smelting,
            "preserves" => Preserves,
            "passive" => OutdoorMachines,
            "elevator" => Elevator,
            "combat" => Combat,
            "sword" => Sword,
            "pursuit" => Pursuit,
            "mining" => Mining,
            _ => throw new ArgumentException("Unrecognized case " + scenario)
        };
        using var a = new Pair(address);
        using var b = new Pair(address);
        string transport = IPAddress.IsLoopback(address) ? "loopback" : "LAN " + scenario;
        Console.WriteLine($"PASS {transport} {run(port, a, b)}");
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
        can.WaterLeft = can.waterCanMax;
        b.SendBag();
        b.ReceiveBag();
        Require(((WateringCan)b.Actor.Items[3]).WaterLeft == 40, "server can capacity");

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
            b.Actor.Stamina == 268 && ((WateringCan)b.Actor.Items[3]).WaterLeft == 39, "watering");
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
            b.Actor.Items[0].Stack == 10 && b.Actor.Items[9] == null && ((WateringCan)b.Actor.Items[3]).WaterLeft == 39,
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
    public static void Resident(int port, bool resume, bool birthday = false)
    {
        using var viewer = new Pair();
        viewer.Join(port, 1);
        var actor = viewer.Actor;
        int day = birthday ? 26 : 1;
        int expected = birthday ? 1400 : 300;
        int weekly = birthday ? 2 : 1;
        viewer.Board("!today", birthday ? "Birthday Pierre" : "Spring 1 Mon");
        viewer.Board("!tomorrow", birthday ? "Birthday Emily" : "Spring 2 Tue");
        viewer.Board("!shops", birthday ? "Cart 06:00" : "Carpenter 09:00");
        if (resume)
        {
            Require(actor.friendshipData.TryGetValue("Pierre", out var saved) && saved.TalkedToToday &&
                saved.Points == expected && actor.getFriendshipHeartLevelForNPC("Pierre") == expected / 250 &&
                saved.GiftsToday == 1 && saved.GiftsThisWeek == weekly &&
                saved.LastGiftDate?.DayOfMonth == day && actor.Items[0].Stack == 9, "saved private NPC friendship");
            viewer.Board("!friends Pierre", birthday ? "56/100" : "12/100");
            viewer.Board("!find 皮埃尔", "SeedShop 4,17", 3);
            Console.WriteLine("PASS loopback private resident dialogue, gifts and points after server restart");
            return;
        }

        using var observer = new Pair();
        observer.Join(port, 2);
        viewer.Peer(2);
        observer.Peer(1);
        viewer.Board("!friends", birthday ? "Pierre" : "Haley");
        viewer.Board("!friends pIeRrE", birthday ? "Today" : "Parsnip");
        viewer.Board("!friends Unknown", "!friends Pierre");
        viewer.Board("!find pIeRrE", "Town 43,57");
        viewer.Board("!find 皮埃尔", "杂货店", 3);
        viewer.Board("!friends 皮埃尔", birthday ? "Today" : "Parsnip", 3);
        viewer.Board("!find", "Pierre");
        viewer.Activate();
        Game1.characterData = DataLoader.Characters(Game1.content);
        Game1.NPCGiftTastes = DataLoader.NpcGiftTastes(Game1.content);
        Game1.dayOfMonth = day;
        Game1.year = 1;
        Game1.season = Season.Spring;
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
        Require(resident.isBirthday() == birthday, "resident birthday on the client");
        viewer.Board("!find Pierre", $"SeedShop {(int)(resident.Position.X / 64)},{(int)(resident.Position.Y / 64)}");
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
            talked.Points == (birthday ? 550 : 50) && talked.GiftsToday == 0, "talk projection");
        actor.CurrentToolIndex = 0;
        viewer.SendBag();
        viewer.ReceiveBag();
        Interact();
        Require(actor.friendshipData.TryGetValue(resident.Name, out var gifted) &&
            gifted.TalkedToToday && gifted.Points == expected && gifted.GiftsToday == 1 && gifted.GiftsThisWeek == weekly &&
            actor.getFriendshipHeartLevelForNPC(resident.Name) == expected / 250 &&
            actor.Items[0].Stack == 9 && !observer.Actor.friendshipData.ContainsKey(resident.Name),
            "gift projection and role isolation");
        viewer.Board("!friends Pierre", birthday ? "56/100" : "12/100");
        observer.Board("!friends Pierre", "0/100");
        viewer.Send(5, w => { w.Write((short)60); w.Write((short)17); w.Write("Farm"); w.Write((byte)36); });
        viewer.Expect(3, 0, r =>
        {
            Require(r.ReadBoolean(), "farm return");
            new NetRoot<GameLocation>().ReadConnectionPacket(r);
        });
        // The observer stayed on Farm. Its next edit should be the reunion,
        // with one visible item, never the intervening shop inventory edits.
        observer.PeerEdit(1);
        var returned = observer.peer.Value;
        Require(returned.Position == new Vector2(60, 17.25f) * 64 &&
            returned.CurrentItem is { Stack: 1 } && returned.CurrentItem.QualifiedItemId == (birthday ? "(O)24" : "(O)388"),
            "shop return restores position and public hand together");
        Console.WriteLine(birthday
            ? "PASS loopback birthday, gold gift after weekly limit, five hearts and farm reunion"
            : "PASS loopback real NPC.checkAction talk, private gift, one heart and farm reunion");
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

    private GameLocation Home => Map.buildings.Single(b => b.indoors.Value?.NameOrUniqueName == "Cabin").indoors.Value;
    private StardewValley.Objects.Chest Starter => (StardewValley.Objects.Chest)Home.objects[new Vector2(3, 3)];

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
            b.Join(port, 2, "SeedShop");
            second = b.outside;
            a.Join(port, 1, "SeedShop");
            first = a.outside;
            a.Peer(2);
            b.Peer(1);
            Require(a.host.Value.stats.DaysPlayed == 2 && b.host.Value.stats.DaysPlayed == 2, "saved day");
            Compare(5);
            b.Board("!find 皮埃尔", "SeedShop 5,17", 3);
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
        a.Board("!find Pierre", "SeedShop 4,17");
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
        a.Board("!find Pierre", "SeedShop 5,17");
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
        // Sleep is acknowledged only after the host's durable overnight
        // snapshot. Keep the normal packet deadline for all other votes.
        long started = Environment.TickCount64;
        foreach (var p in players)
            p.Expect(31, -2, r => Require(r.ReadString() == name && r.ReadByte() == 8, "vote end"),
                name == "sleep" ? 30000 : 6000);
        if (name == "sleep")
            Console.WriteLine($"SETTLED day {players[0].host.Value.stats.DaysPlayed} in {Environment.TickCount64 - started}ms");
        Console.WriteLine($"CHECK {players.Length} ready for {name}");
    }

    private void Barrier(string name, long sender) =>
        Expect(14, sender, r => Require(r.ReadByte() == 1 && r.ReadString() == name, "night step " + name));

    private void Variable(string name) => Expect(14, -2, r =>
    {
        Require(r.ReadByte() == 0 && r.ReadString() == name && r.ReadByte() == 0 && r.ReadString().Length > 0, name);
        r.BaseStream.Position = r.BaseStream.Length;
    });

    private T WorldField<T>(string name) => (T)typeof(NetWorldState).GetField(name,
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(world.Value);

    private void CheckRosterDay(int day, int count, long? joiningSince = null, int startTime = 600,
        JsonElement? restored = null)
    {
        // The host clock runs while the other slots are still being selected.
        // A freshly settled morning must still be exactly 06:00.
        int clock = WorldField<NetInt>("timeOfDay").Value;
        long minutes = joiningSince.HasValue ? (Environment.TickCount64 - joiningSince.Value) / 7000 * 10 : 0;
        int elapsed = (clock / 100 - startTime / 100) * 60 + clock % 100 - startTime % 100;
        Require(clock >= startTime && clock < 2600 && clock % 100 < 60 && clock % 10 == 0 && elapsed <= minutes,
            $"unexpected clock {clock} on peer {id}, day {day}, at most {minutes} minutes since {startTime}");
        Require(WorldField<NetInt>("year").Value == (day - 1) / 112 + 1 &&
            (int)WorldField<NetEnum<Season>>("season").Value == (day - 1) / 28 % 4 &&
            WorldField<NetInt>("dayOfMonth").Value == (day - 1) % 28 + 1 &&
            WorldField<NetInt>("daysPlayed").Value == day &&
            host.Value.stats.DaysPlayed == day, $"calendar on peer {id} day {day}");
        Require(world.Value.CurrentPlayerLimit == count && world.Value.HighestPlayerLimit == count &&
            world.Value.farmhandData.Count() == count && peers.Count == count - 1 &&
            Enumerable.Range(1, count).All(n => world.Value.farmhandData.ContainsKey(n) &&
                (n == id || peers.ContainsKey(n))), $"roster or peers on peer {id} day {day}");
        if (restored is not { } plan)
        {
            Require(Actor.Items[0]?.Stack == 10 && Actor.craftingRecipes.Count() == 4 &&
                Map.objects.Values.Count(o => o.IsSpawnedObject) == 4, $"inventory, recipes or sites on peer {id} day {day}");
            return;
        }

        // On a restored world, compare each role to its saved state, including
        // players in other locations. No substitutions from a fresh farm.
        var roles = plan.GetProperty("roles");
        foreach (var n in Enumerable.Range(1, count))
        {
            var role = roles[n - 1];
            var farmer = n == id ? Actor : peers[n].Value;
            var target = new Vector2(role.GetProperty("x").GetSingle(), role.GetProperty("y").GetSingle()) * 64;
            // A cabin uses the default home spawn, with no disconnect override.
            // The other viewers still receive this player's exact saved position.
            var position = n == id ? farmer.disconnectPosition.Value : farmer.Position;
            var expected = n == id && role.GetProperty("map").GetString() == "Cabin" ? Vector2.Zero : target;
            Require(farmer.UniqueMultiplayerID == n && position == expected,
                $"saved position of {n} on {id}: {position} expected {expected}");
        }
        var mine = roles[(int)id - 1];
        var map = mine.GetProperty("map").GetString();
        var landing = map == "Cabin" ? Home : outside?.Value ?? Map;
        bool resumeMatches = map == "Cabin"
            ? Actor.disconnectDay.Value == -1 && string.IsNullOrEmpty(Actor.disconnectLocation.Value)
            : Actor.disconnectDay.Value == day && Actor.disconnectLocation.Value == map;
        Require(landing.NameOrUniqueName == map && resumeMatches, $"saved day and scene of {id}");
        var water = mine.GetProperty("water");
        Require(Actor.Items.OfType<WateringCan>().Count() == water.GetArrayLength(), $"can count on {id}");
        foreach (var item in water.EnumerateArray())
            Require(Actor.Items[item[0].GetInt32()] is WateringCan can && can.UpgradeLevel == item[1].GetInt32()
                && can.WaterLeft == item[2].GetInt32(), $"saved watering can on {id}");
        CheckRestoredBuildings(plan);
        Console.WriteLine($"CHECK restored {id} at {map} with {count - 1} peers");
    }

    private void CheckRestoredBuildings(JsonElement plan)
    {
        var homes = plan.GetProperty("homes");
        var wells = plan.GetProperty("wells");
        Require(Map.buildings.Count(h => h.indoors.Value is AnimalHouse) == homes.GetArrayLength() &&
            Map.buildings.Count(h => h.buildingType.Value == "Well") == wells.GetArrayLength(),
            $"restored building count on peer {id}");
        foreach (var home in homes.EnumerateArray())
        {
            int x = home[0].GetInt32(), y = home[1].GetInt32();
            var house = Map.buildings.Single(h => h.tileX.Value == x && h.tileY.Value == y);
            Require(house.indoors.Value is AnimalHouse room && room.animalsThatLiveHere.Count == home[2].GetInt32(),
                $"restored animal roster at {x},{y} on peer {id}");
        }
        foreach (var well in wells.EnumerateArray())
        {
            int x = well[0].GetInt32(), y = well[1].GetInt32(), days = well[2].GetInt32();
            var site = Map.buildings.Single(h => h.tileX.Value == x && h.tileY.Value == y);
            Require(site.buildingType.Value == "Well" && site.daysOfConstructionLeft.Value == days &&
                Map.CanRefillWateringCanOnTile(x, y) == (days == 0), $"restored well at {x},{y} on peer {id}");
        }
        Console.WriteLine($"CHECK peer {id} restored {homes.GetArrayLength()} animal houses and {wells.GetArrayLength()} wells");
    }

    public static void Four(int port, int days, bool resume, IPAddress server = null) =>
        RunRoster(port, days, resume, 4, server, false);

    public static void RunRoster(int port, int days, bool resume, int count, IPAddress server, bool testContention,
        int entryClock = 600, JsonElement? restored = null)
    {
        if (count is not (4 or 8)) throw new ArgumentOutOfRangeException(nameof(count));
        var players = Enumerable.Range(0, count).Select(_ => new Pair(server)).ToArray();
        try
        {
            PlayRoster(players, port, days, resume, server, testContention, entryClock, restored);
            if (testContention)
            {
                foreach (var player in players) player.client.Disconnect("roster complete");
                Require(SpinWait.SpinUntil(() => players.All(p => p.client.ConnectionStatus ==
                    NetConnectionStatus.Disconnected), 5000), "UDP disconnect did not flush");
            }
        }
        finally { foreach (var player in players) player.Dispose(); }
    }

    private static void PlayRoster(Pair[] players, int port, int days, bool resume, IPAddress server, bool testContention,
        int entryClock, JsonElement? restored)
    {
        int count = players.Length;
        long? joiningSince = testContention ? Environment.TickCount64 : null;
        string label = count == 8 ? "eight" : "four";
        string transport = server == null ? "loopback" : "LAN";
        void Introduce(int i)
        {
            var current = players[i];
            // After timeouts, a live server can reuse session entries in any
            // order. Each existing ID must arrive exactly once, with its own root.
            var expected = players.Take(i).Select(p => p.id).ToHashSet();
            Require(expected.Count == i, "duplicate existing role");
            foreach (var other in players.Take(i))
            {
                other.Peer(current.id);
                current.Peer(other.id, expected);
            }
            Require(expected.Count == 0, "missing peer introduction");
            var home = current.Home;
            if (!resume) Require(current.host.Value.stats.DaysPlayed == 1, "Use a fresh day-one test farm");
            var beds = home.furniture.OfType<StardewValley.Objects.BedFurniture>().Select(b => b.GetBedSpot()).ToHashSet();
            Require(beds.SetEquals(ExpectedCabin.Beds(count)), $"{count} distinct usable beds");
        }
        for (int i = 0; i < count; i++)
        {
            if (testContention && !resume && i == count - 1) RaceLastSlot(players, port, server);
            else
            {
                int role = resume ? count - i : i + 1;
                string map = restored?.GetProperty("roles")[role - 1].GetProperty("map").GetString();
                players[i].Join(port, role, map is "Farm" or "Cabin" ? null : map);
            }
            Introduce(i);
        }
        // The first introduction carries the saved time. Subsequent ones
        // may see a later tick if selecting and connecting takes a while.
        for (int i = 0; i < count; i++)
            players[i].CheckRosterDay(resume ? days + 1 : 1, count, i == 0 ? null : joiningSince,
                resume ? entryClock : 600, restored);
        if (testContention)
        {
            using var extra = new Pair(server);
            try { extra.Offer(port, 1); throw new InvalidDataException("full farm offered a role"); }
            catch (IOException ex) when (ex.Message == "Disconnected Farm is full") { }
            Console.WriteLine($"CHECK {count}/{count} active, extra connection denied");
            // Keep the roster full for at least one host status heartbeat.
            Thread.Sleep(1300);
            if (!resume)
            {
                players[^1].client.Disconnect("test reconnect");
                foreach (var observer in players.Take(count - 1))
                {
                    observer.Expect(19, count, _ => { });
                    Require(observer.peers.Remove(count), "missing departing actor");
                }
                players[^1].Dispose();
                players[^1] = new Pair(server);
                players[^1].Join(port, count);
                Introduce(count - 1);
                foreach (var p in players) p.CheckRosterDay(1, count, joiningSince);
                Console.WriteLine($"CHECK slot {count} released, reclaimed and visible to all players");
            }
        }
        if (resume)
        {
            Console.WriteLine($"PASS {transport} {label} players rejoined in reverse order on day {days + 1}");
            return;
        }
        for (int i = 0; i < players.Length; i++)
        {
            var current = players[i];
            current.EnterCabin();
            foreach (var p in players.Where(p => p != current)) p.PeerEdit(current.id);
            foreach (var p in players.Take(i)) current.PeerEdit(p.id);
        }
        int pace = int.Parse(Environment.GetEnvironmentVariable("ROSTER_PACE_SECONDS") ?? "0");
        Require(pace == 0 || (pace is >= 1 and <= 30 && testContention &&
            server != null && IPAddress.IsLoopback(server)), "invalid roster pacing");
        for (int night = 1; night <= days; night++)
        {
            if (pace > 0) Thread.Sleep(TimeSpan.FromSeconds(pace));
            for (int i = 0; i < players.Length; i++)
            {
                var current = players[i];
                // Local animations are disabled. Simulate the step back to bed
                // with a distinct, valid position each night.
                var spot = ExpectedCabin.Beds(count)[i];
                var bed = new Vector2(spot.X, spot.Y + (night % 2) * 0.25f);
                if (night == 1) Step(new Vector2(6, 8));
                Step(bed);

                void Step(Vector2 tile)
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
            Settle(players, null, false, day: night + 1);
            foreach (var p in players)
            {
                p.CheckRosterDay(night + 1, count);
                if (testContention)
                {
                    // The local wake animation runs only in the windowed driver.
                    // Each network actor must land beside its bed on every other client.
                    foreach (var root in p.peers.Values)
                    {
                        Require(root.Value.Position == ExpectedCabin.Wake(count, root.Value.UniqueMultiplayerID),
                            $"wake position of {root.Value.UniqueMultiplayerID} on {p.id}: {root.Value.Position}");
                    }
                }
            }
            Console.WriteLine($"MORNING {night + 1}");
        }
        Console.WriteLine($"PASS {transport} {label} occupied beds, {count * (count - 1)} peer roots and {days} synchronized morning{(days == 1 ? "" : "s")}");
    }

    private static void RaceLastSlot(Pair[] players, int port, IPAddress server)
    {
        // Both snapshots must offer the last ID. Send both claims before reading either result.
        int last = players.Length;
        var first = players[^1];
        var second = new Pair(server);
        try
        {
            first.Offer(port, last);
            second.Offer(port, last);
            first.SelectRole();
            second.SelectRole();
            bool a = Accepted(first), b = Accepted(second);
            Require(a != b, "expected exactly one winner for the last slot");
            if (b) players[^1] = second;
            Console.WriteLine($"CHECK two claims for slot {last}, one winner");
        }
        finally { (players[^1] == first ? second : first).Dispose(); }

        static bool Accepted(Pair p)
        {
            try { p.EnterFarm(); return true; }
            catch (IOException ex) when (ex.Message == "Disconnected Invalid or unavailable farmhand") { return false; }
        }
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

    private static void Settle(Pair[] players, Vector2? tile, bool payouts, int extraObjects = 0, int day = 2,
        bool sharedBin = false, bool morningSoil = false)
    {
        var stockReset = players.Where(p => StockRows(p).Count() > 0).ToHashSet();
        Vote(players, "sleep");
        foreach (var p in players)
        {
            if (tile.HasValue || sharedBin) p.ReceiveBin(0);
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
            p.ReceiveBag(morningSoil);
            if (payouts || stockReset.Contains(p)) p.Expect(13, -2, p.team.Read);
            foreach (var other in players.Where(other => other != p)) p.PeerEdit(other.id);
            for (int i = 0; i < 20; i++) { p.team.TickTree(); p.host.TickTree(); p.world.TickTree(); }
            Require(p.Actor.Stamina == 270 && p.host.Value.stats.DaysPlayed == day, "morning " + day);
            if (tile.HasValue)
                Require(p.team.Value.money.Value == 6 && ((HoeDirt)p.Map.terrainFeatures[tile.Value]).state.Value == 0,
                    "single shared credit and dry soil");
            else if (payouts && !sharedBin) Require(p.team.Value.money.Value == 0 && p.team.Value.individualMoney.Count() == 1 &&
                p.team.Value.individualMoney[p.id].Value == (p.id == 1 ? 4 : 12), "individual balance");
        }
    }

    public void Dispose() => client.Shutdown("done");
}
