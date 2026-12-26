using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // Farm remains loaded. Each visited outdoor scene has its own clock and
    // dictionary, updated while visible and reconciled on a cached return.
    private class OutdoorSync(string location)
    {
        public string Location { get; } = location;
        public ReplicaClock Clock { get; } = new();
        public ReplicaMap<Position, SoilTile> Tiles { get; } = new();
        public ReplicaMap<Position, MapForage> Forage { get; } = new();

        public IEnumerable<MapForage> VisiblePiles(EntryMapSnapshot maps) =>
            maps.Forage.Where(p => p.Node.LocationId == Location && LobbyProtocol.VisibleForage(p));

        public void InstallForage(EntryMapSnapshot snapshot)
        {
            Tiles.Reset();
            foreach (var tile in snapshot.Soil.Where(t => t.LocationId == Location))
                Tiles.Remember(tile.Position, default, tile.Version, tile);
            Forage.Reset();
            foreach (var pile in VisiblePiles(snapshot))
                Forage.Remember(pile.Node.Position, default, pile.Node.Version, pile);
        }
    }

    private bool SendOutdoorMap(NetConnection connection, PeerSession session, EntryMapSnapshot maps, bool activate)
    {
        string name = maps.ResumeLocationId;
        bool Enqueue(uint tick) => Send(connection, activate
            ? LobbyProtocol.ActivateMap(maps, tick, encounter.Health)
            : LobbyProtocol.RefreshLocation(maps, name, tick, encounter.Health));
        if (session.Outdoors.TryGetValue(name, out var scene))
        {
            if (!scene.Clock.Replace(Enqueue)) return false;
            session.CancelPendingItems();
        }
        else
        {
            if (!Enqueue(0)) return false;
            session.Outdoors.Add(name, scene = new(name));
        }
        scene.InstallForage(maps);
        return true;
    }

    // Forage shares the scene object dictionary with chests and machines. A new
    // morning pile at the same position must have a different creation version.
    private bool SyncForage(NetConnection target, OutdoorSync scene, EntryMapSnapshot maps)
    {
        var current = scene.VisiblePiles(maps).ToDictionary(p => p.Node.Position);
        foreach (var (tile, old) in scene.Forage.Entries.ToArray())
        {
            if (current.TryGetValue(tile, out var next) && next == old.State) continue;
            if (!scene.Clock.Send(tick => Send(target, LobbyProtocol.ForageEdit(old.State, NetEdit.Remove,
                new(tick, scene.Clock.Received ?? 0), old.Creation)))) return false;
            scene.Forage.Forget(tile, old.Creation);
        }
        foreach (var (tile, pile) in current)
            if (!scene.Forage.Publish(scene.Clock, tile, pile.Node.Version, pile, (edit, tick, version) =>
                Send(target, LobbyProtocol.ForageEdit(pile, edit, new(tick, scene.Clock.Received ?? 0), version)))) return false;
        return true;
    }

    private async Task<bool> ApplyForageAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        OutdoorSync scene, FarmObjectDelta request, ReplicaEntry<MapForage> seen)
    {
        if (!scene.Clock.Accept(request.Clock.Client, request.Clock.Host) || request.Creation != seen.Creation)
            return true;
        session.CorrectPlayer = true;
        scene.Forage.Forget(request.Tile, seen.Creation);
        if (seen.State.Vein != null && request is { Dirt: null, Debris: null } &&
            MineSite.At(scene.Location) is { } site && CanExchange(session) && session.Sale == null &&
            (await engine.BreakVeinAsync(session.Id, actor.MovementEpoch, site, request.Tile, seen.Revision)).Kind == ResultKind.Applied)
        {
            checkpoints?.Request("mine vein");
            return true;
        }
        if (seen.State.Vein == null && request is { Dirt: null, Debris: null } && session.Private != null && session.Chest == null &&
            session.Drag == null && session.Discard == null &&
            await engine.CollectForageAtAsync(session.Id, actor.MovementEpoch, scene.Location, request.Tile,
                seen.Revision, LobbyProtocol.SlotCount(session.Private.Backpack))) return true;

        if (request.Dirt != null || request.Debris != null) return await RefreshFarmAsync(connection, session, actor);
        // A rejected prediction can be corrected without replacing the map. If
        // another player already won the race the snapshot has no pile to send.
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        return maps != null && SyncForage(connection, scene, maps);
    }
}
