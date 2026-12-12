using ValleyServer.Lan;
using static TestClients;

internal static class NpcProtocolTests
{
    private static byte[] Characters(string location)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        LobbyProtocol.WriteSceneNpcs(writer, location);
        return bytes.ToArray();
    }

    public static void Run()
    {
        Check(Characters("Farm").SequenceEqual(new byte[4]), "shopkeeper leaked outside store");
        var shop = Characters("SeedShop");
        Check(shop.SequenceEqual(Characters("SeedShop")), "unstable NPC identity");
        using var r = new BinaryReader(new MemoryStream(shop));
        Check(r.ReadInt32() == 1, "missing shop NPC");
        Check(new Guid(r.ReadBytes(16)) != Guid.Empty && r.ReadByte() == 0, "shopkeeper collection ID");
        Check(r.ReadByte() == 0 && r.ReadString() == "StardewValley.NPC", "shopkeeper type");
        Check(r.ReadByte() == 0 && r.ReadString() == "StardewValley.AnimatedSprite" &&
              r.ReadBoolean() && r.ReadString() == @"Characters\Pierre", "client sprite reference");
        Check(r.ReadInt32() == 16 && r.ReadInt32() == 32 && r.ReadSingle() == 4 * 64 &&
              r.ReadSingle() == 17 * 64 && !r.ReadBoolean() && r.ReadInt32() == 2, "shopkeeper at counter");
        Console.WriteLine("PASS single stable shopkeeper and counter position");
    }
}
