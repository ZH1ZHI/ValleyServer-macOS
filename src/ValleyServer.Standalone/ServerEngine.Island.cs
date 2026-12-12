namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private IslandState _island;

    public Task<CommandResult> RecordWalnutAsync(RecordWalnut c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_online.TryGetValue(c.PlayerId, out var p)) return Reject(ErrorCode.RoleUnavailable);
        if (p.Sleep != SleepState.Awake || _players[p.PlayerId].Passout != null) return Reject(ErrorCode.InvalidPhase);
        if (!Enum.IsDefined(c.Source) || c.Source == WalnutSource.Puzzle) return Reject(ErrorCode.InvalidPayload);
        if (c.ExpectedVersion != _island.Version) return Reject(ErrorCode.StaleEntity);
        return FindWalnut(p, c.Source);
    });

    private CommandResult FindWalnut(OnlinePlayer actor, WalnutSource source)
    {
        if (actor.LocationId != _community.IslandId || !CanReachPosition(actor, IslandState.Point(source))) return Reject(ErrorCode.OutOfReach);
        if (_island.Finds.ContainsKey(source)) return NoChange();
        _island = _island with { Version = _island.Version + 1, Finds = _island.Finds.Add(source, actor.PlayerId) };
        _revision++;
        if (source == WalnutSource.Puzzle) Broadcast(Emit(new IslandPuzzleResolved(actor.PlayerId, "stones", _island.Version)));
        Broadcast(Emit(new GoldenWalnutFound(actor.PlayerId, source, _island.Balance, _island.Version)));
        return Applied();
    }

    private void PublishVisitors(IslandState next)
    {
        if (_island == next) return;
        _island = next;
        Broadcast(Emit(new IslandVisitorScheduleChanged(_calendar.DayId, next.Visitors, next.Version)));
    }

    public Task<CommandResult> ScheduleIslandVisitorsAsync(ScheduleIslandVisitors c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (c.ExpectedDayId != _calendar.DayId || c.ExpectedVersion != _island.Version) return Reject(ErrorCode.StaleEntity);
        if (!_island.Open || !_community.Ferry || _calendar.TimeOfDay >= 1800) return Reject(ErrorCode.InvalidPhase);
        var next = _island.Schedule(_npcs.Values, _calendar.DayId, _community.Ferry);
        if (next == _island) return NoChange();
        _revision++;
        PublishVisitors(next);
        foreach (var id in next.Visitors)
        {
            var n = _npcs[id];
            var visitor = next.Visit(n, _community.IslandId!);
            if (n != visitor) CommitNpc(n, visitor with { Version = n.Version + 1 });
        }
        return Applied();
    });

    private void ReturnVisitors(IslandState next)
    {
        var previous = _island.Visitors;
        PublishVisitors(next);
        foreach (var id in previous)
        {
            var n = _npcs[id];
            var home = n.At(_calendar.TimeOfDay);
            if (n != home) CommitNpc(n, home with { Version = n.Version + 1 });
        }
    }

    private CommandResult OnIsland(IslandCommand c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var p);
        if (error != ErrorCode.None) return Reject(error);
        if (p.LocationId != _community.IslandId) return Reject(ErrorCode.OutOfReach);
        var state = _island;
        if (state.Version != c.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        long version = state.Version + 1;
        if (c is SolveIslandPuzzle solve)
            return solve.Sequence == "312" ? FindWalnut(p, WalnutSource.Puzzle) : Reject(ErrorCode.InvalidPayload);
        if (!CanReachPosition(p, new(2, 2))) return Reject(ErrorCode.OutOfReach);
        switch (c)
        {
            case PurchaseIslandUpgrade buy:
                if (!Enum.IsDefined(buy.Upgrade)) return Reject(ErrorCode.InvalidPayload);
                if (state.Upgrades.Contains(buy.Upgrade)) return NoChange();
                if (state.Balance < IslandState.Price) return Reject(ErrorCode.InsufficientFunds);
                _island = state with { Version = version, Upgrades = state.Upgrades.Add(buy.Upgrade) };
                _revision++;
                Broadcast(Emit(new IslandUpgradePurchased(p.PlayerId, buy.Upgrade, IslandState.Price, _island.Balance, version)));
                if (buy.Upgrade == IslandUpgrade.Workshop) Broadcast(Emit(new RaccoonRequestChanged(_island.RequestedItem, 0, version)));
                return Applied();
            case SetResortState resort:
                if (!state.Upgrades.Contains(IslandUpgrade.Resort)) return Reject(ErrorCode.MissingPrerequisite);
                if (state.Open == resort.Open) return NoChange();
                _revision++;
                var next = state with { Open = resort.Open, Version = version, Visitors = [] };
                Broadcast(Emit(new IslandResortStateChanged(next.Open, version)));
                if (state.Visitors.IsEmpty) _island = next;
                else ReturnVisitors(next);
                return Applied();
            case SubmitRaccoonRequest give:
                if (!state.Upgrades.Contains(IslandUpgrade.Workshop) || state.RequestedItem is not { } item)
                    return Reject(ErrorCode.MissingPrerequisite);
                int stage = state.Requests.Length;
                var result = ConsumeResource(p.PlayerId, give.Slot, give.ExpectedBackpackVersion, item, 1, $"raccoon:{stage}", out var id);
                if (result.Kind != ResultKind.Applied) return result;
                var contribution = new ProjectContribution(id, p.PlayerId, _flowsById[id].Item);
                _island = state with { Version = version, Requests = state.Requests.Add(contribution) };
                Broadcast(Emit(new RaccoonRequestCompleted(contribution, stage, version)));
                Broadcast(Emit(new RaccoonRequestChanged(_island.RequestedItem, stage + 1, version)));
                if (_island.HasKeepsake) Broadcast(Emit(new SpecialCollectibleFound(p.PlayerId, "harbor-medal", version)));
                return Applied();
            default: return Reject(ErrorCode.InvalidPayload);
        }
    }
}
