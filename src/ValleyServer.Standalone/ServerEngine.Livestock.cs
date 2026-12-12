using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly Dictionary<Guid, AnimalState> _animals;
    private readonly Dictionary<Guid, AnimalPresence> _animalPositions = [];

    private ImmutableArray<AnimalPresence> AnimalPositions() => _animalPositions.Values.OrderBy(p => p.AnimalId).ToImmutableArray();
    private AnimalPresence InBarn(AnimalState a) => new(a.Id, _buildings[a.HomeId].RoomId!, new(2, 2), Guid.NewGuid());

    private void PositionAnimal(AnimalPresence after)
    {
        _animalPositions.TryGetValue(after.AnimalId, out var before);
        _animalPositions[after.AnimalId] = after;
        Broadcast(Emit(new AnimalPositionChanged(before, after)));
    }

    private bool OutsideBarn(Guid homeId) => _animals.Values.Any(a => a.HomeId == homeId && _animalPositions[a.Id].LocationId == "Farm");

    public Task<CommandResult> MoveAnimalAsync(MoveAnimal c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_animalPositions.TryGetValue(c.AnimalId, out var before) || before.Token != c.ExpectedToken)
            return Reject(ErrorCode.StaleEntity);
        var home = _buildings[_animals[c.AnimalId].HomeId];
        if (c.LocationId == "Farm")
        {
            if (!home.AnimalDoorOpen) return Reject(ErrorCode.InvalidPhase);
            if (Math.Abs(c.Position.X - home.Entrance.X) > 6 || Math.Abs(c.Position.Y - home.Entrance.Y) > 6
                || _walls.Contains(TileOf(c.Position)) || _fences.Contains(TileOf(c.Position))) return Reject(ErrorCode.PositionBlocked);
        }
        else if (c.LocationId != home.RoomId) return Reject(ErrorCode.InvalidLocation);
        if (!_locations[c.LocationId].Contains(c.Position)) return Reject(ErrorCode.InvalidPayload);
        if (before.LocationId == c.LocationId && before.Position == c.Position) return NoChange();
        PositionAnimal(new(c.AnimalId, c.LocationId, c.Position, Guid.NewGuid()));
        return Applied();
    });

    private bool BarnFull(BuildingState b) => _animals.Values.Count(a => a.HomeId == b.Id) >= b.Level * 2;

    private void AddAnimal(AnimalState animal, ServerEvent fact)
    {
        _animals.Add(animal.Id, animal);
        Broadcast(Emit(fact));
        PositionAnimal(InBarn(animal));
    }

    private CommandResult ConsumeResource(long id, int slot, long expected, string itemId, int count, string source, out Guid flowId)
    {
        flowId = Guid.NewGuid();
        var bag = _inventories[InventoryModel.BackpackId(id)];
        if (bag.Version != expected) return Reject(ErrorCode.StaleInventory);
        if (slot < 0 || slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (bag.Slots[slot] is not { Instance: null } stack || stack.DefinitionId != itemId || stack.Quantity < count
            || !InventoryModel.SupportsResource(_itemDefinitions[itemId], count)) return Reject(ErrorCode.InsufficientItems);
        return ApplyItemFlow(ItemFlowKind.Consume, flowId, bag.Id, slot, stack with { Quantity = count }, expected, source);
    }

    private CommandResult PopulateBarn(long player, BuildingState barn, BuildingCommand command)
    {
        if (barn.Kind != BuildingKind.Barn) return Reject(ErrorCode.InvalidObject);
        if (BarnFull(barn)) return Reject(ErrorCode.CapacityExceeded);
        var kind = command is BuyAnimal buy ? buy.Kind : AnimalKind.Hen;
        if (!AnimalState.Available(kind, _itemDefinitions)) return Reject(ErrorCode.InvalidPayload);
        var animal = new AnimalState(Guid.NewGuid(), kind, barn.Id, _calendar.DayId, _calendar.DayId);
        if (command is HatchAnimal hatch)
        {
            var result = ConsumeResource(player, hatch.EggSlot, hatch.ExpectedBackpackVersion, "egg", 1, "hatch", out var id);
            if (result.Kind != ResultKind.Applied) return result;
            AddAnimal(animal, new AnimalHatched(player, animal, id));
        }
        else
        {
            if (command is not BuyAnimal purchase || purchase.ExpectedWalletVersion != _wallet.Version) return Reject(ErrorCode.StaleEntity);
            int price = AnimalState.Price(kind);
            var error = _wallet.Plan(player, CurrencyKind.Gold, -price, out var wallet);
            if (error != ErrorCode.None) return Reject(error);
            _revision++;
            CommitWallet(wallet, "livestock");
            AddAnimal(animal, new AnimalPurchased(player, animal, price, wallet.Version));
        }
        return Applied();
    }

    public Task<CommandResult> RegisterAnimalBirthAsync(RegisterAnimalBirth c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_animals.TryGetValue(c.ParentId, out var parent) || parent.Version != c.ExpectedVersion || _calendar.DayId != c.ExpectedDayId)
            return Reject(ErrorCode.StaleEntity);
        if (parent.Kind != AnimalKind.Cow || !parent.Adult || !parent.Fed || parent.GaveBirth) return Reject(ErrorCode.InvalidPhase);
        if (BarnFull(_buildings[parent.HomeId])) return Reject(ErrorCode.CapacityExceeded);
        var next = parent with { GaveBirth = true, Version = parent.Version + 1 };
        var calf = new AnimalState(Guid.NewGuid(), parent.Kind, parent.HomeId, _calendar.DayId, _calendar.DayId);
        _animals[parent.Id] = next;
        _revision++;
        Broadcast(Emit(new AnimalStateChanged(parent, next, "birth")));
        AddAnimal(calf, new AnimalBorn(parent.Id, calf));
        return Applied();
    });

    public Task<CommandResult> RemoveAnimalAsync(RemoveAnimal c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_animals.TryGetValue(c.AnimalId, out var animal) || animal.Version != c.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        if (!ItemFlowModel.ValidReference(c.Reason)) return Reject(ErrorCode.InvalidPayload);
        if (animal.Produce != null) return Reject(ErrorCode.ContainerNotEmpty);
        _animals.Remove(animal.Id);
        _animalPositions.Remove(animal.Id);
        _revision++;
        Broadcast(Emit(new AnimalRemoved(animal, c.Reason)));
        return Applied();
    });

    private CommandResult TendAnimal(AnimalCommand c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (!_animals.TryGetValue(c.AnimalId, out var current) || current.Version != c.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        var presence = _animalPositions[current.Id];
        if (presence.LocationId != actor.LocationId || !CanReachPosition(actor, presence.Position)) return Reject(ErrorCode.OutOfReach);
        if (_locks.TryGetValue(BuildingLock(current.HomeId), out var lease) && lease.SessionId != actor.SessionId)
            return Reject(ErrorCode.ResourceBusy);
        long id = actor.PlayerId;
        var next = current with { Version = current.Version + 1 };
        ServerEvent fact;
        switch (c)
        {
            case FeedAnimal feed:
                if (current.Fed) return Reject(ErrorCode.InvalidPhase);
                var consumed = ConsumeResource(id, feed.SourceSlot, feed.ExpectedBackpackVersion, "fiber", 1, "feed", out var costId);
                if (consumed.Kind != ResultKind.Applied) return consumed;
                next = next with { Fed = true };
                fact = new AnimalFed(id, next, costId);
                break;
            case PetAnimal:
                if (current.Petted) return NoChange();
                next = next with { Petted = true, Friendship = Math.Min(100, current.Friendship + 5) };
                _revision++;
                fact = new AnimalPetted(id, next);
                break;
            case CollectAnimalProduce collect:
                if (current.Produce is not { } product) return Reject(ErrorCode.InvalidPhase);
                var grantId = Guid.NewGuid();
                var result = ApplyItemFlow(ItemFlowKind.Grant, grantId, InventoryModel.BackpackId(id),
                    collect.TargetSlot, product.Item, collect.ExpectedBackpackVersion, "animal:produce");
                if (result.Kind != ResultKind.Applied) return result;
                next = next with { Produce = null };
                fact = new AnimalProduceCollected(id, next, product, grantId);
                break;
            case ChangeAnimalHome move:
                if (!_buildings.TryGetValue(move.NewHomeId, out var home) || move.ExpectedHomeVersion != home.Version)
                    return Reject(ErrorCode.StaleEntity);
                if (home.Id == current.HomeId) return NoChange();
                if (home.Kind != BuildingKind.Barn || home.Level == 0) return Reject(ErrorCode.InvalidObject);
                if (home.Project != null || _locks.ContainsKey(BuildingLock(home.Id))) return Reject(ErrorCode.ResourceBusy);
                if (BarnFull(home)) return Reject(ErrorCode.CapacityExceeded);
                next = next with { HomeId = home.Id };
                _revision++;
                fact = new AnimalHomeChanged(id, current, next);
                break;
            case SellAnimal sell:
                if (sell.ExpectedWalletVersion != _wallet.Version) return Reject(ErrorCode.StaleEntity);
                if (current.Produce != null) return Reject(ErrorCode.ContainerNotEmpty);
                int price = AnimalState.Price(current.Kind) / 2 + (current.Adult ? 10 : 0);
                if (price > AvailableGoldCapacity) return Reject(ErrorCode.CapacityExceeded);
                error = _wallet.Plan(id, CurrencyKind.Gold, price, out var wallet);
                if (error != ErrorCode.None) return Reject(error);
                _animals.Remove(current.Id);
                _animalPositions.Remove(current.Id);
                _revision++;
                CommitWallet(wallet, "animal:sale");
                Broadcast(Emit(new AnimalSold(id, current, price, wallet.Version)));
                return Applied();
            default: return Reject(ErrorCode.InvalidPayload);
        }
        _animals[current.Id] = next;
        Broadcast(Emit(fact));
        if (current.HomeId != next.HomeId) PositionAnimal(InBarn(next));
        return Applied();
    }

    private void PublishLivestock(WorldSnapshot draft)
    {
        foreach (var next in draft.Entities!.Animals)
        {
            var before = _animals[next.Id];
            _animals[next.Id] = next;
            Broadcast(Emit(new AnimalStateChanged(before, next, "overnight")));
            if (before.Produce == null && next.Produce is { } product)
                Broadcast(Emit(new AnimalProduceCreated(next.Id, product, next.Version)));
            var p = _animalPositions[next.Id];
            if (p.LocationId != _buildings[next.HomeId].RoomId || p.Position != new Position(2, 2)) PositionAnimal(InBarn(next));
        }
    }
}
