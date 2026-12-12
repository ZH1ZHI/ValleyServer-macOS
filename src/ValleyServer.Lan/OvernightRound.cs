using System.Buffers.Binary;
using System.Security.Cryptography;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// One round starts only after the engine commits its overnight snapshot.
// A barrier advances at most once, after every remaining connection reaches it.
internal sealed class OvernightRound
{
    private static readonly string[] Barriers =
    [
        "start", "date", "sleep", "dishOfTheDay", "handleMiniShippingBins", "player.dayupdate",
        "player.divorce", "player.finishDivorce", "updateFarmLayout", "player.wallets", "clearShipping",
        "sendFarmhands", "saveFarmhands", "specialOrders", "processOrders", "questOfTheDay",
        "updateWeather", "buildingUpgrades", "removeItemsFromWorld", "mail", "checkcompletion"
    ];

    private int index;
    private readonly HashSet<Guid> members;
    private readonly HashSet<Guid> reached = [];
    public Calendar Date { get; }
    public int Seed { get; }
    public bool CenterIntroduced { get; init; }
    public RestorationState Restoration { get; init; } = new();
    public long LastProgress { get; private set; } = Environment.TickCount64;
    public int Count => members.Count;
    public int Reached => reached.Count;
    public int Lock { get; private set; }
    public string? Barrier => index < Barriers.Length ? Barriers[index] : null;
    public string? Vote => (index - Barriers.Length) switch { 0 => "ready_for_save", 1 => "wakeup", _ => null };
    public bool Complete => index == Barriers.Length + 2;
    public bool All => members.Count != 0 && reached.Count == members.Count;
    public IEnumerable<Guid> Missing => members.Except(reached);
    public bool Includes(Guid session) => members.Contains(session);

    public OvernightRound(Guid world, Calendar date, IEnumerable<Guid> sessions)
    {
        Date = date;
        members = sessions.ToHashSet();
        Span<byte> value = stackalloc byte[24];
        world.TryWriteBytes(value);
        BinaryPrimitives.WriteInt64LittleEndian(value[16..], date.DayId);
        Seed = BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(value));
    }

    public bool Arrive(Guid session, string key, ReadyInput? vote = null)
    {
        if (!Includes(session) || Complete) return false;
        if (vote == null)
        {
            if (key != Barrier) return false;
        }
        else if (key != Vote || vote.Name != key || (Lock == 0
            ? vote.Action != ReadyOperation.Ready
            : vote.Action != ReadyOperation.AcceptLock || vote.LockId != Lock)) return false;
        if (!reached.Add(session)) return false;
        LastProgress = Environment.TickCount64;
        return true;
    }

    public void Remove(Guid session)
    {
        members.Remove(session);
        reached.Remove(session);
    }

    public void RequestLock(int id)
    {
        if (!All || Vote == null || Lock != 0 || id <= 0) throw new InvalidOperationException();
        Lock = id;
        reached.Clear();
        LastProgress = Environment.TickCount64;
    }

    public void Advance()
    {
        if (!All || Vote != null && Lock == 0 || Complete) throw new InvalidOperationException();
        index++;
        Lock = 0;
        reached.Clear();
        LastProgress = Environment.TickCount64;
    }
}
