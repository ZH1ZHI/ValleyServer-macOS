namespace ValleyServer.Lan;

// One clock per connection AND per root. A missing packet on one root must never
// cause another farmer, map or world state to use that root's version.
internal sealed class ReplicaClock
{
    public uint Sent { get; private set; }
    public uint? Received { get; private set; }
    private uint baseline;

    public bool Accept(uint remote, uint acknowledged)
    {
        if (acknowledged < baseline || acknowledged > Sent || remote <= Received) return false;
        Received = remote;
        return true;
    }

    // ReliableOrdered preserves the enqueue order. Never publish a reference to an
    // entry whose creation packet failed to enter the transport.
    public bool Send(Func<uint, bool> enqueue)
    {
        if (Sent == uint.MaxValue || !enqueue(Sent + 1)) return false;
        Sent++;
        return true;
    }

    // A replacement root starts its own client counter. Keep host ticks
    // monotonic so a delayed edit from the previous root cannot address a
    // different object with the same empty dictionary creation version.
    public bool Replace(Func<uint, bool> enqueue)
    {
        if (!Send(enqueue)) return false;
        baseline = Sent;
        Received = null;
        return true;
    }
}

internal readonly record struct ReplicaEntry<T>(NetVersion Creation, long Revision, T State, uint LastSent);

internal sealed class ReplicaMap<TKey, T> where TKey : notnull
{
    private readonly Dictionary<TKey, ReplicaEntry<T>> entries = new();

    public IEnumerable<KeyValuePair<TKey, ReplicaEntry<T>>> Entries => entries;
    public void Reset() => entries.Clear();
    public bool TryGet(TKey key, out ReplicaEntry<T> entry) => entries.TryGetValue(key, out entry);

    public void Remember(TKey key, NetVersion version, long revision, T state, uint lastSent = 0) =>
        entries[key] = new(version, revision, state, lastSent);

    public bool Forget(TKey key, NetVersion expected) =>
        entries.TryGetValue(key, out var entry) && entry.Creation == expected && entries.Remove(key);

    public bool Publish(ReplicaClock clock, TKey key, long revision, T state,
        Func<NetEdit, uint, NetVersion, bool> enqueue)
    {
        bool found = entries.TryGetValue(key, out var prior);
        if (found && prior.Revision >= revision) return true;
        return clock.Send(tick =>
        {
            var creation = found ? prior.Creation : new NetVersion(tick, 0);
            if (!enqueue(found ? NetEdit.Update : NetEdit.Add, tick, creation)) return false;
            Remember(key, creation, revision, state, tick);
            return true;
        });
    }
}
