using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private sealed record SoilPlan(ImmutableArray<SoilTile> Tiles, ServerEvent Fact, ItemFlowPlan? Flow = null,
        ActivityChange? Collection = null, int RegrowDays = 0);

    private CommandResult ChangeSoil(SoilAction command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        var result = PlanSoil(command, actor, _players[actor.PlayerId], bag, _revision, out var plan);
        if (plan != null) CommitSoil(plan);
        return result;
    }

    private CommandResult PlanSoil(SoilAction command, OnlinePlayer actor, PlayerRecord player, InventoryState bag,
        long revision, out SoilPlan? plan)
    {
        plan = null;
        var (_, target, epoch, version) = command;
        if (_phase != WorldPhase.Running || actor.Power is not null || revision == long.MaxValue)
            return Reject(ErrorCode.InvalidPhase);
        if (actor.MovementEpoch != epoch) return Reject(ErrorCode.StaleUpdate);
        var error = CheckTargetTile(actor, target);
        if (error != ErrorCode.None) return Reject(error);
        var key = (actor.LocationId, target);
        if (!_soil.TryGetValue(key, out var tile)) return Reject(ErrorCode.InvalidSoil);
        if (tile.Version != version) return Reject(ErrorCode.StaleEntity);
        if (tile.Giant != null && command is not HarvestCrop) return Reject(ErrorCode.CropPresent);
        if (command is RemoveCrop)
        {
            if (tile.Crop is null) return Reject(ErrorCode.InvalidCrop);
            var empty = tile with { Version = version + 1, Crop = null };
            plan = new([empty], new CropRemoved(actor.PlayerId, tile, empty));
            return Applied();
        }
        if (command is HarvestCrop harvest) return PlanHarvest(harvest, player, bag, tile, revision, out plan);
        if (command is RemoveFertilizer)
        {
            if (tile.Fertilizer is null) return NoChange();
            var cleared = tile with { Version = version + 1, Fertilizer = null };
            plan = new([cleared], new FertilizerRemoved(actor.PlayerId, FertilizerRemovalReason.Manual, [new(tile, cleared)]));
            return Applied();
        }

        if (command is not SoilItemAction apply) return Reject(ErrorCode.InvalidPayload);
        if (apply is PlantCrop && tile.Crop is not null) return Reject(ErrorCode.CropPresent);
        if (apply is ApplyFertilizer && tile.Fertilizer is not null) return Reject(ErrorCode.AlreadyFertilized);
        if (bag.Version != apply.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        int slot = apply.SourceSlot;
        if (slot < 0 || slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (bag.Slots[slot] is not { } stack) return Reject(ErrorCode.InsufficientItems);
        var definition = _itemDefinitions[stack.DefinitionId];
        var id = Guid.NewGuid();
        SoilTile next;
        string destination;
        if (apply is PlantCrop)
        {
            if (definition.Crop is not { } crop) return Reject(ErrorCode.InvalidSeed);
            if (actor.LocationId != "Greenhouse")
            {
                if (stack.DefinitionId == "seed-802") return Reject(ErrorCode.InvalidLocation);
                if (!crop.InSeason(_calendar.DayId)) return Reject(ErrorCode.OutOfSeason);
            }
            next = tile with { Version = version + 1,
                Crop = new(stack.DefinitionId, SpecialCrop.Pick(stack.DefinitionId, crop.Id, id),
                    actor.PlayerId, id, _calendar.DayId, 0, 0, 0, null) };
            destination = CropState.Destination(tile);
        }
        else if (apply is ApplyFertilizer)
        {
            if (definition.Fertilizer is not { } kind) return Reject(ErrorCode.InvalidFertilizer);
            next = tile with { Version = version + 1,
                Fertilizer = new(stack.DefinitionId, kind, _calendar.DayId, actor.PlayerId, id) };
            destination = FertilizerState.Destination(tile);
        }
        else return Reject(ErrorCode.InvalidPayload);

        var result = PlanItemFlow(ItemFlowKind.Consume, id, bag.Id, slot, stack with { Quantity = 1 }, bag.Version,
            destination, bag, revision, out var cost);
        if (cost != null)
            plan = new([next], apply is PlantCrop ? new CropPlanted(actor.PlayerId, tile, next)
                : new FertilizerApplied(actor.PlayerId, tile, next), cost);
        return result;
    }

    private void CommitSoil(SoilPlan plan)
    {
        if (plan.Flow != null) CommitItemFlow(plan.Flow);
        else _revision++;
        foreach (var tile in plan.Tiles) _soil[(tile.LocationId, tile.Position)] = tile;
        if (plan.Collection is not { } collection)
        {
            Broadcast(Emit(plan.Fact));
            return;
        }

        // A previous harvest may have completed a quest or awarded a level.
        // Merge only the harvested counter and collection entry into live state.
        var stat = collection.Stat;
        var player = _players[stat.PlayerId];
        var entry = collection.Entry!;
        var harvested = player.Activity.Collections.GetValueOrDefault(entry.Category,
            ImmutableDictionary<string, CollectionEntry>.Empty);
        var activity = player.Activity with
        {
            Stats = player.Activity.Stats.SetItem(stat.Stat, stat.After),
            Collections = player.Activity.Collections.SetItem(entry.Category, harvested.SetItem(entry.ItemId, entry.After))
        };
        _players[player.Id] = player with { Activity = activity };
        Broadcast(Emit(plan.Fact));
        if (plan.RegrowDays > 0) Broadcast(Emit(new CropRegrowthStarted(player.Id, plan.Tiles[0], plan.RegrowDays)));
        PublishActivity(collection);
        AwardSkill(player.Id, SkillKind.Farming, plan.RegrowDays > 0 ? 9 : 8, stat.Source);
    }
}
