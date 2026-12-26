using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private bool SyncOrchard(NetConnection target, FarmSync farm, EntryMapSnapshot maps)
    {
        var current = maps.Trees.ToDictionary(t => t.Position);
        foreach (var (tile, old) in farm.Trees.Entries.ToArray())
        {
            if (current.TryGetValue(tile, out var tree) && tree.Id == old.State.Id) continue;
            if (!farm.Clock.Send(tick => Send(target, LobbyProtocol.OrchardUpdate(old.State, farm.DayId,
                    NetEdit.Remove, new(tick, farm.Clock.Received ?? 0), old.Creation)))) return false;
            farm.Trees.Forget(tile, old.Creation);
        }
        foreach (var (tile, tree) in current)
            if (!farm.Trees.Publish(farm.Clock, tile, tree.Version, tree, (edit, tick, version) =>
                Send(target, LobbyProtocol.OrchardUpdate(tree, maps.State.Calendar.DayId, edit,
                    new(tick, farm.Clock.Received ?? 0), version)))) return false;
        foreach (var (tile, old) in farm.Tappers.Entries.ToArray())
        {
            if (current.TryGetValue(tile, out var tree) && tree.Tap?.Id == old.State.Id) continue;
            if (!farm.Clock.Send(tick => Send(target, LobbyProtocol.TapperUpdate(old.State, null,
                    NetEdit.Remove, new(tick, farm.Clock.Received ?? 0), old.Creation)))) return false;
            farm.Tappers.Forget(tile, old.Creation);
        }
        foreach (var (tile, tree) in current)
        {
            if (tree.Tap == null) continue;
            var tap = TapperView.At(tree, maps.State.Calendar.DayId);
            var previous = farm.Tappers.TryGet(tile, out var seen) ? seen.State : null;
            if (!farm.Tappers.Publish(farm.Clock, tile, tree.Version, tap, (edit, tick, version) =>
                Send(target, LobbyProtocol.TapperUpdate(tap, previous, edit, new(tick, farm.Clock.Received ?? 0), version))))
                return false;
        }
        return true;
    }

    private async Task<bool> ApplyOrchardAsync(NetConnection sender, PeerSession session,
        OnlinePlayer actor, OrchardDelta intent)
    {
        var farm = session.Farm;
        if (!farm.Clock.Accept(intent.Clock.Client, intent.Clock.Host)) return true;
        if (session.Private is { Backpack: var bag } && CanExchange(session))
        {
            if (intent.Sapling is string seed && !farm.Blocked("Farm", intent.Tile) &&
                FindInputSlot(bag, seed) is int slot && slot >= 0)
            {
                var result = await engine.ExecuteAsync(new PlantTree(session.Id, intent.Tile, slot,
                    bag.Version, actor.MovementEpoch));
                if (result.Kind == ResultKind.Applied)
                {
                    var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
                    var tree = maps?.Trees.SingleOrDefault(t => t.Position == intent.Tile);
                    if (tree == null) return false;
                    farm.Trees.Remember(intent.Tile, intent.Creation, tree.Version, tree);
                    return true;
                }
            }
            else if (intent.Sapling == null && farm.Trees.TryGet(intent.Tile, out var seen) &&
                seen.Creation == intent.Creation && intent.Clock.Host >= seen.LastSent)
            {
                await engine.HarvestOrchardAsync(session.Id, actor.MovementEpoch, intent.Tile,
                    seen.Revision, bag.Version, LobbyProtocol.SlotCount(bag));
            }
        }
        session.CorrectPlayer = true;
        return await RefreshFarmAsync(sender, session, actor);
    }
}
