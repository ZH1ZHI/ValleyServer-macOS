namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommandResult TendPet(AwakePlayerCommand c, long epoch)
    {
        var error = CheckActor(c.SessionId, epoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        var p = _players[actor.PlayerId];
        var bowl = p.BedPosition!.Value;
        if (actor.LocationId != p.HomeLocationId || !CanReachPosition(actor, bowl)) return Reject(ErrorCode.OutOfReach);
        if (c is AdoptPet adopt)
        {
            if (p.Pet != null) return Reject(ErrorCode.ResourceBusy);
            if (!Enum.IsDefined(adopt.Kind) || !PlayerRoster.ValidName(adopt.Name)) return Reject(ErrorCode.InvalidPayload);
            var pet = new PetState(Guid.NewGuid(), adopt.Kind, adopt.Name, _calendar.DayId);
            _players[p.Id] = p with { Pet = pet };
            _revision++;
            Broadcast(Emit(new PetAdopted(p.Id, pet)));
            return Applied();
        }
        if (c is not FillPetBowl fill || p.Pet is not { } current || current.Id != fill.PetId || current.Version != fill.ExpectedVersion)
            return Reject(ErrorCode.StaleEntity);
        if (current.BowlFull) return NoChange();
        error = CheckTool(c.SessionId, fill.ExpectedBackpackVersion, fill.ExpectedPowerVersion, out _, out var bag, out var tool);
        if (error != ErrorCode.None) return Reject(error);
        if (tool.Instance!.Charge is not int charge) return Reject(ErrorCode.InvalidTool);
        if (charge == 0) return Reject(ErrorCode.InsufficientToolCharge);
        if (bag.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var updated = bag.ReplaceSlot(bag.ActiveSlot!.Value, tool with { Instance = tool.Instance with { Charge = charge - 1 } });
        var full = current with { BowlFull = true, Version = current.Version + 1 };
        _inventories[bag.Id] = updated;
        _players[p.Id] = p with { Pet = full };
        _revision++;
        PublishToolChange(actor, bag, updated, bowl, ToolChargeReason.Used);
        Broadcast(Emit(new PetBowlFilled(p.Id, full, true)));
        return Applied();
    }

    private void PublishPetCare(PlayerRecord before, PlayerRecord after)
    {
        if (before.Pet is not { BowlFull: true } pet || after.Pet is not { BowlFull: false } next) return;
        Broadcast(Emit(new PetBowlFilled(after.Id, next, false)));
        if (pet.Friendship != next.Friendship) Broadcast(Emit(new PetFriendshipChanged(after.Id, pet, next)));
    }

    public Task<CommandResult> AssignHorseAsync(AssignHorse c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite(c.ExpectedRevision);
        if (error != ErrorCode.None) return Reject(error);
        if (!_buildings.TryGetValue(c.StableId, out var stable) || stable.Kind != BuildingKind.Stable || stable.Level == 0)
            return Reject(ErrorCode.InvalidObject);
        if (stable.Project != null || _locks.ContainsKey(BuildingLock(stable.Id))) return Reject(ErrorCode.ResourceBusy);
        var previous = _players.Values.SingleOrDefault(p => p.Horse?.StableId == c.StableId);
        if (previous?.Id == c.PlayerId) return NoChange();
        if (previous != null && _online.GetValueOrDefault(previous.Id)?.MountId != null) return Reject(ErrorCode.ResourceBusy);
        PlayerRecord? owner = null;
        if (c.PlayerId is long id && (!_players.TryGetValue(id, out owner) || owner.Horse != null))
            return Reject(ErrorCode.RoleUnavailable);
        var horse = previous?.Horse ?? new HorseState(Guid.NewGuid(), stable.Id, stable.Entrance);
        if (previous != null) _players[previous.Id] = previous with { Horse = null };
        if (owner != null) _players[owner.Id] = owner with { Horse = horse };
        _revision++;
        Broadcast(Emit(new HorseOwnershipChanged(previous?.Id, owner?.Id, horse)));
        return Applied();
    });

    private CommandResult Mount(MountHorse c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (_players[actor.PlayerId].Horse is not { } horse || horse.Id != c.HorseId) return Reject(ErrorCode.AccessDenied);
        if (horse.Version != c.ExpectedHorseVersion || actor.MountVersion != c.ExpectedMountVersion) return Reject(ErrorCode.StaleEntity);
        if (actor.MountId.HasValue) return NoChange();
        if (actor.LocationId != "Farm" || !CanReachPosition(actor, horse.Position)) return Reject(ErrorCode.OutOfReach);
        if (_locks.Values.Any(l => l.SessionId == c.SessionId)) return Reject(ErrorCode.ResourceBusy);
        _revision++;
        _online[actor.PlayerId] = actor with { MountId = horse.Id, MountVersion = actor.MountVersion + 1 };
        Broadcast(Emit(new PlayerMountChanged(actor.PlayerId, null, horse.Id, actor.MountVersion + 1, "mount")));
        MoveHorse(_online[actor.PlayerId]);
        return Applied();
    }

    private CommandResult Dismount(DismountHorse c)
    {
        if (!TryPlayer(c.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (actor.MountId != c.HorseId || actor.MountVersion != c.ExpectedMountVersion) return Reject(ErrorCode.StaleEntity);
        _revision++;
        ReleaseMount(actor, "dismount");
        return Applied();
    }

    private void ReleaseMount(OnlinePlayer actor, string reason)
    {
        if (actor.MountId == null) return;
        _online[actor.PlayerId] = _online[actor.PlayerId] with { MountId = null, MountVersion = actor.MountVersion + 1 };
        Broadcast(Emit(new PlayerMountChanged(actor.PlayerId, actor.MountId, null, actor.MountVersion + 1, reason)));
    }

    private void MoveHorse(OnlinePlayer actor)
    {
        if (actor.MountId == null) return;
        var owner = _players[actor.PlayerId];
        var horse = owner.Horse!;
        if (horse.Position == actor.Position) return;
        var moved = horse with { Position = actor.Position, Version = horse.Version + 1 };
        _players[owner.Id] = owner with { Horse = moved };
        Broadcast(Emit(new HorseLocationChanged(owner.Id, horse, moved)));
    }
}
