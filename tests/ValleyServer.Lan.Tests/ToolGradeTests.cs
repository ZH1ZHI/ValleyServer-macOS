using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class ToolGradeTests
{
    public static void Profiles()
    {
        static ItemHint? Read(byte[] body)
        {
            var reader = new NetReader(body);
            return LobbyProtocol.ReadHint(ref reader, default, out var item) && reader.End ? item : null;
        }
        foreach (string id in new[] { "tool", "watering-can" })
        for (int level = 0; level <= 4; level++)
        {
            var stack = new ItemStack(id, 1, Instance: new(Guid.NewGuid(), level, Charge: id == "tool" ? null : 4));
            using var data = new MemoryStream();
            LobbyProtocol.WriteItem(new BinaryWriter(data), stack, default);
            byte[] body = data.ToArray();
            Check(Read(body) == ItemHint.From(stack), "grade " + level);
            var reader = new NetReader(body);
            reader.Version(); reader.String(80); reader.Int32(); reader.Int32();
            reader.Boolean(); reader.String(64); reader.Int32(); reader.Boolean(); reader.Boolean();
            reader.String(32); reader.Int32(); reader.Int32(); reader.Boolean(); reader.Int32();
            reader.Take(13);
            int index = body.Length - reader.Left;
            Check(reader.Int32() == level, "unexpected tool level");
            body[index] = (byte)((level + 1) % 5);
            Check(Read(body) == null, "conflicting tool ID and grade");
            body[index] = (byte)level;
            for (int i = 0; i < body.Length; i++)
                Check(Read(body[..i]) == null, "partial tool");
        }
        Console.WriteLine("PASS five tool tiers, can charges, mismatched levels and partial item bodies");
    }
}
