using K4os.Compression.LZ4;
using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    public const string Version = "1.6.15";
    public const string Application = "StardewValley";
    public const string ServerName = "ValleyServer";
    public const byte PlayerIntroduction = 2;
    private const byte AvailableFarmhands = 9;

    internal const int MaxPacket = 128 * 1024;
    private const byte Compressed = 127;

    internal static ReadOnlySpan<byte> Unpack(ReadOnlySpan<byte> packet)
    {
        if (packet.Length is < 13 or > MaxPacket) return [];
        if (packet[0] == Compressed)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(packet[5..]);
            if (BinaryPrimitives.ReadInt32LittleEndian(packet[1..]) != packet.Length - 9 ||
                size is < 32 or > MaxPacket) return [];
            var buffer = new byte[size];
            if (LZ4Codec.Decode(packet[9..], buffer) != size) return [];
            packet = buffer;
        }

        return packet;
    }

    public static byte[] Encode(LobbySnapshot lobby) => Frame(AvailableFarmhands, w =>
    {
        w.Write(lobby.Calendar.Year);
        w.Write(lobby.Calendar.Season);
        w.Write(lobby.Calendar.Day);
        w.Write(checked((byte)lobby.Players.Length));
        foreach (var player in lobby.Players) WritePreview(w, player);
    });

    internal static byte[] Frame(byte type, Action<BinaryWriter> payload, long source = 0)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(type);
        w.Write(source);
        w.Block(payload);
        return stream.ToArray();
    }

    public static bool IsSelection(ReadOnlySpan<byte> packet) =>
        NetReader.Frame(packet, PlayerIntroduction, null, out _).Left > 0;

    private static void WritePreview(BinaryWriter w, FarmhandPreview p, long? hostDay = null, OnlinePlayer? actor = null, PublicLoadout? look = null,
        NetVersion revision = default, bool centerIntroduced = false, RestorationState? hostProgress = null)
    {
        var xml = new XElement("Farmer", new XElement("name", p.Name), new XElement("UniqueMultiplayerID", p.Id),
            new XElement("farmName", ServerName), new XElement("homeLocation", p.Home));
        if (actor == null && !hostDay.HasValue && (p.Health != 100 || p.MaxHealth != 100))
            xml.Add(new XElement("health", p.Health), new XElement("maxHealth", p.MaxHealth));
        if (hostDay.HasValue)
            xml.Add(new XElement("stats", new XElement("Values", new XElement("item",
                new XElement("key", new XElement("string", "daysPlayed")),
                new XElement("value", new XElement("unsignedInt", hostDay.Value))))));
        var bytes = Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting));
        revision.Write(w);
        w.Write(bytes.Length);
        w.Write(bytes);
        WriteFarmerFields(w, p, actor, look, centerIntroduced, hostProgress);
    }

    // 1.6.15 full fields are positional. An empty reference has a zero version and an empty type name.
    internal static void WriteFarmerFields(BinaryWriter w, FarmhandPreview p, OnlinePlayer? actor = null, PublicLoadout? look = null,
        bool centerIntroduced = false, RestorationState? hostProgress = null)
    {
        Reference(w, "StardewValley.FarmerSprite");
        w.Write(false); w.Write(16); w.Write(32);
        WritePosition(w, actor);
        w.Write(p.Facing);
        w.Write(0); w.Write(0f);
        Text(w, p.Name);
        w.Write(1f);
        Text(w, actor?.LocationId ?? ""); w.Write(actor?.LocationId == "Cabin"); // location
        w.Write(false); w.Write(false);
        w.Write(-1); w.Write(0); w.Write(false);
        Zeros(w, 9); // facing farmer
        w.Write(true);
        Zeros(w, 4 + 4); // character flags and mod data count
        w.Write(p.Id);
        Text(w, ""); Text(w, ""); Text(w, "");
        w.Write(false);
        Reference(w, "StardewValley.FarmerRenderer");
        Text(w, @"Characters\Farmer\farmer_base");
        w.Write(0); w.Write(0xff34447au); w.Write(0);
        Text(w, "2"); Text(w, "1000"); w.Write(false);
        w.Write((short)0); w.Write(false);
        Text(w, "1000"); Text(w, "0");
        w.Write(0); w.Write(0); Text(w, "2");
        w.Write(-1); w.Write(-1);
        w.Write(0xff325ac1u); w.Write(0xffb7552eu); w.Write(0xff34447au);
        Inventory(w);
        w.Write(0);
        WriteItem(w, look?.Hand, default);
        Zeros(w, 2 + 3 * 4); // cursor, tool events
        foreach (EquipmentSlot slot in Enum.GetValues<EquipmentSlot>()) WriteItem(w, look?.Worn(slot), default);
        Zeros(w, 3 + 3 * 4); // state flags, bobber, cave, house
        w.Write(-1); w.Write(false);
        // Route access is queried on the host by the original ticket machines.
        // Only the public, committed rewards belong on the synthetic farmer.
        List<string> mail = p.Id == HostId && hostProgress != null ? SharedTravelMail(hostProgress) : [];
        w.Write(mail.Count);
        foreach (string key in mail) Text(w, key);
        w.Write(0); // unreceived mail
        StringList(w);
        w.Write(0); // trigger actions
        // The first mine cutscene expects a scripted host. Only the independent
        // LAN farmhand projection skips it. No event is written to a save.
        w.Write(p.Id > 0 || centerIntroduced ? 1 : 0);
        if (p.Id > 0) Text(w, "100162");
        else if (centerIntroduced) Text(w, CenterIntro.Event);
        Zeros(w, 2 * 4 + 2 + 10); // visited locations, secret notes, mount and dance partner
        w.Write(false); w.Write(false); w.Write(true);
        Text(w, p.Home); Text(w, ServerName);
        Zeros(w, 2 + 8 + 4 + 4 + 2 * 4); // favorite, horse, play time, score, friendships and events
        ObjectList(w, "StardewValley.Quests.Quest");
        w.Write(0); // professions
        EmptyList(w, "Microsoft.Xna.Framework.Point", "Netcode.NetPoint", 8);
        w.Write(6); Zeros(w, 6 * 4); // experience
        Zeros(w, 6 * 4); // recipe, dialogue and achievement sets
        StringList(w); StringList(w);
        Zeros(w, 6 * 4); // skill levels
        w.Write(270); w.Write(270f); w.Write(12);
        Zeros(w, 4 + 2 + 4 + 1 + 8 + 2); // upgrades, exhaustion, mine and quest state
        w.Write(-1); Zeros(w, 4);
        Inventory(w); // shipping bin
        Zeros(w, 1 + 7 * 4); // viewing location, halt event and collections
        w.Write(-1); Zeros(w, 2);
        ObjectList(w, "StardewValley.Item");
        Zeros(w, 4 + 2 + 8 + 1 + 4 + 1 + 2 + 2); // calls, sleep, revive, arcade and sitting
        w.Write(-1f); w.Write(-1f);
        Zeros(w, 4 + 2); // gems and event state
        StringList(w); Zeros(w, 72); // empty buffs and modifiers
        ObjectList(w, "StardewValley.Objects.Trinkets.Trinket");
        ObjectList(w, "StardewValley.Companions.Companion");
        w.Write(false);
        w.Write(p.Resume?.Day ?? -1);
        if (p.Resume is { } resume)
        {
            Text(w, resume.Location);
            w.Write((float)(resume.Tile.X * 64));
            w.Write((float)(resume.Tile.Y * 64));
        }
        else Zeros(w, 1 + 8);
        Zeros(w, 1 + 16 + 3 * 4 + 1 + 2 * 2); // food, tool and festival state
    }

    private static void Zeros(BinaryWriter w, int count) => w.Write(new byte[count]);
    private static void Text(BinaryWriter w, string value) { w.Write(true); w.Write(value); }
    private static void Reference(BinaryWriter w, string type) { w.Write((byte)0); w.Write(type); }
    private static void Inventory(BinaryWriter w)
    {
        Reference(w, "StardewValley.Inventories.Inventory");
        ObjectList(w, "StardewValley.Item");
    }
    private static void StringList(BinaryWriter w) => EmptyList(w, "System.String", "Netcode.NetString", 1);
    private static void ObjectList(BinaryWriter w, string type) => EmptyList(w, type, "Netcode.NetRef`1", 2);
    private static void EmptyList(BinaryWriter w, string type, string field, int elementSize)
    {
        const int capacity = 10;
        w.Write(0);
        Reference(w, "Netcode.NetArray`2");
        w.Write(type); w.Write(field);
        if (field == "Netcode.NetRef`1") w.Write(type);
        w.Write(capacity);
        Zeros(w, capacity * elementSize);
    }
}
