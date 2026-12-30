using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task<bool> ApplyRanchPickupAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        RanchItemDelta input)
    {
        var farm = session.Farm;
        var target = input.Target;
        if (!farm.Houses.TryGet(target.Home, out var home) || home.Creation != target.Creation ||
            !farm.Clock.Accept(target.Clock.Client, target.Clock.Host)) return true;
        session.CorrectPlayer = true;
        var key = (target.Home, input.Tile);
        if (!farm.RoomItems.TryGet(key, out var seen) || input.Creation != seen.Creation) return true;

        // The sender already removed this projection. A rejected pickup must
        // restore only what is still there, including a non-recoverable feed.
        farm.RoomItems.Forget(key, seen.Creation);
        if (home.State.RoomId == actor.LocationId && target.Clock.Host >= seen.LastSent &&
            !seen.State.IsMachine && seen.State.Item != RanchItem.Hay && farm.Herd.TryGet(seen.State.Animal, out var animal) &&
            animal.State.HomeId == target.Home && Ranch.GroundTile(animal.State) == input.Tile &&
            animal.State.Produce?.Item == seen.State.Item && CanExchange(session) && session.Sale == null &&
            session.Private is { Backpack: var bag } &&
            (await engine.GatherProduceAsync(session.Id, actor.MovementEpoch, animal.State.Id, animal.Revision,
                bag.Version, LobbyProtocol.SlotCount(bag), AnimalCollection.Ground)).Kind == ResultKind.Applied)
        {
            checkpoints?.Request("ground produce");
            return true;
        }
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        return maps != null && SyncRanches(source, session, maps);
    }

    private async Task<bool> ApplyIncubatorAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        RanchItemDelta input)
    {
        var farm = session.Farm;
        var target = input.Target;
        if (!farm.Houses.TryGet(target.Home, out var home) || home.Creation != target.Creation ||
            !farm.Clock.Accept(target.Clock.Client, target.Clock.Host)) return true;
        session.CorrectPlayer = true;
        var key = (target.Home, input.Tile);
        if (!farm.RoomItems.TryGet(key, out var seen) || !seen.State.IsMachine ||
            input.Creation != seen.Creation) return true;
        if (home.State.RoomId == actor.LocationId && target.Clock.Host >= seen.LastSent && seen.State.Egg == null &&
            input.Egg is { } egg && CanExchange(session) && session.Sale == null &&
            await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is { Backpack: var bag } &&
            FindInputSlot(bag, egg.Id, egg.Quality) is int slot && slot >= 0 && ItemHint.From(bag.Slots[slot]) == egg &&
            (await engine.ExecuteAsync(new HatchAnimal(session.Id, target.Home, home.Revision, actor.MovementEpoch,
                slot, bag.Version))).Kind == ResultKind.Applied)
        {
            checkpoints?.Request("coop egg");
            return true;
        }
        // The sender has already animated a drop. Restore only the affected device.
        if (!farm.Clock.Send(tick => Send(source, LobbyProtocol.RanchItemEdit(
                target with { Clock = new(tick, target.Clock.Client) }, input.Tile, seen.Creation, null)))) return false;
        farm.RoomItems.Forget(key, seen.Creation);
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        return maps != null && SyncRanches(source, session, maps);
    }

    private async Task<bool> ApplyTroughAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        RanchItemDelta input)
    {
        var farm = session.Farm;
        var target = input.Target;
        if (!farm.Houses.TryGet(target.Home, out var home) || home.Creation != target.Creation ||
            !farm.Clock.Accept(target.Clock.Client, target.Clock.Host)) return true;

        // The game adds a hay object locally before sending the inventory
        // delta. Only the engine consumes hay, whichever packet arrives first.
        var key = (target.Home, input.Tile);
        int index = (int)(input.Tile.X - Ranch.TroughPosition(home.State.Kind, 0).X);
        session.CorrectPlayer = true;
        if (actor.LocationId == home.State.RoomId && index >= 0 && index < home.State.Capacity &&
            !farm.RoomItems.TryGet(key, out _) && CanExchange(session) && session.Sale == null &&
            await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is { Backpack: var bag })
        {
            int sourceSlot = FindInputSlot(bag, "cc-178");
            // Any empty trough in this room is usable, even when some stalls
            // are vacant. Resolve the animal from the client's known roster.
            var candidate = farm.Herd.Entries.Select(kv => kv.Value)
                .Where(e => e.State.HomeId == target.Home && !e.State.Fed && e.LastSent <= target.Clock.Host)
                .OrderBy(e => e.State.Stall != index).ThenBy(e => e.State.Stall).FirstOrDefault();
            if (sourceSlot >= 0 && candidate.State is { } animal &&
                (await engine.ExecuteAsync(new FeedAnimal(session.Id, animal.Id, candidate.Revision,
                    actor.MovementEpoch, sourceSlot, bag.Version) { TroughSlot = index })).Kind == ResultKind.Applied)
            {
                farm.RoomItems.Remember(key, input.Creation, 1, new(target.Home, animal.Id, input.Tile, RanchItem.Hay));
                checkpoints?.Request("trough");
                return true;
            }
        }

        // Leave existing portions intact on a race. The client can have
        // predicted a different dictionary version at exactly that tile.
        if (!farm.Clock.Send(tick => Send(source, LobbyProtocol.RanchItemEdit(
                target with { Clock = new(tick, target.Clock.Client) }, input.Tile, input.Creation, null)))) return false;
        if (!farm.RoomItems.TryGet(key, out var previous)) return true;
        farm.RoomItems.Forget(key, previous.Creation);
        return PublishRanchItem(source, farm, previous.State, session.Date);
    }

    private bool PublishRanchItem(NetConnection target, FarmSync farm, RanchItem item, Calendar date)
    {
        if (!farm.Houses.TryGet(item.Home, out var house)) return false;
        // Field 33 is an absolute value on introduction and a signed delta on updates.
        long revision = item.Revision(date);
        int? delta = farm.RoomItems.TryGet(item.Key, out var old) ? checked((int)(old.Revision - revision)) : null;
        return farm.RoomItems.Publish(farm.Clock, item.Key, revision, item, (_, tick, creation) =>
            Send(target, LobbyProtocol.RanchItemEdit(new(new(tick, farm.Clock.Received ?? 0), item.Home,
                house.Creation), item.Tile, creation, item, item.Egg?.MinutesLeft(date) ?? 0, delta)));
    }

    private bool SyncIncubatorTimers(NetConnection target, FarmSync farm, Calendar date)
    {
        // Use the visible eggs, without a full map query on every ten-minute tick.
        foreach (var (id, house) in farm.Houses.Entries)
            if (house.State.Incubator != null && farm.RoomItems.TryGet((id, IncubatingEgg.Tile), out var machine) &&
                machine.State.Egg != null && !PublishRanchItem(target, farm, machine.State, date)) return false;
        return true;
    }

    private bool SyncRanchItems(NetConnection target, FarmSync farm, EntryMapSnapshot maps)
    {
        var current = RanchItem.All(maps).ToDictionary(item => item.Key);
        foreach (var (key, old) in farm.RoomItems.Entries.ToArray())
        {
            if (current.TryGetValue(key, out var item) && old.State == item) continue;
            if (farm.Houses.TryGet(key.Home, out var house) &&
                !farm.Clock.Send(tick => Send(target, LobbyProtocol.RanchItemEdit(
                    new(new(tick, farm.Clock.Received ?? 0), key.Home, house.Creation),
                    key.Tile, old.Creation, null)))) return false;
            farm.RoomItems.Forget(key, old.Creation);
        }
        foreach (var item in current.Values)
            if (!PublishRanchItem(target, farm, item, maps.State.Calendar)) return false;
        return true;
    }
}
