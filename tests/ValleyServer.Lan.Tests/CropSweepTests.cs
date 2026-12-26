using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class CropSweepTests
{
    private static byte[] Sweep(Guid[] ids, uint created = 1, bool remove = false, string item = "cc-250",
        string location = "Farm") => LobbyProtocol.Frame(6, w =>
    {
        var v = new NetVersion(0, 1);
        w.Write(false); w.Write(location);
        w.Root(v, root =>
        {
            root.Fields(ClientMap.Supported[location].FieldCount, 19, 21);
            root.Edit(NetEdit.Update, default, p =>
            {
                p.Write(location == "Farm" ? 60f : 10f);
                p.Write(18f);
            }, value =>
            {
                value.Write(false);
                value.Block(fields =>
                {
                    fields.Fields(NetSchema.HoeDirt, 1);
                    fields.Write(true);
                    fields.Block(c => LobbyProtocol.WriteCrop(c, null, v));
                });
            });
            root.Write7BitEncodedInt(ids.Length);
            foreach (var key in ids)
            {
                root.Write(remove);
                root.Write(key.ToByteArray());
                new NetVersion(0, created).Write(root);
                LobbyProtocol.WriteDrop(root, new(key.ToString("N"), location, new(60, 18), new(item, 1), 1));
            }
            root.Write7BitEncodedInt(0);
        });
    }, 1);

    public static void Decode()
    {
        var id = Guid.NewGuid();
        var data = Sweep([id]);
        Check(LocationDelta.ReadBatch(data, 1) is [{ Action: FarmAction.Harvest, HarvestEffects: [{ Key: var key }] }]
            && key == id, "scythe predictions");
        Check(LocationDelta.ReadBatch(Sweep([id, Guid.NewGuid()], location: "Greenhouse"), 1, "Greenhouse")
            is [{ HarvestEffects.Length: 2 }], "indoor scythe predictions");
        foreach (var bad in new[] { Sweep([]), Sweep([Guid.Empty]), Sweep([id, id]), Sweep([id], created: 2),
            Sweep([id], created: 0), Sweep([id], remove: true), Sweep([id], item: "wood"),
            Sweep(Enumerable.Range(1, 9).Select(_ => Guid.NewGuid()).ToArray()) })
            Check(LocationDelta.ReadBatch(bad, 1) == null, "invalid crop effects");
        for (int i = 0; i < data.Length; i++)
            Check(LocationDelta.ReadBatch(data.AsSpan(0, i), 1) == null, "partial harvest");
        Console.WriteLine("PASS bounded crop effects, predicted keys, versions and unsupported drop rejection");
    }
}
