using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly Dictionary<(string LocationId, Position Position), TreeState> _trees;
    private ImmutableArray<TreeState> CaptureTrees() => _trees.Values.OrderBy(t => t.LocationId, StringComparer.Ordinal)
        .ThenBy(t => t.Position.Y).ThenBy(t => t.Position.X).ToImmutableArray();

    private CommandResult Plant(PlantTree command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running || actor.Power != null) return Reject(ErrorCode.InvalidPhase);
        if (actor.MovementEpoch != command.ExpectedMovementEpoch) return Reject(ErrorCode.StaleUpdate);
        var error = CheckPlacement(actor, command.Target);
        if (error != ErrorCode.None) return Reject(error);
        if (!SoilTile.CanTill(_locations[actor.LocationId], command.Target)) return Reject(ErrorCode.PositionBlocked);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        int slot = command.SourceSlot;
        if (slot < 0 || slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (bag.Slots[slot] is not { } seed) return Reject(ErrorCode.InsufficientItems);
        if (_itemDefinitions[seed.DefinitionId].Tree is not { } kind) return Reject(ErrorCode.InvalidSeed);
        if (kind == TreeKind.Wild && (actor.LocationId != "Farm" ||
            Orchard.Ring(command.Target).Any(p => _trees.TryGetValue(("Farm", p), out var other) &&
                other.Kind is TreeKind.Orchard or TreeKind.Wild))) return Reject(ErrorCode.PositionBlocked);
        if (kind == TreeKind.Orchard &&
            (actor.LocationId != "Farm" || Orchard.Ring(command.Target, 2).Any(p =>
                _trees.TryGetValue(("Farm", p), out var other) && other.Kind == TreeKind.Orchard) ||
             Orchard.Ring(command.Target).Any(p => _occupancy.Contains(("Farm", p)) &&
                (!_soil.TryGetValue(("Farm", p), out var tile) || tile.Crop != null))))
            return Reject(ErrorCode.PositionBlocked);
        var id = Guid.NewGuid();
        var result = ApplyItemFlow(ItemFlowKind.Consume, id, bag.Id, slot, seed with { Quantity = 1 }, bag.Version,
            TreeState.Destination(actor.LocationId, command.Target));
        if (result.Kind != ResultKind.Applied) return result;
        var tree = new TreeState(id, actor.LocationId, command.Target, seed.DefinitionId, kind, actor.PlayerId,
            _calendar.DayId, 0, TreeState.MaxHealth, 0, null, _revision);
        var key = (tree.LocationId, tree.Position);
        _trees.Add(key, tree);
        _occupancy.Add(key);
        Broadcast(Emit(new TreePlanted(actor.PlayerId, tree)));
        return result;
    }

    public Task<bool> HarvestOrchardAsync(Guid session, long epoch, Position tile, long version,
        long bagVersion, int visibleSlots) => InvokeAsync(() =>
    {
        if (!TryPlayer(session, out var actor) || actor.LocationId != "Farm" ||
            !_trees.TryGetValue(("Farm", tile), out var tree) || tree.Kind != TreeKind.Orchard || tree.Fruit == 0) return false;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        int slot = FindReceiveSlot(bag, tree.Harvest(_calendar.DayId), visibleSlots);
        return slot >= 0 && Shake(new(session, tile, slot, bagVersion, epoch, version)).Kind == ResultKind.Applied;
    });

    private CommandResult Shake(ShakeTree command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running || actor.Power != null || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        if (actor.MovementEpoch != command.ExpectedMovementEpoch) return Reject(ErrorCode.StaleUpdate);
        var error = CheckTargetTile(actor, command.Target);
        if (error != ErrorCode.None) return Reject(error);
        var key = (actor.LocationId, command.Target);
        if (!_trees.TryGetValue(key, out var tree)) return Reject(ErrorCode.InvalidTree);
        if (tree.Version != command.ExpectedTreeVersion) return Reject(ErrorCode.StaleEntity);
        if (!tree.IsMature) return Reject(ErrorCode.TreeNotMature);
        if (tree.LastShakenDayId == _calendar.DayId || (tree.Kind != TreeKind.Oak && tree.Fruit == 0)) return NoChange();
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        var player = _players[actor.PlayerId];
        var produce = tree.Harvest(_calendar.DayId);
        string source = $"shake:{tree.Id:N}";
        var activity = PlanCollection(player, CollectionKind.Harvested, produce.DefinitionId, produce.Quantity, produce.Quality, source);
        if (activity is null) return Reject(ErrorCode.CapacityExceeded);
        var id = Guid.NewGuid();
        var result = ApplyItemFlow(ItemFlowKind.Grant, id, bag.Id, command.TargetSlot, produce, bag.Version, source);
        if (result.Kind != ResultKind.Applied) return result;
        var next = tree with { LastShakenDayId = _calendar.DayId, Fruit = 0, Version = _revision };
        _trees[key] = next;
        _players[player.Id] = player with { Activity = activity.State };
        Broadcast(Emit(new TreeShaken(player.Id, new(tree, next), produce, id)));
        if (tree.Kind != TreeKind.Oak) Broadcast(Emit(new FruitHarvested(player.Id, tree.Id, produce, id)));
        PublishActivity(activity);
        return result;
    }

    private sealed record TreeHit(TreeState Tree, int Damage, ImmutableArray<WorldDropState> Drops);

    private ErrorCode PlanChop(ChopTree command, OnlinePlayer actor, ItemStack tool, int level, out TreeHit? hit)
    {
        hit = null;
        if (tool.DefinitionId != "tool" || tool.Instance!.Charge.HasValue) return ErrorCode.InvalidTool;
        if (!_trees.TryGetValue((actor.LocationId, command.Target), out var tree)) return ErrorCode.InvalidTree;
        if (tree.Version != command.ExpectedTreeVersion) return ErrorCode.StaleEntity;
        if (tree.Tap != null) return ErrorCode.PositionBlocked;
        int damage = Math.Min(1 + level, tree.Health);
        var drops = ImmutableArray.CreateBuilder<WorldDropState>();
        if (damage == tree.Health)
        {
            int required = tree.Fruit > 0 ? 2 : 1;
            if (_options.MaxWorldDrops - _drops.Count < required) return ErrorCode.CapacityExceeded;
            WorldDropState Drop(string item, int count) => new(Guid.NewGuid().ToString("N"), actor.LocationId, tree.Position,
                new(item, count), actor.PlayerId, ExpiresAtStep: _calendar.Step + DropTime.LifetimeSteps);
            drops.Add(Drop("wood", tree.IsMature ? 3 : 1));
            if (tree.Fruit > 0)
            {
                var fruit = tree.Harvest(_calendar.DayId);
                drops.Add(Drop(fruit.DefinitionId, fruit.Quantity) with { Item = fruit });
            }
        }
        hit = new(tree, damage, drops.ToImmutable());
        return ErrorCode.None;
    }

    private void CommitChop(long playerId, Guid toolId, TreeHit hit)
    {
        var tree = hit.Tree;
        var key = (tree.LocationId, tree.Position);
        var next = tree with { Health = tree.Health - hit.Damage, Version = _revision };
        Broadcast(Emit(new TreeDamaged(playerId, toolId, new(tree, next))));
        if (next.Health > 0)
        {
            _trees[key] = next;
            return;
        }
        _trees.Remove(key);
        _occupancy.Remove(key);
        Broadcast(Emit(new TreeFelled(playerId, toolId, next, hit.Drops.Select(d => d.Id).ToImmutableArray())));
        foreach (var drop in hit.Drops)
        {
            _drops.Add(drop.Id, drop);
            Broadcast(Emit(new WorldDropSpawned(drop)));
        }
    }

    private static WorldSnapshot UpdateTrees(WorldSnapshot world)
    {
        var entities = world.Entities!;
        if (entities.Trees.IsEmpty) return world;
        var obstacles = entities.Objects.Select(o => (o.LocationId, o.Position))
            .Concat(entities.Chests.Select(c => (c.LocationId, c.Position)))
            .Concat(entities.Resources.Select(r => (r.LocationId, r.Position)))
            .Concat(entities.Soil.Where(t => t.Crop != null).Select(t => (t.LocationId, t.Position)))
            .Concat(entities.Trees.Select(t => (t.LocationId, t.Position)))
            .Concat(entities.Buildings.SelectMany(b => b.Site().Select(p => ("Farm", p)))).ToHashSet();
        var trees = entities.Trees.Select(t => t.Advance(world.Calendar, world.Revision, obstacles)).ToImmutableArray();
        return world with { Entities = entities with { Trees = trees } };
    }

    private void ApplyTreeUpdates(ImmutableArray<TreeState> trees)
    {
        var growth = ImmutableArray.CreateBuilder<TreeChange>();
        var fruit = ImmutableArray.CreateBuilder<TreeChange>();
        foreach (var tree in trees)
        {
            var key = (tree.LocationId, tree.Position);
            var before = _trees[key];
            if (before == tree) continue;
            _trees[key] = tree;
            if (tree.Tap != null) Broadcast(Emit(new TapperChanged(new(before, tree))));
            if (before.Stage != tree.Stage) growth.Add(new(before, tree));
            if (before.Fruit != tree.Fruit) fruit.Add(new(before, tree));
        }
        if (growth.Count > 0) Broadcast(Emit(new TreeGrowthAdvanced(_calendar.DayId, growth.ToImmutable())));
        if (fruit.Count > 0) Broadcast(Emit(new FruitProduced(_calendar.DayId, fruit.ToImmutable())));
    }
}
