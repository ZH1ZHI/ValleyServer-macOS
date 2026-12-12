using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private ImmutableSortedSet<long> _retiredPlayers;

    private ErrorCode CheckWorldWrite(long? expectedRevision = null)
    {
        if (_phase == WorldPhase.Stopping) return ErrorCode.ServerStopping;
        if (_phase != WorldPhase.Running || _revision == long.MaxValue) return ErrorCode.InvalidPhase;
        return expectedRevision.HasValue && expectedRevision != _revision ? ErrorCode.StaleEntity : ErrorCode.None;
    }

    private ErrorCode CheckActor(Guid session, long epoch, out OnlinePlayer actor)
    {
        if (!TryPlayer(session, out actor)) return ErrorCode.InvalidSession;
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return error;
        if (actor.Power != null || actor.Sleep != SleepState.Awake || _players[actor.PlayerId].Passout != null)
            return ErrorCode.InvalidPhase;
        return actor.MovementEpoch == epoch ? ErrorCode.None : ErrorCode.StaleUpdate;
    }

    private ErrorCode CheckBed(long id, string home, Position bed)
    {
        if (string.IsNullOrWhiteSpace(home) || !_locations.TryGetValue(home, out var location)) return ErrorCode.InvalidLocation;
        if (home != "Cabin")
        {
            if (location.BuildingId is not Guid building || _buildings[building].Kind != BuildingKind.House)
                return ErrorCode.InvalidLocation;
            if (_players.Values.Any(p => p.Id != id && p.HomeLocationId == home)) return ErrorCode.LocationBusy;
        }
        if (!location.Contains(bed) || TileOf(bed) != bed) return ErrorCode.InvalidPayload;
        if (_occupancy.Contains((home, bed)) || _players.Values.Any(p => p.Id != id && p.HomeLocationId == home
            && p.BedPosition == bed)) return ErrorCode.PositionBlocked;
        return ErrorCode.None;
    }

    public Task<CommandResult> CreatePlayerAsync(CreatePlayer command) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite(command.ExpectedRevision);
        if (error != ErrorCode.None) return Reject(error);
        long id = command.PlayerId;
        if (id <= 0 || !PlayerRoster.ValidName(command.Name)) return Reject(ErrorCode.InvalidPayload);
        var bag = InventoryModel.EmptyInventory(InventoryModel.BackpackId(id));
        if (_players.ContainsKey(id) || _retiredPlayers.Contains(id) || _inventories.ContainsKey(bag.Id)
            || _itemFlows.Any(f => f.Change.InventoryId == bag.Id)) return Reject(ErrorCode.RoleUnavailable);
        error = CheckBed(id, command.Home, command.Bed);
        if (error != ErrorCode.None) return Reject(error);
        var player = PlayerRoster.New(id, command.Name, command.Home, command.Bed);
        _players.Add(id, player);
        _inventories.Add(bag.Id, bag);
        _revision++;
        Broadcast(Emit(new PlayerCreated(player, bag)));
        return Applied();
    });

    public Task<CommandResult> CustomizePlayerAsync(CustomizePlayer command) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_players.TryGetValue(command.PlayerId, out var player)) return Reject(ErrorCode.RoleUnavailable);
        if (player.ProfileVersion != command.ExpectedProfileVersion) return Reject(ErrorCode.StaleEntity);
        if (!PlayerRoster.ValidName(command.Name) || command.ColorRgb is < 0 or > 0xFFFFFF) return Reject(ErrorCode.InvalidPayload);
        if (player.Name == command.Name && player.ColorRgb == command.ColorRgb) return NoChange();
        var next = player with { Name = command.Name, ColorRgb = command.ColorRgb, ProfileVersion = player.ProfileVersion + 1 };
        if (_claims.TryGetValue(player.Id, out var pending) && !_online.ContainsKey(player.Id))
            Leave(pending, "profile changed");
        _players[player.Id] = next;
        _revision++;
        Broadcast(Emit(new PlayerCustomizationChanged(player.Id, player.Name, player.ColorRgb, next.Name, next.ColorRgb, next.ProfileVersion)));
        return Applied();
    });

    public Task<CommandResult> AssignCabinAsync(AssignCabin command) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_players.TryGetValue(command.PlayerId, out var player)) return Reject(ErrorCode.RoleUnavailable);
        if (player.ProfileVersion != command.ExpectedProfileVersion) return Reject(ErrorCode.StaleEntity);
        if (player.HomeLocationId == command.Home && player.BedPosition == command.Bed) return NoChange();
        bool online = _online.TryGetValue(player.Id, out var actor);
        if (player.Passout != null || (online && actor!.Sleep != SleepState.Awake)) return Reject(ErrorCode.InvalidPhase);
        error = CheckBed(player.Id, command.Home, command.Bed);
        if (error != ErrorCode.None) return Reject(error);
        bool move = !online && player.ResumeLocationId == player.HomeLocationId;
        var next = player with
        {
            HomeLocationId = command.Home, BedPosition = command.Bed, ProfileVersion = player.ProfileVersion + 1,
            ResumeLocationId = move ? command.Home : player.ResumeLocationId, ResumePosition = move ? command.Bed : player.ResumePosition
        };
        if (_claims.TryGetValue(player.Id, out var pending) && !_online.ContainsKey(player.Id))
            Leave(pending, "profile changed");
        _players[player.Id] = next;
        _revision++;
        Broadcast(Emit(new CabinAssigned(player.Id, player.HomeLocationId, player.BedPosition!.Value, next.HomeLocationId,
            command.Bed, next.ProfileVersion, move)));
        return Applied();
    });

    // Plan the whole transfer on an immutable copy before disconnecting anyone.
    private InventoryState? FitItems(InventoryState bag, IEnumerable<ItemStack> incoming, int visibleSlots = int.MaxValue)
    {
        var slots = bag.Slots.ToBuilder();
        int limit = Math.Min(slots.Count, visibleSlots);
        bool changed = false;
        foreach (var stack in incoming)
        {
            int remaining = stack.Quantity, capacity = _itemDefinitions[stack.DefinitionId].MaxStack;
            for (int i = 0; i < limit && remaining > 0; i++)
            {
                if (slots[i] is not { } item || item.DefinitionId != stack.DefinitionId || item.Quality != stack.Quality) continue;
                int added = Math.Min(remaining, capacity - item.Quantity);
                if (added == 0) continue;
                slots[i] = item with { Quantity = item.Quantity + added };
                remaining -= added;
            }
            if (remaining > 0)
            {
                int empty = slots.IndexOf(null);
                if (empty < 0 || empty >= limit) return null;
                slots[empty] = stack with { Quantity = remaining };
            }
            changed = true;
        }
        if (!changed) return bag;
        return bag.Version == long.MaxValue ? null : bag with { Version = bag.Version + 1, Slots = slots.ToImmutable() };
    }

    public Task<CommandResult> DeletePlayerAsync(DeletePlayer command) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite(command.ExpectedRevision);
        if (error != ErrorCode.None) return Reject(error);
        long id = command.PlayerId, recipient = command.BeneficiaryId;
        if (!_players.TryGetValue(id, out var player) || id == recipient || !_players.ContainsKey(recipient))
            return Reject(ErrorCode.RoleUnavailable);
        if (_bonds.Any(b => b.Involves(id) && b.Status != RelationshipStatus.Friends)) return Reject(ErrorCode.ResourceBusy);
        if (player.Children.Length + _players[recipient].Children.Length > 2) return Reject(ErrorCode.CapacityExceeded);
        if (player.Mail.Any(m => m.Attachment != null && m.Receipt == null) || player.Quests.Any(q => q.Stage == QuestStage.Completed))
            return Reject(ErrorCode.ResourceBusy);
        if (player.Passout != null || player.Upgrade != null || player.Lost != null || _shipping.Pending.Any(x => x.PlayerId == id)
            || _objects.Values.Any(o => o.Machine?.Batch?.PlayerId == id)) return Reject(ErrorCode.ResourceBusy);
        if (_online.ContainsKey(id) && _revision >= long.MaxValue - 1) return Reject(ErrorCode.InvalidPhase);
        var source = _inventories[InventoryModel.BackpackId(id)];
        var target = _inventories[InventoryModel.BackpackId(recipient)];
        var received = FitItems(target, source.Slots.OfType<ItemStack>().Concat(player.Equipment.OrderBy(p => p.Key).Select(p => p.Value)));
        if (received == null) return Reject(ErrorCode.InventoryFull);
        long gold = _wallet.Gold.GetValueOrDefault(id), vouchers = _wallet.Vouchers.GetValueOrDefault(id);
        long held = _wallet.Vouchers.GetValueOrDefault(recipient);
        if (vouchers > WalletState.Limit - held) return Reject(ErrorCode.CapacityExceeded);
        var wallet = _wallet;
        if (gold > 0 || vouchers > 0) wallet = wallet with
        {
            Gold = gold == 0 ? wallet.Gold : wallet.Gold.Remove(id).SetItem(recipient, wallet.Balance(recipient) + gold),
            Vouchers = vouchers == 0 ? wallet.Vouchers : wallet.Vouchers.Remove(id).SetItem(recipient, held + vouchers),
            Version = wallet.Version + 1
        };

        if (_claims.TryGetValue(id, out var owner)) Leave(owner, "player deleted");
        _bonds = _bonds.RemoveAll(b => b.Involves(id));
        _players[recipient] = _players[recipient] with { Children = _players[recipient].Children.AddRange(player.Children) };
        _players.Remove(id);
        _retiredPlayers = _retiredPlayers.Add(id);
        _inventories.Remove(source.Id);
        _inventories[target.Id] = received;
        _revision++;
        foreach (var drop in _drops.Values.Where(d => d.Claim?.PlayerId == id).OrderBy(d => d.Id, StringComparer.Ordinal).ToArray())
            UpdateClaim(drop, null, DropClaimReason.Released);
        if (player.Horse is { } horse) Broadcast(Emit(new HorseOwnershipChanged(id, null, horse)));
        CommitWallet(wallet, "retirement");
        Broadcast(Emit(new PlayerDeleted(id, player.HomeLocationId, player.BedPosition!.Value, source.Id, recipient, received)));
        return Applied();
    });
}
