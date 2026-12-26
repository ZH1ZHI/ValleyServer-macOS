using System.Collections.Immutable;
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
    private void SyncSoil(NetConnection target, OutdoorSync? farm, SoilTile tile, FarmImpact impact = FarmImpact.None)
    {
        if (farm == null || farm.Location != tile.LocationId || !WarpRequest.InBounds(tile.LocationId, tile.Position)) return;
        var before = farm.Tiles.TryGet(tile.Position, out var seen) ? seen.State : null;
        farm.Tiles.Publish(farm.Clock, tile.Position, tile.Version, tile,
            (edit, tick, version) => Send(target, LobbyProtocol.SoilUpdate(tile, edit == NetEdit.Add, tick, version,
                before, farm.Clock.Received ?? 0, impact)));
    }

    private void RemoveSoil(NetConnection target, OutdoorSync? farm, SoilTile tile)
    {
        if (farm == null || farm.Location != tile.LocationId || !farm.Tiles.TryGet(tile.Position, out var seen) ||
            seen.Revision > tile.Version) return;
        if (farm.Clock.Send(tick => Send(target,
                LobbyProtocol.SoilRemoval(tile, tick, seen.Creation, farm.Clock.Received ?? 0))))
            farm.Tiles.Forget(tile.Position, seen.Creation);
    }

    private bool ClearPredictions(NetConnection source, PeerSession session, OutdoorSync farm, CropEffect[] effects) =>
        effects.Length == 0 ||
        (farm.Location != "Farm" || !effects.Any(effect => session.Farm.Drops.TryGet(effect.Key, out _))) &&
        farm.Clock.Send(tick => Send(source, LobbyProtocol.ClearHarvestEffects(farm.Location,
            effects, new(tick, farm.Clock.Received ?? 0))));

    private async Task<bool> ApplySoilAsync(NetConnection source, PeerSession session, OnlinePlayer actor, LocationDelta[] changes)
    {
        if (session.Field(actor.LocationId) is not { } farm) return true;
        var change = changes[0];
        if (!farm.Clock.Accept(change.Tick, change.Host)) return true;
        if (!ClearPredictions(source, session, farm, change.HarvestEffects))
            return await RefreshFarmAsync(source, session, actor);
        // Match both the lifetime of the dictionary reference and the latest
        // content sent on that key. A stale clear must not erase newer fertilizer.
        if (!change.Add)
        {
            foreach (var entry in changes)
            {
                bool matches = farm.Tiles.TryGet(entry.Tile, out var known) && known.Creation == entry.Version;
                if (matches && entry.Host >= known.LastSent) continue;
                if (!matches && changes.Length == 1 && change.HarvestEffects.Length == 0) return true;
                session.CorrectPlayer = true;
                return await RefreshFarmAsync(source, session, actor);
            }
        }
        bool accepted = session.Drag == null && session.Private != null &&
            (change.DigPrediction == null || !session.Farm.Drops.TryGet(change.DigPrediction.Key, out _)) &&
            await ApplyFieldAsync(session, farm, actor.MovementEpoch, changes, LobbyProtocol.SlotCount(session.Private.Backpack));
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
        foreach (var entry in changes)
            Console.WriteLine($"{actor.LocationId} {actor.PlayerId} {entry.Action} ({entry.Tile.X}, {entry.Tile.Y}) {entry.Input}");
        return true;
    }

    private async Task<bool> ApplyFieldAsync(PeerSession session, OutdoorSync farm, long epoch, LocationDelta[] changes, int visible)
    {
        var first = changes[0];
        if (first.Action is FarmAction.Plant or FarmAction.Fertilize or FarmAction.Harvest or FarmAction.ClearFertilizer)
        {
            var operation = first.Action switch
            {
                FarmAction.Harvest when first.HarvestEffects.Length != 0 => FarmOperation.Scythe,
                FarmAction.Harvest => FarmOperation.Harvest,
                FarmAction.ClearFertilizer => FarmOperation.RemoveFertilizer,
                _ => FarmOperation.ApplyItem
            };
            var targets = ImmutableArray.CreateBuilder<FarmTarget>(changes.Length);
            foreach (var entry in changes)
            {
                if (!farm.Tiles.TryGet(entry.Tile, out var seen)) return false;
                targets.Add(new(entry.Tile, seen.Revision));
            }
            // Send authoritative crop and fertilizer changes back to the initiator too.
            var result = await engine.ExecuteAsync(new CultivateFarm(session.Id, epoch, operation,
                targets.MoveToImmutable(), visible, first.Input));
            return result.Kind != ResultKind.Rejected;
        }

        bool remove = first.Action == FarmAction.RemoveSoil;
        var edits = ImmutableArray.CreateBuilder<FarmToolEdit>(changes.Length);
        foreach (var entry in changes)
        {
            bool found = farm.Tiles.TryGet(entry.Tile, out var current);
            if (entry.Add && (found || farm is FarmSync outdoor && outdoor.Blocked("Farm", entry.Tile))) return false;
            if (entry.Action == FarmAction.Water && current.State.IsWet) continue;
            edits.Add(new(entry.Tile, entry.Add ? null : current.Revision, remove));
        }
        if (edits.Count == 0) return true;
        var tiles = await engine.ApplyFarmToolsAsync(session.Id, epoch, edits.ToImmutable(), visible);
        if (tiles.Length != edits.Count) return false;
        bool matches = true;
        foreach (var tile in tiles)
        {
            var entry = Array.Find(changes, e => e.Tile == tile.Position)!;
            if (remove) farm.Tiles.Forget(tile.Position, entry.Version);
            else if (entry.Wet != tile.IsWet) matches = false;
            else farm.Tiles.Remember(tile.Position, entry.Version, tile.Version, tile, entry.Host);
        }
        return matches;
    }
}
