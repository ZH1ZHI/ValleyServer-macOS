using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private static void ResetMineDrops(PeerSession session, EntryMapSnapshot maps)
    {
        session.MineDrops.Reset();
        if (MineSite.At(maps.ResumeLocationId) == null) return;
        foreach (var drop in maps.Drops)
            if (drop.LocationId == maps.ResumeLocationId && LobbyProtocol.VisibleMineDrop(drop))
                session.MineDrops.Remember(Guid.ParseExact(drop.Id, "N"), default, drop.Version, drop);
    }

    private async Task<bool> ApplyMineDropAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        DropDelta change)
    {
        var clock = session.MineClock;
        if (change.Clock.Client == 0 || !clock.Accept(change.Clock.Client, change.Clock.Host)) return true;
        bool known = session.MineDrops.TryGet(change.Key, out var seen);
        if (change.Item != null)
        {
            // Clients cannot create mine rewards. Undo a local prediction only.
            if (known) return true;
            session.CorrectPlayer = true;
            return clock.Send(tick => Send(connection, LobbyProtocol.MineDropUpdate(actor.LocationId,
                change.Key, null, change.Creation, new(tick, clock.Received ?? 0))));
        }
        // Expiring damage digits use this same dictionary. Their removal must
        // not trigger an inventory refresh or cancel an unrelated drag.
        if (!known || change.Creation != seen.Creation || seen.State.LocationId != actor.LocationId) return true;
        session.CorrectPlayer = true;
        session.MineDrops.Forget(change.Key, seen.Creation);
        if (CanExchange(session) && await CollectMineDropAsync(session, seen)) return true;

        // A denied prediction has already removed the key on this one peer.
        // Reconcile a fresh snapshot so a concurrent winner never resurrects it.
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        return maps != null && SyncMineDrops(connection, session, maps);
    }

    private async Task<bool> CollectMineDropAsync(PeerSession session, ReplicaEntry<WorldDropState> seen)
    {
        if (!await engine.PickUpStackAsync(session.Id, seen.State.Id, seen.Revision,
                LobbyProtocol.SlotCount(session.Private!.Backpack))) return false;
        checkpoints?.Request("mine pickup");
        return true;
    }

    private bool SyncMineDrops(NetConnection connection, PeerSession session, EntryMapSnapshot maps)
    {
        var location = maps.ResumeLocationId;
        if (MineSite.At(location) == null) return true;
        var clock = session.MineClock;
        var desired = maps.Drops.Where(d => d.LocationId == location && LobbyProtocol.VisibleMineDrop(d))
            .ToDictionary(d => Guid.ParseExact(d.Id, "N"));
        foreach (var (key, prior) in session.MineDrops.Entries.ToArray())
        {
            if (desired.TryGetValue(key, out var current) && current.Version <= prior.Revision) continue;
            if (!clock.Send(tick => Send(connection, LobbyProtocol.MineDropUpdate(location, key, null,
                prior.Creation, new(tick, clock.Received ?? 0))))) return false;
            session.MineDrops.Forget(key, prior.Creation);
        }
        foreach (var (key, drop) in desired)
            if (!session.MineDrops.Publish(clock, key, drop.Version, drop,
                (_, tick, version) => Send(connection, LobbyProtocol.MineDropUpdate(location, key, drop, version,
                    new(tick, clock.Received ?? 0))))) return false;
        return true;
    }
}
