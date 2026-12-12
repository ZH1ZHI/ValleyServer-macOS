using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private static bool VisibleChest(MapChest chest) => chest.LocationId is "Farm" or "Cabin" &&
        WarpRequest.InBounds(chest.LocationId, chest.Position) &&
        chest.Position.X == Math.Floor(chest.Position.X) && chest.Position.Y == Math.Floor(chest.Position.Y);

    private static bool ChestChanged(ServerEvent change) => change is ChestPlaced or ChestRemoved or
        ChestMoved or ChestAppearanceChanged or ChestOpened or ChestClosed or ContainerCapacityChanged;

    private async Task<bool> SyncChestsAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        string? correctChest = null, EntryMapSnapshot? maps = null)
    {
        maps ??= await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        if (maps == null) return false;
        var owned = await engine.GetOpenChestAsync(session.Id);
        var farm = session.Farm;
        var current = maps.Chests.Where(VisibleChest).ToDictionary(c => (c.LocationId, c.Position));
        foreach (var (pos, old) in farm.Chests.Entries.ToArray())
        {
            if (current.TryGetValue(pos, out var chest) && chest.Id == old.State.Id) continue;
            if (!farm.Clock.Send(tick => Send(connection, LobbyProtocol.ChestUpdate(old.State, NetEdit.Remove,
                    new(tick, farm.Clock.Received ?? 0), old.Creation, scene: farm.Scene(old.State.LocationId))))) return false;
            farm.Chests.Forget(pos, old.Creation);
        }
        foreach (var (pos, chest) in current)
        {
            var scene = farm.Scene(chest.LocationId);
            if (!farm.Chests.TryGet(pos, out var seen))
            {
                if (!farm.Chests.Publish(farm.Clock, pos, chest.Version, chest,
                    (edit, tick, version) => Send(connection, LobbyProtocol.ChestUpdate(chest, edit,
                        new(tick, farm.Clock.Received ?? 0), version, scene: scene)))) return false;
                if (chest.Id != owned?.Chest.Id || !farm.Chests.TryGet(pos, out seen)) continue;
            }
            var contents = owned?.Chest.Id == chest.Id ? owned.Inventory : null;
            var previous = session.Chest?.Chest.Id == chest.Id ? session.Chest : null;
            if (correctChest != chest.Id && seen.State == chest && previous?.Inventory.Version == contents?.Version &&
                (previous == null || previous.LeaseId == owned?.LeaseId)) continue;
            if (!farm.Clock.Send(tick => Send(connection, LobbyProtocol.ChestUpdate(chest, NetEdit.Update,
                    new(tick, farm.Clock.Received ?? 0), seen.Creation, contents, clear: previous != null, scene: scene)))) return false;
            if (contents != null) session.ChestSent = farm.Clock.Sent;
            farm.Chests.Remember(pos, seen.Creation, chest.Version, chest);
        }
        session.Chest = owned;
        return true;
    }

    private async Task<bool> ApplyChestAsync(NetConnection connection, PeerSession session, OnlinePlayer actor, ChestDelta change)
    {
        var farm = session.Farm;
        if (!farm.Clock.Accept(change.Clock.Client, change.Clock.Host)) return true;
        var pos = change.Tile;
        var key = (actor.LocationId, pos);
        bool known = farm.Chests.TryGet(key, out var seen);
        if (change.Action == ChestAction.Place)
        {
            if (!known && !farm.Blocked(actor.LocationId, pos) && session.Chest == null && session.Drag == null &&
                await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is { } state)
            {
                var bag = state.Backpack;
                int slot = FindInputSlot(bag, "chest");
                if (slot >= 0 && (await engine.ExecuteAsync(new PlaceChest(session.Id, slot, pos, bag.Version)))
                        .Kind == ResultKind.Applied)
                {
                    var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
                    var placed = maps?.Chests.FirstOrDefault(c => c.LocationId == actor.LocationId && c.Position == pos);
                    if (placed == null) return false;
                    farm.Chests.Remember(key, change.Creation, placed.Version, placed);
                    return true;
                }
            }
            session.CorrectPlayer = true;
            // Undo the client's prediction without replacing the parent while indoors.
            if (actor.LocationId == "Cabin" && !farm.Clock.Send(tick => Send(connection,
                LobbyProtocol.ChestUpdate(new(actor.LocationId, pos, null), NetEdit.Remove,
                    new(tick, farm.Clock.Received ?? 0), change.Creation, scene: farm.Scene(actor.LocationId))))) return false;
            if (known) farm.Chests.Forget(key, seen.Creation);
            return await RefreshFarmAsync(connection, session, actor);
        }

        if (!known || seen.Creation != change.Creation) return true;
        if (change.Action == ChestAction.Remove)
        {
            // Removal requires a tool request. Replace any predicted deletion.
            farm.Chests.Forget(key, seen.Creation);
            return await SyncChestsAsync(connection, session, actor);
        }
        var id = seen.State.Id;
        if (change.Action == ChestAction.Open)
        {
            var result = await engine.ExecuteAsync(new OpenChest(session.Id, id));
            return await SyncChestsAsync(connection, session, actor, result.Kind != ResultKind.Applied ? id : null);
        }
        var owned = session.Chest;
        if (owned == null || owned.Chest.Id != id || change.Clock.Host < session.ChestSent)
            return await SyncChestsAsync(connection, session, actor, id);
        bool correct = false;
        if (change.Contents != null)
        {
            if (session.Drag != null ||
                await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is not { } player ||
                !ChestTransfer.Plan(change.Contents, change.Clock, owned, player.Backpack, session.Id, out var transfer) ||
                transfer == null || (await engine.ExecuteAsync(transfer)).Kind != ResultKind.Applied)
                correct = true;
            // A matching farmer delta may arrive on either side of the chest delta.
            // A single engine transaction owns both inventory revisions.
            session.CorrectPlayer = true;
        }
        if (!correct && change.Color is int color)
            await engine.ExecuteAsync(new ChangeChestAppearance(session.Id, id, color == 0 ? null : color,
                seen.State.Version, owned.LeaseId));
        if (change.Action == ChestAction.Close)
            await engine.ExecuteAsync(new CloseChest(session.Id, id, owned.LeaseId));
        return await SyncChestsAsync(connection, session, actor, correct ? id : null);
    }
}
