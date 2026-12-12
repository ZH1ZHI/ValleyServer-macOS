namespace ValleyServer.Lan;

internal enum ReadyOperation : byte
{
    Ready = 0, Cancel = 1, Lock = 2, Release = 3, AcceptLock = 4, RejectLock = 5, UpdateAmounts = 6, Finish = 8
}

internal sealed record ReadyInput(string Name, ReadyOperation Action, int LockId = 0)
{
    public static ReadyInput? Read(ReadOnlySpan<byte> packet, long player)
    {
        var r = NetReader.Frame(packet, 31, player, out _);
        string name = r.String(32);
        var action = (ReadyOperation)r.Byte();
        if (name is not ("sleep" or "ready_for_save" or "wakeup")) return null;
        if (action is ReadyOperation.AcceptLock or ReadyOperation.RejectLock)
        {
            int id = r.Int32();
            return r.End && id > 0 ? new(name, action, id) : null;
        }
        return r.End && action is ReadyOperation.Ready or ReadyOperation.Cancel ? new(name, action) : null;
    }
}

internal static partial class LobbyProtocol
{
    // The terminal lock is a two-phase vote. The host decides membership and the identifier.
    internal static byte[] ReadyAmounts(string name, int ready, int required) => Frame(31, w =>
    {
        w.Write(name); w.Write((byte)ReadyOperation.UpdateAmounts);
        w.Write(ready); w.Write(required);
    }, HostId);

    internal static byte[] ReadyLock(string name, int id, bool release = false) => Frame(31, w =>
    {
        w.Write(name); w.Write((byte)(release ? ReadyOperation.Release : ReadyOperation.Lock));
        w.Write(id);
    }, HostId);

    internal static byte[] ReadyFinish(string name) => Frame(31, w =>
    {
        w.Write(name); w.Write((byte)ReadyOperation.Finish);
    }, HostId);

    // The engine has already selected the recovery location. A client can't
    // choose its own destination or force the team to sleep by sending a passout.
    internal static byte[] Passout(ValleyServer.Standalone.OnlinePlayer recovered) => Frame(29, w =>
    {
        w.Write(recovered.LocationId);
        w.Write(checked((int)recovered.Position.X));
        w.Write(checked((int)recovered.Position.Y));
        w.Write(true);
    }, HostId);

    internal static byte[] StartNewDay() => Frame(30, _ => { }, HostId);

    internal static string? ReadBarrier(ReadOnlySpan<byte> packet, long player)
    {
        var r = NetReader.Frame(packet, 14, player, out _);
        if (r.Byte() != 1) return null;
        string key = r.String(32);
        return r.End && key.Length != 0 ? key : null;
    }

    internal static byte[] Barrier(string key, long player = HostId) => Frame(14, w =>
    {
        w.Write((byte)1); w.Write(key);
    }, player);

    private static byte[] DayVariable(string name, string type, Action<BinaryWriter> write) => Frame(14, w =>
    {
        w.Write((byte)0); w.Write(name);
        Reference(w, type);
        write(w);
    }, HostId);

    internal static byte[] DaySeed(int seed) => DayVariable("seed", "Netcode.NetInt", w => w.Write(seed));
    internal static byte[] DayFinished() => DayVariable("finished", "Netcode.NetBool", w => w.Write(true));
    internal static byte[] DaySaved() => DayVariable("saved", "Netcode.NetBool", w => w.Write(true));

    internal static byte[] NoFarmEvent() => DayVariable("farmEvent", "Netcode.NetRef`1", w =>
    {
        w.Write("StardewValley.Events.FarmEvent");
        w.Write(1);
        w.Write((byte)0);
        w.Write("");
    });

    // Empty, typed values required even on a day without weddings or extra shipping.
    internal static byte[] NoWeddings() => DayVariable("weddingsToday", "Netcode.NetRef`1", w =>
    {
        w.Write("Netcode.NetLongList");
        w.Write(1);
        Reference(w, "Netcode.NetLongList");
        EmptyList(w, "System.Int64", "Netcode.NetLong", 8);
    });

    internal static byte[] NoAdditionalShipments() => DayVariable("additional_shipped_items", "Netcode.NetRef`1", w =>
    {
        void ListType()
        {
            w.Write("Netcode.NetList`2"); w.Write("StardewValley.Item");
            w.Write("Netcode.NetRef`1"); w.Write("StardewValley.Item");
        }
        void DictionaryType()
        {
            w.Write("StardewValley.Network.NetLongDictionary`2");
            ListType();
            w.Write("Netcode.NetRef`1");
            ListType();
        }
        DictionaryType();
        w.Write(1); w.Write((byte)0);
        DictionaryType();
        w.Write(0);
    });
}
