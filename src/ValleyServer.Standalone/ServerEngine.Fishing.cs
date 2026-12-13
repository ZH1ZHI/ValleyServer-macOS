using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<Guid?> CastRodAsync(Guid session, long epoch, int slot, long backpackVersion, Position tile) =>
        InvokeAsync<Guid?>(() =>
        {
            if (!TryPlayer(session, out var actor) || _inventories[InventoryModel.BackpackId(actor.PlayerId)].ActiveSlot != slot)
                return null;
            var result = Dispatch(new BeginFishing(session, tile, null, backpackVersion, epoch) { UseFishingGround = true });
            return result.Kind == ResultKind.Applied ? _online[actor.PlayerId].Fishing?.Id : null;
        });

    public Task<bool> LandFishAsync(Guid session, long epoch, Guid attempt, int species, int visibleSlots, int size = 0) =>
        InvokeAsync(() =>
        {
            if (!TryPlayer(session, out var actor) || actor.Fishing?.Id != attempt ||
                !FishSpecies.ByNumber.TryGetValue(species, out var fish) || size != 0 && !fish.ValidSize(size)) return false;
            var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
            int slot = FindReceiveSlot(bag, new(fish.ItemId, 1), visibleSlots);
            return slot >= 0 && Dispatch(new ResolveFishingAttempt(session, attempt, slot, epoch) { Species = species, Size = size })
                .Kind == ResultKind.Applied;
        });

    private CommandResult Cast(BeginFishing c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (actor.Fishing != null || _locks.Values.Any(l => l.SessionId == c.SessionId)) return Reject(ErrorCode.ResourceBusy);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != c.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        if (bag.ActiveSlot is not int slot || bag.Slots[slot] is not { DefinitionId: "fishing-rod", Instance: { } rod })
            return Reject(ErrorCode.InvalidTool);
        if (rod.Durability == 0) return Reject(ErrorCode.ToolBroken);
        var location = _locations[actor.LocationId];
        ImmutableArray<int> eligible = default;
        if (c.UseFishingGround)
        {
            if (c.BaitSlot.HasValue || !location.Contains(c.Target) || !FishingGround.WithinCast(actor, c.Target))
                return Reject(ErrorCode.InvalidWaterSource);
            var weather = _conditions.ForLocation(location)!.Today.Kind;
            eligible = FishSpecies.All.Where(f => f.Available(actor.LocationId, _calendar.Season,
                    _calendar.TimeOfDay, weather) && _itemDefinitions.TryGetValue(f.ItemId, out var product) &&
                    InventoryModel.SupportsResource(product, 1)).Select(f => f.Number).ToImmutableArray();
            if (eligible.IsEmpty) return Reject(ErrorCode.InvalidPhase);
        }
        else
        {
            error = CheckTargetTile(actor, c.Target);
            if (error != ErrorCode.None) return Reject(error);
            if (Fishing.Spot(location) != c.Target) return Reject(ErrorCode.InvalidWaterSource);
            if (!_itemDefinitions.TryGetValue(Fishing.Catch(actor.LocationId).DefinitionId, out var fish)
                || !InventoryModel.SupportsResource(fish, 1)) return Reject(ErrorCode.InvalidPayload);
        }
        bool baited = c.BaitSlot.HasValue;
        if (bag.Version >= long.MaxValue - (baited ? 1 : 0)) return Reject(ErrorCode.InvalidPhase);
        var attemptId = Guid.NewGuid();
        if (c.BaitSlot is int bait)
        {
            var result = ConsumeResource(actor.PlayerId, bait, bag.Version, "bait", 1, "fish:bait", out var cost);
            if (result.Kind != ResultKind.Applied) return result;
            Broadcast(Emit(new FishingConsumableChanged(actor.PlayerId, attemptId, cost)));
        }
        long bite = _calendar.Step + (baited || c.UseFishingGround ? 1 : 2);
        // Leave enough time for the stock client to finish its fishing menu.
        var attempt = new FishingAttempt(attemptId, rod.Id, actor.LocationId, c.Target, _inventories[bag.Id].Version,
            bite, bite + (c.UseFishingGround ? 18 : 2), baited, false) { EligibleSpecies = eligible };
        _online[actor.PlayerId] = actor with { Fishing = attempt };
        Broadcast(Emit(new FishingCastStarted(actor.PlayerId, attempt)));
        return Applied();
    }

    private void EndFishing(long playerId, string reason)
    {
        var actor = _online[playerId];
        if (actor.Fishing == null) return;
        _online[playerId] = actor with { Fishing = null };
        Broadcast(Emit(new FishingAttemptEnded(playerId, actor.Fishing.Id, reason)));
    }

    private void AdvanceFishing()
    {
        foreach (var actor in _online.Values.Where(p => p.Fishing != null).OrderBy(p => p.PlayerId).ToArray())
        {
            var attempt = actor.Fishing!;
            if (_calendar.Step >= attempt.EndStep || _calendar.TimeOfDay == 2600) EndFishing(actor.PlayerId, "timeout");
            else if (!attempt.Biting && _calendar.Step >= attempt.BiteStep)
            {
                var biting = attempt with { Biting = true };
                _online[actor.PlayerId] = actor with { Fishing = biting };
                Broadcast(Emit(new FishingBiteTriggered(actor.PlayerId, biting)));
            }
        }
    }

    private CommandResult CancelCast(CancelFishing c)
    {
        if (!TryPlayer(c.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (actor.Fishing?.Id != c.AttemptId) return Reject(ErrorCode.StaleEntity);
        EndFishing(actor.PlayerId, "cancel");
        return Applied();
    }

    private CommandResult Reel(ResolveFishingAttempt c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (actor.Fishing is not { } cast || c.AttemptId != cast.Id) return Reject(ErrorCode.StaleEntity);
        if (!cast.Biting || _calendar.Step >= cast.EndStep) return Reject(ErrorCode.InvalidPhase);
        bool wild = !cast.EligibleSpecies.IsDefault;
        if (cast.LocationId != actor.LocationId || !(wild ? FishingGround.WithinCast(actor, cast.Target) :
            CanReachPosition(actor, cast.Target))) return Reject(ErrorCode.OutOfReach);
        if (wild != c.Species.HasValue || c.Species is int number && !cast.EligibleSpecies.Contains(number))
            return Reject(ErrorCode.InvalidPayload);
        long id = actor.PlayerId;
        var bag = _inventories[InventoryModel.BackpackId(id)];
        if (bag.Version != cast.BackpackVersion || bag.ActiveSlot is not int slot
            || bag.Slots[slot] is not { Instance: { } rod } held || rod.Id != cast.RodId) return Reject(ErrorCode.StaleInventory);
        var fish = c.Species is int species ? new ItemStack(FishSpecies.ByNumber[species].ItemId, 1)
            : Fishing.Catch(cast.LocationId);
        var change = PlanCollection(_players[id], CollectionKind.Caught, fish.DefinitionId, 1, fish.Quality, "fishing", c.Size);
        if (change == null) return Reject(ErrorCode.CapacityExceeded);
        var grant = Guid.NewGuid();
        var result = ApplyItemFlow(ItemFlowKind.Grant, grant, bag.Id, c.TargetSlot, fish, bag.Version, $"fish:{cast.Id:N}");
        if (result.Kind != ResultKind.Applied) return result;
        var updated = _inventories[bag.Id];
        var worn = wild && _options.ReusableFarmTools ? held :
            held with { Instance = rod with { Durability = rod.Durability - 1 } };
        updated = updated with { Slots = updated.Slots.SetItem(slot, worn) };
        _inventories[bag.Id] = updated;
        _players[id] = _players[id] with { Activity = change.State };
        PublishToolChange(actor, bag, updated, cast.Target, ToolChargeReason.Used);
        PublishActivity(change);
        AwardSkill(id, SkillKind.Fishing, 5, "fishing");
        Broadcast(Emit(new FishCaught(id, cast.Id, fish, grant)));
        if (cast.Baited && _wallet.Plan(id, CurrencyKind.Voucher, 1, out var wallet) == ErrorCode.None)
        {
            CommitWallet(wallet, "fishing:treasure");
            Broadcast(Emit(new FishingTreasureGranted(id, cast.Id, 1, wallet.Version)));
        }
        EndFishing(id, "caught");
        return Applied();
    }

    private CommandResult OperatePot(AwakePlayerCommand command, string objectId, int slot, long version, long bagVersion, long epoch)
    {
        var error = CheckActor(command.SessionId, epoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (string.IsNullOrWhiteSpace(objectId) || !_objects.TryGetValue(objectId, out var obj)
            || !_itemDefinitions[obj.ReturnItem.DefinitionId].CrabPot) return Reject(ErrorCode.InvalidObject);
        if (obj.Version != version) return Reject(ErrorCode.StaleEntity);
        if (actor.LocationId != obj.LocationId || !CanReachPosition(actor, obj.Position)) return Reject(ErrorCode.OutOfReach);
        if (_locks.ContainsKey(new(ResourceKind.Object, obj.Id))) return Reject(ErrorCode.ResourceBusy);
        long id = actor.PlayerId;
        var fish = Fishing.Catch(obj.LocationId);
        if (!_itemDefinitions.TryGetValue(fish.DefinitionId, out var product) || !InventoryModel.SupportsResource(product, 1))
            return Reject(ErrorCode.InvalidPayload);
        if (command is BaitCrabPot)
        {
            if (obj.Pot != null) return Reject(ErrorCode.ResourceBusy);
            var cost = ConsumeResource(id, slot, bagVersion, "bait", 1, $"pot:{obj.Id}", out var costId);
            if (cost.Kind != ResultKind.Applied) return cost;
            var baited = obj with { Pot = new(costId, id, _calendar.DayId + 1, false), Version = obj.Version + 1 };
            _objects[obj.Id] = baited;
            Broadcast(Emit(new CrabPotBaited(id, baited)));
            return Applied();
        }
        if (obj.Pot is not { Ready: true } batch) return Reject(ErrorCode.InvalidPhase);
        var change = PlanCollection(_players[id], CollectionKind.Caught, fish.DefinitionId, 1, fish.Quality, "crab-pot");
        if (change == null) return Reject(ErrorCode.CapacityExceeded);
        var grant = Guid.NewGuid();
        var result = ApplyItemFlow(ItemFlowKind.Grant, grant, InventoryModel.BackpackId(id), slot, fish, bagVersion,
            $"pot-output:{batch.BaitCostId:N}", batch.BaitCostId);
        if (result.Kind != ResultKind.Applied) return result;
        var empty = obj with { Pot = null, Version = obj.Version + 1 };
        _objects[obj.Id] = empty;
        _players[id] = _players[id] with { Activity = change.State };
        PublishActivity(change);
        AwardSkill(id, SkillKind.Fishing, 2, "crab-pot");
        Broadcast(Emit(new CrabPotHarvested(id, empty, grant, batch.BaitCostId)));
        return Applied();
    }

    private void PublishCrabPots(WorldSnapshot draft)
    {
        foreach (var obj in draft.Entities!.Objects)
            if (obj.Pot is { Ready: true } && _objects[obj.Id].Pot is { Ready: false })
            {
                _objects[obj.Id] = obj;
                Broadcast(Emit(new CrabPotCatchReady(obj, Fishing.Catch(obj.LocationId))));
            }
    }
}
