using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private ImmutableArray<FestivalState> _festivals;

    public Task<CommandResult> ScheduleFestivalAsync(ScheduleFestival c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite(c.ExpectedRevision);
        if (error != ErrorCode.None) return Reject(error);
        if (c.DayId < _calendar.DayId || c.DayId > _calendar.DayId + 112 || !_locations.ContainsKey("Town"))
            return Reject(ErrorCode.InvalidPayload);
        if (_festivals.LastOrDefault() is { } last && (last.Phase != FestivalPhase.Ended || last.DayId >= c.DayId))
            return Reject(ErrorCode.ResourceBusy);
        var f = new FestivalState(Guid.NewGuid(), c.DayId, 0, FestivalPhase.Scheduled, ImmutableSortedDictionary<long, FestivalEntry>.Empty);
        _festivals = _festivals.Add(f);
        _revision++;
        Broadcast(Emit(new FestivalScheduled(f)));
        return Applied();
    });

    public Task<CommandResult> StartFestivalAsync(StartFestival c) =>
        InvokeAsync(() => RunFestival(c.FestivalId, c.ExpectedVersion, start: true, finish: false));
    public Task<CommandResult> AdvanceFestivalPhaseAsync(AdvanceFestivalPhase c) =>
        InvokeAsync(() => RunFestival(c.FestivalId, c.ExpectedVersion, start: false, finish: false));
    public Task<CommandResult> EndFestivalAsync(EndFestival c) =>
        InvokeAsync(() => RunFestival(c.FestivalId, c.ExpectedVersion, start: false, finish: true));

    private bool AtFair(OnlinePlayer p) => p.LocationId == "Town" && CanReachPosition(p, TownCounter)
        && p.Sleep == SleepState.Awake && _players[p.PlayerId].Passout == null;

    private void UnreadyFestival(OnlinePlayer p)
    {
        if (p.ReadyFestival is not Guid id) return;
        _online[p.PlayerId] = _online[p.PlayerId] with { ReadyFestival = null };
        Broadcast(Emit(new FestivalParticipationChanged(id, p.PlayerId, false, _festivals[^1].Version)));
    }

    private CommandResult RunFestival(Guid id, long version, bool start, bool finish)
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (_festivals.LastOrDefault() is not { } f || f.Id != id || f.Version != version) return Reject(ErrorCode.StaleEntity);
        if (f.Phase == FestivalPhase.Ended || !finish && (f.DayId != _calendar.DayId || start != (f.Phase == FestivalPhase.Scheduled)))
            return Reject(ErrorCode.InvalidPhase);
        var next = f with { Version = version + 1 };
        if (finish) next = f.Finish();
        else if (start) next = next with { Phase = FestivalPhase.Gathering };
        else if (f.Phase == FestivalPhase.Gathering)
        {
            // Only the live, present participants enter the contest. Stale consent does not survive a disconnect.
            var present = _online.Values.Where(p => f.Entries.ContainsKey(p.PlayerId) && AtFair(p)).ToArray();
            if (present.Length == 0 || present.Any(p => p.ReadyFestival != id || p.Power != null || p.Fishing != null))
                return Reject(ErrorCode.ResourceBusy);
            var entries = f.Entries.ToBuilder();
            foreach (var p in present) entries[p.PlayerId] = entries[p.PlayerId] with { Contestant = true };
            next = next with { Phase = FestivalPhase.Contest, Entries = entries.ToImmutable() };
        }
        else if (f.Phase == FestivalPhase.Contest) next = next with { Phase = FestivalPhase.Results };
        else return Reject(ErrorCode.InvalidPhase);
        _revision++;
        _festivals = _festivals.Replace(f, next);
        foreach (var p in _online.Values.Where(p => p.ReadyFestival == id).ToArray())
            _online[p.PlayerId] = p with { ReadyFestival = null };
        if (start) Broadcast(Emit(new FestivalStarted(id, next.DayId, next.Version)));
        else if (finish) Broadcast(Emit(new FestivalEnded(next, "host")));
        else Broadcast(Emit(new FestivalPhaseChanged(f.Phase, next)));
        return Applied();
    }

    private CommandResult AttendFestival(FestivalCommand c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (!AtFair(actor)) return Reject(ErrorCode.OutOfReach);
        var f = _festivals.FirstOrDefault(f => f.Id == c.FestivalId);
        if (f == null || f.Version != c.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        long id = actor.PlayerId;
        long version = f.Version + 1;
        var entry = f.Entries.GetValueOrDefault(id);
        ServerEvent fact;
        switch (c)
        {
            case JoinFestival when f.Phase == FestivalPhase.Gathering:
                if (entry != null) return NoChange();
                entry = new(id, false, []);
                _revision++;
                fact = new FestivalParticipationChanged(f.Id, id, false, version);
                break;
            case SetFestivalReady ready when f.Phase == FestivalPhase.Gathering && entry != null:
                if (ready.Ready == (actor.ReadyFestival == f.Id)) return NoChange();
                _online[id] = actor with { ReadyFestival = ready.Ready ? f.Id : null };
                _revision++;
                fact = new FestivalParticipationChanged(f.Id, id, ready.Ready, version);
                break;
            case SubmitFestivalAction give when f.Phase == FestivalPhase.Contest && entry is { Contestant: true }:
                if (entry.Produce.Length >= 3) return Reject(ErrorCode.PurchaseLimit);
                var bag = _inventories[InventoryModel.BackpackId(id)];
                if (bag.Version != give.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
                if (give.Slot < 0 || give.Slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
                if (bag.Slots[give.Slot] is not { DefinitionId: "bean" or "turnip" } item) return Reject(ErrorCode.InvalidPayload);
                var cost = ConsumeResource(id, give.Slot, bag.Version, item.DefinitionId, 1, f.Source, out var flow);
                if (cost.Kind != ResultKind.Applied) return cost;
                entry = entry with { Produce = entry.Produce.Add(new(flow, id, _flowsById[flow].Item)) };
                fact = new FestivalScoreChanged(f.Id, entry, version);
                break;
            case ClaimFestivalReward claim when f.Phase is FestivalPhase.Results or FestivalPhase.Ended:
                if (entry is not { Qualified: true, Reward: null }) return Reject(ErrorCode.MissingPrerequisite);
                var result = GrantReward(id, claim.Slot, claim.ExpectedBackpackVersion, FestivalState.Prize, f.Source, out var receipt);
                if (result.Kind != ResultKind.Applied) return result;
                entry = entry with { Reward = receipt };
                fact = new FestivalRewardGranted(f.Id, receipt, version);
                break;
            default: return Reject(ErrorCode.InvalidPhase);
        }
        _festivals = _festivals.Replace(f, f with { Version = version, Entries = f.Entries.SetItem(id, entry) });
        Broadcast(Emit(fact));
        if (fact is FestivalRewardGranted) UpdatePerfection(_players[id]);
        return Applied();
    }

    private void PublishFestival(WorldSnapshot draft)
    {
        if (draft.Festivals == _festivals) return;
        _festivals = draft.Festivals;
        Broadcast(Emit(new FestivalEnded(_festivals[^1], "overnight")));
    }
}
