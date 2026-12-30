using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly Dictionary<Guid, BuildingState> _buildings;
    private readonly HashSet<Position> _walls = [];

    private static ResourceKey BuildingLock(Guid id) => new(ResourceKind.Building, id.ToString("N"));

    public static bool NearBuilding(OnlinePlayer actor, BuildingState b) =>
        actor.LocationId == "Farm" && b.Site().Any(p => CanReachPosition(actor, p));

    private void ReserveSite(BuildingState b, bool reserve)
    {
        foreach (var tile in b.Site())
        {
            if (reserve)
            {
                _occupancy.Add(("Farm", tile));
                if (tile != b.Entrance) _walls.Add(tile);
            }
            else
            {
                _occupancy.Remove(("Farm", tile));
                _walls.Remove(tile);
            }
        }
    }

    private bool SiteFree(BuildingState building, BuildingState? previous = null)
    {
        if (!_locations.TryGetValue("Farm", out var farm)) return false;
        var old = previous?.Site().ToHashSet();
        foreach (var tile in building.Site())
        {
            if (!BuildingState.Suitable(farm, tile) || (_occupancy.Contains(("Farm", tile)) && old?.Contains(tile) != true)
                || _players.Values.Any(p => p.Horse is { } h && TileOf(h.Position) == tile)
                || _animalPositions.Values.Any(a => a.LocationId == "Farm" && TileOf(a.Position) == tile)
                || _members["Farm"].Any(id => TileOf(_online[id].Position) == tile)
                || _players.Values.Any(p => (!_online.ContainsKey(p.Id) && p.ResumeLocationId == "Farm"
                        && TileOf(p.ResumePosition) == tile) || p.HomeLocationId == "Farm" && p.BedPosition == tile)
                || _drops.Values.Any(d => d.LocationId == "Farm" && TileOf(d.Position) == tile)) return false;
        }
        return true;
    }

    private CommandResult Build(StartBuildingConstruction c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (!Enum.IsDefined(c.Kind) || !c.Origin.IsFinite || TileOf(c.Origin) != c.Origin) return Reject(ErrorCode.InvalidPayload);
        if (_wallet.Version != c.ExpectedWalletVersion) return Reject(ErrorCode.StaleEntity);
        var cost = Ranch.Next(c.Kind, 0);
        int price = cost?.Gold ?? BuildingPlan.For(c.Kind).Price;
        var b = new BuildingState(Guid.NewGuid(), c.Kind, c.Origin, 0, 0, new(_calendar.DayId, price, cost?.Nights ?? 2));
        if (cost == null && !NearBuilding(actor, b)) return Reject(ErrorCode.OutOfReach);
        if (!SiteFree(b)) return Reject(ErrorCode.PositionBlocked);
        error = _wallet.Plan(actor.PlayerId, CurrencyKind.Gold, -price, out var wallet);
        if (error != ErrorCode.None) return Reject(error);
        if (cost != null)
        {
            error = PrepareRanch(actor, b, cost, c.ExpectedBackpackVersion, c.VisibleSlots);
            if (error != ErrorCode.None) return Reject(error);
        }
        _buildings.Add(b.Id, b);
        ReserveSite(b, true);
        _revision++;
        CommitWallet(wallet, "construction");
        Broadcast(Emit(new BuildingConstructionStarted(actor.PlayerId, b, wallet.Version)));
        return Applied();
    }

    private ErrorCode CheckBuilding(OnlinePlayer actor, Guid id, long version, out BuildingState building, bool checkRanchSeparately)
    {
        if (!_buildings.TryGetValue(id, out building!) || building.Version != version) return ErrorCode.StaleEntity;
        if (!(checkRanchSeparately && building.IsRanch) && !NearBuilding(actor, building)) return ErrorCode.OutOfReach;
        if (building.Project != null || (_locks.TryGetValue(BuildingLock(id), out var lease) && lease.SessionId != actor.SessionId))
            return ErrorCode.ResourceBusy;
        return ErrorCode.None;
    }

    private CommandResult ManageBuilding(BuildingCommand c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        error = CheckBuilding(actor, c.BuildingId, c.ExpectedVersion, out var b, c is UpgradeBuilding or BuyAnimal or HatchAnimal);
        if (error != ErrorCode.None) return Reject(error);
        long id = actor.PlayerId;
        var next = b with { Version = b.Version + 1 };
        var wallet = _wallet;
        ServerEvent fact;
        switch (c)
        {
            case PondCommand pond:
                return ManagePond(id, b, pond);
            case HatchAnimal egg when b.IsRanch:
                return Incubate(actor, b, egg);
            case BuyAnimal or HatchAnimal:
                return PopulateBarn(id, b, c);
            case SetAnimalDoor door:
                if (!b.IsRanch && b.Kind != BuildingKind.Barn) return Reject(ErrorCode.InvalidObject);
                if (b.AnimalDoorOpen == door.Open) return NoChange();
                if (!door.Open && OutsideBarn(b.Id)) return Reject(ErrorCode.ResourceBusy);
                next = next with { AnimalDoorOpen = door.Open };
                fact = new AnimalDoorChanged(id, new(b, next));
                break;
            case UpgradeBuilding upgrade:
                if (upgrade.ExpectedWalletVersion != _wallet.Version) return Reject(ErrorCode.StaleEntity);
                if (b.Level >= b.MaxLevel) return Reject(ErrorCode.CapacityExceeded);
                var cost = Ranch.Next(b.Kind, b.Level);
                int price = cost?.Gold ?? b.Plan.Price * (b.Level + 1);
                error = _wallet.Plan(id, CurrencyKind.Gold, -price, out wallet);
                if (error != ErrorCode.None) return Reject(error);
                if (cost != null)
                {
                    error = PrepareRanch(actor, b, cost, upgrade.ExpectedBackpackVersion, upgrade.VisibleSlots);
                    if (error != ErrorCode.None) return Reject(error);
                }
                next = next with { Project = new(_calendar.DayId, price, cost?.Nights ?? 1) };
                fact = new BuildingUpgradeStarted(id, new(b, next), wallet.Version);
                break;
            case ChangeBuildingAppearance appearance:
                if (appearance.ColorRgb is < 0 or > 0xFFFFFF) return Reject(ErrorCode.InvalidPayload);
                if (appearance.ColorRgb == b.ColorRgb) return NoChange();
                next = next with { ColorRgb = appearance.ColorRgb };
                fact = new BuildingAppearanceChanged(id, new(b, next));
                break;
            case MoveBuilding move:
                if (OutsideBarn(b.Id)) return Reject(ErrorCode.ResourceBusy);
                if (move.Origin == b.Origin) return NoChange();
                if (_locks.ContainsKey(BuildingLock(b.Id))) return Reject(ErrorCode.ResourceBusy);
                if (b.RoomId is { } room && IsActive(room)) return Reject(ErrorCode.LocationBusy);
                next = next with { Origin = move.Origin };
                if (!SiteFree(next, b)) return Reject(ErrorCode.PositionBlocked);
                ReserveSite(b, false);
                ReserveSite(next, true);
                fact = new BuildingMoved(id, new(b, next));
                break;
            case DemolishBuilding:
                if (b.Pond != null || b.Incubator != null) return Reject(ErrorCode.ContainerNotEmpty);
                if (_players.Values.Any(p => p.Horse?.StableId == b.Id)) return Reject(ErrorCode.ResourceBusy);
                if (_animals.Values.Any(a => a.HomeId == b.Id)) return Reject(ErrorCode.ResourceBusy);
                if (_locks.ContainsKey(BuildingLock(b.Id))) return Reject(ErrorCode.ResourceBusy);
                if (b.RoomId is { } interior && LocationInUse(interior)) return Reject(ErrorCode.LocationBusy);
                _buildings.Remove(b.Id);
                ReserveSite(b, false);
                _revision++;
                if (b.RoomId != null) RemoveLocation(_locations[b.RoomId]);
                Broadcast(Emit(new BuildingDemolished(id, b)));
                return Applied();
            default: return Reject(ErrorCode.InvalidPayload);
        }
        _buildings[b.Id] = next;
        _revision++;
        CommitWallet(wallet, "building-upgrade");
        Broadcast(Emit(fact));
        return Applied();
    }

    private void PublishConstruction(WorldSnapshot draft)
    {
        foreach (var room in draft.Locations.Where(l => l.BuildingId != null && !_locations.ContainsKey(l.Id)))
        {
            _locations.Add(room.Id, room);
            _members.Add(room.Id, []);
            Broadcast(Emit(new LocationCreated(room)));
        }
        foreach (var next in draft.Entities!.Buildings)
        {
            var before = _buildings[next.Id];
            if (next == before) continue;
            _buildings[next.Id] = next;
            if (next.IsRanch && next.RoomId is { } room && next.Level != before.Level)
                _locations[room] = next.Room();
            var change = new BuildingChange(before, next);
            if (before.Pond != next.Pond)
            {
                if (before.Pond?.Count != next.Pond?.Count)
                    Broadcast(Emit(new FishPondStockChanged(change, "overnight", null, null)));
                if (before.Pond?.Produce == null && next.Pond?.Produce is { } product)
                    Broadcast(Emit(new FishPondProduced(next.Id, product, next.Version)));
                continue;
            }
            ServerEvent fact = next.Project != null ? new BuildingConstructionAdvanced(change)
                : before.Level == 0 ? new BuildingConstructionCompleted(change) : new BuildingUpgradeCompleted(change);
            Broadcast(Emit(fact));
        }
    }
}
