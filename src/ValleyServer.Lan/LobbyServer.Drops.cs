using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // One optimistic discard has two independent roots. Reliable ordering does
    // not guarantee which root is serialized first in the same update.
    private sealed record DropPair(long Version, long Epoch, ItemHint Item, long Started, int? Slot = null,
        DropDelta? Spawn = null);

    private async Task<bool> StageDiscardAsync(PeerSession session, ItemHint item,
        int? slot = null, DropDelta? spawn = null)
    {
        if (session.Actor is not { LocationId: "Farm" or "Cabin" } actor || session.Private == null || session.Chest != null)
            return false;
        var bag = session.Private.Backpack;
        var pair = session.Discard ?? new(bag.Version, actor.MovementEpoch, item, Environment.TickCount64);
        if (Expired(pair, actor) || pair.Version != bag.Version || pair.Item != item ||
            slot.HasValue && pair.Slot.HasValue || spawn != null && pair.Spawn != null)
        {
            session.Discard = null;
            return false;
        }
        pair = pair with { Slot = slot ?? pair.Slot, Spawn = spawn ?? pair.Spawn };
        if (pair.Spawn == null || !pair.Slot.HasValue)
        {
            session.Discard = pair;
            return true;
        }
        session.Discard = null;
        var request = new DropItems(session.Id, pair.Slot.Value, item.Quantity, pair.Version);
        return (await engine.ExecuteAsync(request)).Kind == ResultKind.Applied;
    }

    private static bool Expired(DropPair pair, OnlinePlayer actor) =>
        Environment.TickCount64 - pair.Started > 350 || pair.Epoch != actor.MovementEpoch;

    private async Task<bool> ApplyDropAsync(NetConnection connection, PeerSession session, OnlinePlayer actor, DropDelta change)
    {
        var farm = session.Farm;
        if (!farm.Clock.Accept(change.Clock.Client, change.Clock.Host)) return true;
        bool known = farm.Drops.TryGet(change.Key, out var seen);
        if (change.Item != null)
        {
            if (known) return true;
            // Remove this prediction while its parent is still current, even
            // when the inventory half never arrives or the owner changes maps.
            if (!farm.Clock.Send(tick => Send(connection, LobbyProtocol.DropUpdate(change.Key, null,
                change.Creation, new(tick, farm.Clock.Received ?? 0), farm.Scene(actor.LocationId))))) return false;
            if (!await StageDiscardAsync(session, change.Item, spawn: change)) session.CorrectPlayer = true;
            return true;
        }

        if (!known || seen.Creation != change.Creation || seen.State.LocationId != actor.LocationId ||
            session.Private == null) return true;
        session.CorrectPlayer = true;
        farm.Drops.Forget(change.Key, seen.Creation);
        if (session.Chest != null || session.Drag != null || session.Discard != null ||
            !await engine.PickUpStackAsync(session.Id, seen.State.Id, seen.Revision,
                LobbyProtocol.SlotCount(session.Private.Backpack)))
        {
            // The client already removed this key. Restore only the current
            // authoritative drop, with a new version, on a denied pickup.
            var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
            if (maps == null) return false;
            SyncDrop(connection, farm, seen.State.Id, maps.Drops.FirstOrDefault(d => d.Id == seen.State.Id));
        }
        return true;
    }

    private async Task CollectNearbyAsync(PeerSession session, OnlinePlayer previous, OnlinePlayer actor)
    {
        if (!CanExchange(session) || previous.Position == actor.Position) return;
        bool mine = MineSite.At(actor.LocationId) != null;
        if (!mine && actor.LocationId is not ("Farm" or "Cabin")) return;
        static bool Near(Position a, Position b) =>
            Math.Abs(a.X - b.X) <= 0.75 && Math.Abs(a.Y - b.Y) <= 0.75;

        int visible = LobbyProtocol.SlotCount(session.Private!.Backpack);
        var drops = mine ? session.MineDrops : session.Farm.Drops;
        foreach (var (_, entry) in drops.Entries)
        {
            var drop = entry.State;
            if (drop.LocationId != actor.LocationId || !Near(actor.Position, drop.Position) ||
                drop.Claim != null && drop.Claim.PlayerId != actor.PlayerId ||
                !mine && drop.DroppedByPlayerId == actor.PlayerId && Near(previous.Position, drop.Position)) continue;
            if (mine) await CollectMineDropAsync(session, entry);
            else await engine.PickUpStackAsync(session.Id, drop.Id, entry.Revision, visible);
        }
    }

    private void SyncDrop(NetConnection connection, FarmSync farm, string id, WorldDropState? current)
    {
        var old = farm.Drops.Entries.FirstOrDefault(e => e.Value.State.Id == id);
        if (old.Key != Guid.Empty)
        {
            if (current != null && old.Value.Revision >= current.Version) return;
            if (!farm.Clock.Send(tick => Send(connection, LobbyProtocol.DropUpdate(old.Key, null, old.Value.Creation,
                    new(tick, farm.Clock.Received ?? 0), farm.Scene(old.Value.State.LocationId))))) return;
            farm.Drops.Forget(old.Key, old.Value.Creation);
        }
        if (current == null || !LobbyProtocol.VisibleDrop(current)) return;
        var key = Guid.ParseExact(id, "N");
        farm.Drops.Publish(farm.Clock, key, current.Version, current,
            (_, tick, version) => Send(connection, LobbyProtocol.DropUpdate(key, current, version,
                new(tick, farm.Clock.Received ?? 0), farm.Scene(current.LocationId))));
    }
}
