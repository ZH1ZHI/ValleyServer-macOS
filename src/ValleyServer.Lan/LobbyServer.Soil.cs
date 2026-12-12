using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private static IEnumerable<SoilTile> SoilChanges(ServerEvent change) => change switch
    {
        SoilMoistureChanged e => e.Changes.Select(c => c.After),
        FertilizerApplied e => [e.After],
        FertilizerRemoved e => e.Changes.Select(c => c.After).OfType<SoilTile>(),
        CropPlanted e => [e.After],
        CropGrowthAdvanced e => e.Changes.Select(c => c.After),
        CropMatured e => e.Tiles,
        CropWithered e => e.Tiles,
        CropHarvested e => [e.After],
        CropRemoved e => [e.After],
        CropEaten e => [e.After],
        GiantCropFormed e => e.Tiles,
        GiantCropHarvested e => e.After,
        _ => []
    };

    // Farm stays cached when the viewer is in a building or another outdoor map.
    private void SyncSoil(NetConnection target, FarmSync farm, SoilTile tile, FarmImpact impact = FarmImpact.None)
    {
        if (tile.LocationId != "Farm" || !WarpRequest.InBounds("Farm", tile.Position)) return;
        var before = farm.Tiles.TryGet(tile.Position, out var seen) ? seen.State : null;
        farm.Tiles.Publish(farm.Clock, tile.Position, tile.Version, tile,
            (edit, tick, version) => Send(target, LobbyProtocol.SoilUpdate(tile, edit == NetEdit.Add, tick, version,
                before, farm.Clock.Received ?? 0, impact)));
    }

    private void RemoveSoil(NetConnection target, FarmSync farm, SoilTile tile)
    {
        if (tile.LocationId != "Farm" || !farm.Tiles.TryGet(tile.Position, out var seen) ||
            seen.Revision > tile.Version) return;
        if (farm.Clock.Send(tick => Send(target,
                LobbyProtocol.SoilRemoval(tile, tick, seen.Creation, farm.Clock.Received ?? 0))))
            farm.Tiles.Forget(tile.Position, seen.Creation);
    }

    private async Task<bool> ApplySoilAsync(NetConnection source, PeerSession session, OnlinePlayer actor, LocationDelta change)
    {
        var farm = session.Farm;
        if (!farm.Clock.Accept(change.Tick, change.Host)) return true;
        bool known = farm.Tiles.TryGet(change.Tile, out var existing);
        if (!change.Add && (!known || existing.Creation != change.Version)) return true;
        if (change.Action == FarmAction.Water && existing.State.IsWet) return true;
        var epoch = actor.MovementEpoch;
        var position = change.Tile;
        int visible = session.Private == null ? 0 : LobbyProtocol.SlotCount(session.Private.Backpack);
        bool accepted;
        if (session.Drag != null || change.Add && known ||
            change.DigPrediction is { } prediction && farm.Drops.TryGet(prediction.Key, out _)) accepted = false;
        else if (change.Action is FarmAction.Till or FarmAction.Water or FarmAction.RemoveSoil)
        {
            bool remove = change.Action == FarmAction.RemoveSoil;
            var tile = await engine.ApplyFarmToolAsync(session.Id, epoch, position,
                change.Add ? null : existing.Revision, remove);
            accepted = tile != null && (remove || tile.IsWet == change.Wet);
            if (accepted && tile != null)
            {
                // The origin already holds its own dictionary entry.
                if (remove) farm.Tiles.Forget(position, change.Version);
                else farm.Tiles.Remember(position, change.Version, tile.Version, tile);
            }
        }
        else
        {
            // The server's canonical crop and fertilizer will be published to the origin as well.
            accepted = change.Action switch
            {
                FarmAction.Plant or FarmAction.Fertilize when change.Input != null =>
                    await engine.ApplyFarmInputAsync(session.Id, epoch, position, existing.Revision, change.Input, visible),
                FarmAction.Harvest =>
                    await engine.HarvestFarmAsync(session.Id, epoch, position, existing.Revision, visible),
                FarmAction.ClearFertilizer =>
                    (await engine.ExecuteAsync(new RemoveFertilizer(session.Id, position, epoch, existing.Revision)))
                        .Kind == ResultKind.Applied,
                _ => false
            };
        }
        if (!accepted)
        {
            session.CorrectPlayer = true;
            return await RefreshFarmAsync(source, session, actor);
        }
        if (change.DigPrediction is { } dig)
        {
            session.CorrectPlayer = true;
            if (!farm.Clock.Send(tick => Send(source,
                LobbyProtocol.DropUpdate(dig.Key, null, dig.Creation, new(tick, farm.Clock.Received ?? 0))))) return false;
        }
        Console.WriteLine($"Farm {actor.PlayerId} {change.Action} ({position.X}, {position.Y}) {change.Input}");
        return true;
    }
}
