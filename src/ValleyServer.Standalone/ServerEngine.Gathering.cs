namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> GenerateForageAsync(GenerateForage command) => InvokeAsync(() =>
        command.Kind is ResourceNodeKind.Forage or ResourceNodeKind.ArtifactSpot
            ? AddResource(command.LocationId, command.Target, command.Kind, command.ExpectedWorldRevision)
            : Reject(ErrorCode.InvalidPayload));

    // Resolve the reward and destination from live state in the same engine turn.
    // The transport supplies a tile and a revision, never an item or quantity.
    public Task<bool> CollectForageAtAsync(Guid sessionId, long epoch, string location, Position tile,
        long nodeVersion, int visibleSlots) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var actor) || actor.LocationId != location || actor.MovementEpoch != epoch ||
            !_resources.TryGetValue((location, tile), out var node) || node.Kind != ResourceNodeKind.Forage ||
            node.Version != nodeVersion) return false;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        int slot = FindReceiveSlot(bag, _locations[location].ForageAt(tile).Reward, visibleSlots);
        return slot >= 0 && Dispatch(new CollectForage(sessionId, tile, slot, bag.Version, epoch, nodeVersion))
            .Kind == ResultKind.Applied;
    });

    private CommandResult Gather(GatherCommand command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running || actor.Power != null || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        if (actor.MovementEpoch != command.ExpectedMovementEpoch) return Reject(ErrorCode.StaleUpdate);
        var error = CheckTargetTile(actor, command.Target);
        if (error != ErrorCode.None) return Reject(error);
        var player = _players[actor.PlayerId];
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        var key = (actor.LocationId, command.Target);
        var searches = player.Searches;
        bool seasonal = false;
        var id = Guid.NewGuid();
        string source;
        ItemStack reward;
        ResourceNode? node = null;
        int experience = 0;
        if (command is CollectForage forage)
        {
            if (!_resources.TryGetValue(key, out node) || node.Kind != ResourceNodeKind.Forage) return Reject(ErrorCode.InvalidResource);
            if (forage.ExpectedNodeVersion != node.Version) return Reject(ErrorCode.StaleEntity);
            source = FormattableString.Invariant($"forage:{node.LocationId}:{node.Position.X}:{node.Position.Y}");
            var site = _locations[node.LocationId].ForageAt(node.Position);
            seasonal = site.Season.HasValue;
            reward = site.Reward;
            experience = site.ForagingExperience;
        }
        else
        {
            bool pan = command is PanForResources;
            if (command is not (PanForResources or SearchGarbageCan)) return Reject(ErrorCode.InvalidPayload);
            long day = command is PanForResources p ? p.ExpectedDayId : ((SearchGarbageCan)command).ExpectedDayId;
            if (day != _calendar.DayId) return Reject(ErrorCode.StaleEntity);
            searches ??= new(day);
            if (pan)
            {
                if (_locations[actor.LocationId].WaterSource != command.Target) return Reject(ErrorCode.InvalidWaterSource);
                if (searches.PanningGrantId.HasValue) return NoChange();
                searches = searches with { PanningGrantId = id };
            }
            else
            {
                if (actor.LocationId != "Town" || command.Target != new Position(2, 3)) return Reject(ErrorCode.InvalidResource);
                if (searches.GarbageGrantId.HasValue) return NoChange();
                searches = searches with { GarbageGrantId = id };
            }
            source = DailySearches.Source(pan, day);
            reward = new(pan ? "ore" : "wood", 1);
        }
        if (!_itemDefinitions.TryGetValue(reward.DefinitionId, out var item) || !ForageSite.ValidReward(item, reward, seasonal))
            return Reject(ErrorCode.InvalidResource);
        var activity = PlanCollection(player, CollectionKind.Found, reward.DefinitionId, reward.Quantity, reward.Quality, source);
        if (activity is null) return Reject(ErrorCode.CapacityExceeded);
        var result = ApplyItemFlow(ItemFlowKind.Grant, id, bag.Id, command.TargetSlot, reward, bag.Version, source);
        if (result.Kind != ResultKind.Applied) return result;
        _players[player.Id] = player with { Searches = searches, Activity = activity.State };
        if (node != null)
        {
            _resources.Remove(key);
            _occupancy.Remove(key);
            Broadcast(Emit(new ForageCollected(actor.PlayerId, node, reward, id)));
            if (experience > 0) AwardSkill(actor.PlayerId, SkillKind.Foraging, experience, source);
        }
        else
            Broadcast(Emit(command is PanForResources
                ? new PanningCompleted(actor.PlayerId, actor.LocationId, command.Target, searches!, reward)
                : new GarbageCanSearched(actor.PlayerId, actor.LocationId, command.Target, searches!, reward)));
        PublishActivity(activity);
        return result;
    }
}
