using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly Dictionary<(string LocationId, Position Position), ResourceNode> _resources;

    private ImmutableArray<ResourceNode> CaptureResources() => _resources.Values.OrderBy(n => n.LocationId, StringComparer.Ordinal)
        .ThenBy(n => n.Position.Y).ThenBy(n => n.Position.X).ToImmutableArray();

    public Task<CommandResult> SpreadGrassAsync(SpreadGrass command) => InvokeAsync(() =>
        AddResource(command.LocationId, command.Target, ResourceNodeKind.Grass, command.ExpectedWorldRevision));

    public Task<CommandResult> GenerateDebrisAsync(GenerateDebris command) => InvokeAsync(() =>
        command.Kind is ResourceNodeKind.Branch or ResourceNodeKind.Rock
            ? AddResource(command.LocationId, command.Target, command.Kind, command.ExpectedWorldRevision)
            : Reject(ErrorCode.InvalidPayload));

    private CommandResult AddResource(string location, Position target, ResourceNodeKind kind, long expected)
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        if (_revision != expected) return Reject(ErrorCode.StaleEntity);
        if (string.IsNullOrWhiteSpace(location) || !_locations.TryGetValue(location, out var land)) return Reject(ErrorCode.InvalidLocation);
        if (kind == ResourceNodeKind.Forage && !land.ForageAt(target).ActiveIn(_calendar.Season))
            return Reject(ErrorCode.OutOfSeason);
        if (!ResourceNode.CanPlace(land, target, kind) || _occupancy.Contains((location, target))
            || _members[location].Any(id => TileOf(_online[id].Position) == target)) return Reject(ErrorCode.PositionBlocked);
        if (kind == ResourceNodeKind.Grass && location == "Farm")
        {
            var error = CheckGrassTile(target);
            if (error != ErrorCode.None) return Reject(error);
        }
        if (!_itemDefinitions.TryGetValue(ResourceNode.Output(kind), out var output) || !InventoryModel.SupportsResource(output, 1))
            return Reject(ErrorCode.InvalidPayload);
        var node = new ResourceNode(location, target, kind, _calendar.DayId, ++_revision);
        _resources.Add((location, target), node);
        _occupancy.Add((location, target));
        ServerEvent fact = kind switch
        {
            ResourceNodeKind.Grass => new GrassSpread(_calendar.DayId, [node]),
            ResourceNodeKind.Forage or ResourceNodeKind.ArtifactSpot => new ForageSpawned(node),
            _ => new DebrisGenerated(node)
        };
        Broadcast(Emit(fact));
        return Applied();
    }

    private static Position TileOf(Position p) => new(Math.Floor(p.X), Math.Floor(p.Y));

    // One scythe sweep can hit multiple patches. Validate the full sweep
    // against a single snapshot before changing density or releasing any tile.
    private CommandResult Mow(TrimPasture request)
    {
        var error = CheckActor(request.SessionId, request.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (actor.LocationId != "Farm") return Reject(ErrorCode.InvalidLocation);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (request.ExpectedBackpackVersion != bag.Version) return Reject(ErrorCode.StaleInventory);
        if (bag.ActiveSlot is not int index ||
            bag.Slots[index] is not { DefinitionId: "scythe", Instance: { Durability: > 0 } tool })
            return Reject(ErrorCode.InvalidTool);
        if (request.Patches.IsDefaultOrEmpty || request.Harvests.IsDefault ||
            request.Patches.Length > FarmToolEdit.MaxTargets - request.Harvests.Length)
            return Reject(ErrorCode.InvalidPayload);

        var seen = new HashSet<Position>();
        foreach (var cut in request.Patches)
        {
            if (!seen.Add(cut.Tile) || !_options.InPasture(cut.Tile)) return Reject(ErrorCode.InvalidPayload);
            if (!CanReachPosition(actor, cut.Tile)) return Reject(ErrorCode.OutOfReach);
            if (!_resources.TryGetValue(("Farm", cut.Tile), out var patch) || patch.Kind != ResourceNodeKind.Grass)
                return Reject(ErrorCode.InvalidResource);
            if (patch.Version != cut.Version) return Reject(ErrorCode.StaleEntity);
            if (cut.Remaining != 3 - patch.GrassCuts) return Reject(ErrorCode.InvalidPayload);
        }
        // All grass checks are complete. Cultivate validates the entire crop
        // batch before committing it. No other command can interleave here.
        if (!request.Harvests.IsEmpty)
        {
            var result = Cultivate(new(request.SessionId, request.ExpectedMovementEpoch, FarmOperation.Scythe,
                request.Harvests, request.VisibleSlots));
            if (result.Kind != ResultKind.Applied) return result;
        }
        _revision++;
        foreach (var cut in request.Patches)
        {
            var key = ("Farm", cut.Tile);
            if (cut.Remaining == 0)
            {
                _resources.Remove(key);
                _occupancy.Remove(key);
            }
            else _resources[key] = _resources[key] with { GrassCuts = (byte)(4 - cut.Remaining), Version = _revision };
        }
        Broadcast(Emit(new GrassTrimmed(actor.PlayerId, tool.Id, request.Patches)));
        return Applied();
    }

    private ErrorCode CheckGrassTile(Position tile)
    {
        if (!_options.InPasture(tile) ||
            _animalPositions.Values.Any(a => a.LocationId == "Farm" && TileOf(a.Position) == tile))
            return ErrorCode.PositionBlocked;
        return _resources.Values.Count(n => n.LocationId == "Farm" && n.Kind == ResourceNodeKind.Grass) >= _options.MaxFarmGrass
            ? ErrorCode.CapacityExceeded : ErrorCode.None;
    }

    private CommandResult PlantGrass(PlantGrassStarter request)
    {
        var error = CheckActor(request.SessionId, request.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (actor.LocationId != "Farm") return Reject(ErrorCode.InvalidLocation);
        var tile = request.Target;
        error = CheckPlacement(actor, tile);
        if (error != ErrorCode.None) return Reject(error);
        if (!SoilTile.CanTill(_locations["Farm"], tile)) return Reject(ErrorCode.PositionBlocked);
        error = CheckGrassTile(tile);
        if (error != ErrorCode.None) return Reject(error);
        var cost = ConsumeResource(actor.PlayerId, request.SourceSlot, request.ExpectedBackpackVersion,
            "grass-starter", 1, "grass:plant", out _);
        if (cost.Kind != ResultKind.Applied) return cost;
        var patch = new ResourceNode("Farm", tile, ResourceNodeKind.Grass, _calendar.DayId, _revision);
        _resources.Add(("Farm", tile), patch);
        _occupancy.Add(("Farm", tile));
        Broadcast(Emit(new GrassSpread(_calendar.DayId, [patch])));
        return Applied();
    }

    private static WorldSnapshot SpreadOvernight(WorldSnapshot world, ServerOptions options)
    {
        var entities = world.Entities!;
        bool spread = world.Calendar.Season != 3 && entities.Resources.Any(n => n.Kind == ResourceNodeKind.Grass);
        if (!spread && !world.Locations.Any(l => !l.ForageSites.IsDefaultOrEmpty)) return world;
        var locations = world.Locations.ToDictionary(l => l.Id, StringComparer.Ordinal);
        var nodes = entities.Resources.ToBuilder();
        nodes.RemoveAll(node => node.Expired(locations[node.LocationId], world.Calendar));
        var occupied = nodes.Select(n => (n.LocationId, n.Position))
            .Concat(world.Locations.SelectMany(l => l.BinTiles().Select(t => (l.Id, t))))
            .Concat(entities.Buildings.SelectMany(b => b.Site().Select(tile => ("Farm", tile))))
            .Concat(entities.Chests.Select(c => (c.LocationId, c.Position)))
            .Concat(entities.Objects.Select(o => (o.LocationId, o.Position)))
            .Concat(entities.Soil.Select(s => (s.LocationId, s.Position)))
            .Concat(entities.Trees.Select(t => (t.LocationId, t.Position)))
            .Concat(world.Players.Select(p => (p.ResumeLocationId, TileOf(p.ResumePosition))))
            .Concat(world.Players.Select(p => (p.HomeLocationId, p.BedPosition!.Value))).ToHashSet();
        // A saved morning draft is retried verbatim. An uncollected pile keeps
        // its original version. Crops, buildings and returning players take precedence.
        foreach (var land in world.Locations)
        {
            if (land.ForageSites.IsDefaultOrEmpty) continue;
            foreach (var site in land.ForageSites)
                if (site.ActiveIn(world.Calendar.Season) && occupied.Add((land.Id, site.Tile)))
                    nodes.Add(new(land.Id, site.Tile, ResourceNodeKind.Forage, world.Calendar.DayId, world.Revision));
        }
        // Use the original sorted list only. New grass cannot spread again during this night.
        int patches = nodes.Count(n => n.LocationId == "Farm" && n.Kind == ResourceNodeKind.Grass);
        foreach (var source in entities.Resources)
        {
            if (!spread || source.Kind != ResourceNodeKind.Grass ||
                source.LocationId == "Farm" && (patches >= options.MaxFarmGrass || !options.InPasture(source.Position))) continue;
            var land = locations[source.LocationId];
            var (x, y) = source.Position;
            foreach (var target in new Position[] { new(x, y-1), new(x+1, y), new(x, y+1), new(x-1, y) })
            {
                if (land.Id == "Farm" && !options.InPasture(target)) continue;
                if (!SoilTile.CanTill(land, target) || !occupied.Add((land.Id, target))) continue;
                if (land.Id == "Farm") patches++;
                nodes.Add(new(land.Id, target, ResourceNodeKind.Grass, world.Calendar.DayId, world.Revision));
                break;
            }
        }
        return world with { Entities = entities with { Resources = nodes.ToImmutable() } };
    }

    private void ApplyResourceUpdates(ImmutableArray<ResourceNode> nodes)
    {
        // Publish expiry only after the complete morning snapshot is durable.
        foreach (var (key, old) in _resources)
        {
            if (!old.Expired(_locations[old.LocationId], _calendar)) continue;
            _resources.Remove(key);
            _occupancy.Remove(key);
            Broadcast(Emit(new ForageExpired(old)));
        }
        var added = ImmutableArray.CreateBuilder<ResourceNode>();
        foreach (var node in nodes)
        {
            var key = (node.LocationId, node.Position);
            if (!_resources.TryAdd(key, node)) continue;
            _occupancy.Add(key);
            if (node.Kind == ResourceNodeKind.Forage) Broadcast(Emit(new ForageSpawned(node)));
            else added.Add(node);
        }
        if (added.Count > 0) Broadcast(Emit(new GrassSpread(_calendar.DayId, added.ToImmutable())));
    }

    private ErrorCode PlanResource(TargetedToolCommand command, OnlinePlayer actor, ItemStack tool, out ResourceNode? node)
    {
        node = null;
        if (tool.DefinitionId != "tool" || tool.Instance!.Charge.HasValue) return ErrorCode.InvalidTool;
        if (!_resources.TryGetValue((actor.LocationId, command.Target), out node)) return ErrorCode.InvalidResource;
        long version = command switch
        {
            CutGrass cut => cut.ExpectedNodeVersion,
            DigArtifactSpot dig => dig.ExpectedNodeVersion,
            BreakResourceNode smash => smash.ExpectedNodeVersion,
            _ => throw new InvalidOperationException("Unexpected resource command.")
        };
        if (node.Version != version) return ErrorCode.StaleEntity;
        if ((command, node.Kind) is not ((CutGrass, ResourceNodeKind.Grass) or (DigArtifactSpot, ResourceNodeKind.ArtifactSpot)
            or (BreakResourceNode, ResourceNodeKind.Branch or ResourceNodeKind.Rock))) return ErrorCode.InvalidResource;
        return _drops.Count >= _options.MaxWorldDrops ? ErrorCode.CapacityExceeded : ErrorCode.None;
    }

    private void CommitResource(long playerId, Guid toolId, ResourceNode node)
    {
        var key = (node.LocationId, node.Position);
        _resources.Remove(key);
        _occupancy.Remove(key);
        var drop = new WorldDropState(Guid.NewGuid().ToString("N"), node.LocationId, node.Position,
            new(ResourceNode.Output(node.Kind), 1), playerId, ExpiresAtStep: _calendar.Step + DropTime.LifetimeSteps);
        _drops.Add(drop.Id, drop);
        ServerEvent fact = node.Kind switch
        {
            ResourceNodeKind.Grass => new GrassCut(playerId, toolId, node, drop.Id),
            ResourceNodeKind.ArtifactSpot => new ArtifactSpotDug(playerId, toolId, node, drop.Id),
            _ => new ResourceNodeDepleted(playerId, toolId, node, drop.Id)
        };
        Broadcast(Emit(fact));
        Broadcast(Emit(new WorldDropSpawned(drop)));
    }
}
