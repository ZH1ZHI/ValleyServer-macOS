namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly HashSet<Position> _fences = [];

    // Most moves stay on one tile or enter its direct neighbor. For a longer
    // step, clip the segment against occupied cells. A corner touch alone
    // doesn't cross the tile, and the destination still uses TileOf.
    private bool CrossesBarrier(Position from, Position to)
    {
        if (_walls.Count == 0 && _fences.Count == 0) return false;
        var end = TileOf(to);
        if (_walls.Contains(end) || _fences.Contains(end)) return true;
        var start = TileOf(from);
        if (Math.Abs(start.X - end.X) + Math.Abs(start.Y - end.Y) <= 1) return false;
        return _walls.Any(Crosses) || _fences.Any(Crosses);

        bool Crosses(Position tile)
        {
            if (tile == start || tile.X < Math.Min(start.X, end.X) || tile.X > Math.Max(start.X, end.X) ||
                tile.Y < Math.Min(start.Y, end.Y) || tile.Y > Math.Max(start.Y, end.Y)) return false;
            double enter = 0, exit = 1;
            Clip(from.X, to.X - from.X, tile.X);
            Clip(from.Y, to.Y - from.Y, tile.Y);
            return enter < exit;

            void Clip(double origin, double delta, double min)
            {
                if (delta == 0) return;
                double a = (min - origin) / delta, b = (min + 1 - origin) / delta;
                enter = Math.Max(enter, Math.Min(a, b));
                exit = Math.Min(exit, Math.Max(a, b));
            }
        }
    }

    private CommandResult EditRoom(AwakePlayerCommand command, long version, long epoch)
    {
        var error = CheckActor(command.SessionId, epoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        var home = _locations[actor.LocationId];
        if (_players[actor.PlayerId].HomeLocationId != home.Id || !FixtureState.Home(home, _buildings.Values))
            return Reject(ErrorCode.AccessDenied);
        if (home.BuildingId is Guid house && (_buildings[house].Project != null
            || _locks.TryGetValue(BuildingLock(house), out var lease) && lease.SessionId != actor.SessionId))
            return Reject(ErrorCode.ResourceBusy);
        var style = home.Style ?? new();
        if (style.Version != version) return Reject(ErrorCode.StaleEntity);
        var next = style with { Version = version + 1 };
        if (command is ChangeDecoration change)
        {
            if (change.Wallpaper is < 0 or > 255 || change.Floor is < 0 or > 255) return Reject(ErrorCode.InvalidPayload);
            if (change.Wallpaper == style.Wallpaper && change.Floor == style.Floor) return NoChange();
            next = next with { Wallpaper = change.Wallpaper, Floor = change.Floor };
            _locations[home.Id] = home with { Style = next };
            _revision++;
            Broadcast(Emit(new RoomDecorationChanged(actor.PlayerId, home.Id, style, next)));
            return Applied();
        }
        if (command is not RenovateHouse renovation) return Reject(ErrorCode.InvalidPayload);
        if (style.Renovated || home.Width > int.MaxValue - 4) return Reject(ErrorCode.CapacityExceeded);
        if (_wallet.Version != renovation.ExpectedWalletVersion) return Reject(ErrorCode.StaleEntity);
        const int price = 80;
        error = _wallet.Plan(actor.PlayerId, CurrencyKind.Gold, -price, out var wallet);
        if (error != ErrorCode.None) return Reject(error);
        var renovated = home with { Width = home.Width + 4, Style = next with { Renovated = true } };
        _locations[home.Id] = renovated;
        _revision++;
        CommitWallet(wallet, "renovation");
        Broadcast(Emit(new HouseRenovated(actor.PlayerId, home, renovated, price)));
        return Applied();
    }

    private bool BedAt(string location, Position position) =>
        _players.Values.Any(p => p.HomeLocationId == location && p.BedPosition == position);

    private bool OccupiedByPlayer(string location, Position position) =>
        location == "Farm" && _players.Values.Any(p => p.Horse is { } h && TileOf(h.Position) == position)
        || _animalPositions.Values.Any(a => a.LocationId == location && TileOf(a.Position) == position)
        || _members[location].Any(id => TileOf(_online[id].Position) == position)
        || _players.Values.Any(p => !_online.ContainsKey(p.Id) && p.ResumeLocationId == location && TileOf(p.ResumePosition) == position);

    private ErrorCode CheckFixturePlacement(OnlinePlayer player, FixtureKind kind, Position position)
    {
        var land = _locations[player.LocationId];
        if (kind == FixtureKind.Furniture)
        {
            if (!FixtureState.Home(land, _buildings.Values)) return ErrorCode.InvalidLocation;
            return BedAt(land.Id, position) ? ErrorCode.PositionBlocked : ErrorCode.None;
        }
        if (land.Id != "Farm") return ErrorCode.InvalidLocation;
        return BuildingState.Suitable(land, position) && !OccupiedByPlayer(land.Id, position)
            ? ErrorCode.None : ErrorCode.PositionBlocked;
    }

    private void PublishBarrier(WorldObjectState? before, WorldObjectState? after, string reason, long? id = null)
    {
        if (before?.Fixture?.Blocks == true) _fences.Remove(before.Position);
        if (after?.Fixture?.Blocks == true) _fences.Add(after.Position);
        if (before == null || after == null || before.Fixture!.Durability != after.Fixture!.Durability)
            Broadcast(Emit(new FenceStateChanged(before, after, reason)));
        if (before != null && after != null && before.Fixture!.Open != after.Fixture!.Open)
            Broadcast(Emit(new GateStateChanged(id, before, after)));
    }

    private void PublishWeathering(WorldSnapshot draft)
    {
        foreach (var obj in draft.Entities!.Objects)
        {
            if (obj.Fixture is not { Kind: FixtureKind.Gate or FixtureKind.Fence }) continue;
            var previous = _objects[obj.Id];
            if (previous == obj) continue;
            _objects[obj.Id] = obj;
            PublishBarrier(previous, obj, "overnight");
        }
    }

    private CommandResult EditFixture(FixtureCommand c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (string.IsNullOrWhiteSpace(c.ObjectId) || !_objects.TryGetValue(c.ObjectId, out var obj)
            || obj.Fixture is not { } f) return Reject(ErrorCode.InvalidObject);
        if (obj.Version != c.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        if (actor.LocationId != obj.LocationId || !CanReachPosition(actor, obj.Position)) return Reject(ErrorCode.OutOfReach);
        if (_locks.ContainsKey(new(ResourceKind.Object, obj.Id))) return Reject(ErrorCode.ResourceBusy);
        var next = obj with { Version = obj.Version + 1 };
        switch (c)
        {
            case MoveFurniture move when f.Kind == FixtureKind.Furniture:
                if (move.Rotation is < 0 or > 3) return Reject(ErrorCode.InvalidPayload);
                if (move.Position == obj.Position && move.Rotation == f.Rotation) return NoChange();
                if (move.Position != obj.Position)
                {
                    error = CheckPlacement(actor, move.Position);
                    if (error != ErrorCode.None) return Reject(error);
                    if (BedAt(obj.LocationId, move.Position)) return Reject(ErrorCode.PositionBlocked);
                    _occupancy.Remove((obj.LocationId, obj.Position));
                    _occupancy.Add((obj.LocationId, move.Position));
                }
                next = next with { Position = move.Position, Fixture = f with { Rotation = move.Rotation } };
                _objects[obj.Id] = next;
                _revision++;
                Broadcast(Emit(new FurnitureMoved(actor.PlayerId, obj, next)));
                return Applied();
            case ToggleGate gate when f.Kind == FixtureKind.Gate:
                if (f.Durability == 0) return Reject(ErrorCode.InvalidPhase);
                if (gate.Open == f.Open) return NoChange();
                if (!gate.Open && OccupiedByPlayer(obj.LocationId, obj.Position)) return Reject(ErrorCode.PositionBlocked);
                next = next with { Fixture = f with { Open = gate.Open } };
                _revision++;
                break;
            case RepairFence repair when f.Kind != FixtureKind.Furniture:
                if (f.Durability == FixtureState.Life) return NoChange();
                if (!f.Open && OccupiedByPlayer(obj.LocationId, obj.Position)) return Reject(ErrorCode.PositionBlocked);
                var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
                if (bag.Version != repair.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
                if (repair.SourceSlot < 0 || repair.SourceSlot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
                if (bag.Slots[repair.SourceSlot] is not { DefinitionId: "wood", Instance: null } wood)
                    return Reject(ErrorCode.InsufficientItems);
                var result = ApplyItemFlow(ItemFlowKind.Consume, Guid.NewGuid(), bag.Id, repair.SourceSlot, wood with { Quantity = 1 },
                    bag.Version, "fence:repair");
                if (result.Kind != ResultKind.Applied) return result;
                next = next with { Fixture = f with { Durability = FixtureState.Life } };
                break;
            default: return Reject(ErrorCode.InvalidObject);
        }
        _objects[obj.Id] = next;
        PublishBarrier(obj, next, c is RepairFence ? "repair" : "gate", actor.PlayerId);
        return Applied();
    }
}
