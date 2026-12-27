using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private DaySettlement? _lastSettlement;
    private DayTransitionStatus? _transition;
    private WorldSnapshot? _dayDraft;
    private TaskCompletionSource<CommandResult>? _dayCompletion;

    // Production clock driver. Low-level AdvanceSimulation still exposes the 26:00 barrier to hosts.
    public async Task<CommandResult> AdvanceClockAsync(TimeSpan elapsed) => await await InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Task.FromResult(Reject(ErrorCode.ServerStopping));
        var result = Advance(new(elapsed));
        return result.Kind != ResultKind.Rejected && _phase == WorldPhase.TransitionPending && _transition is null
            ? StartDayTransition(_calendar.DayId) : Task.FromResult(result);
    });

    public async Task<CommandResult> BeginDayTransitionAsync(BeginDayTransition command) =>
        await await InvokeAsync(() => StartDayTransition(command.ExpectedDayId));

    public async Task<CommandResult> RetryDayTransitionAsync(RetryDayTransition command) => await await InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Task.FromResult(Reject(ErrorCode.ServerStopping));
        if (_transition?.TransitionId != command.TransitionId) return Task.FromResult(Reject(ErrorCode.StaleEntity));
        if (_transition.Failure is null) return Task.FromResult(Reject(ErrorCode.InvalidPhase));
        _transition = _transition with { Failure = null };
        return RunDayStages();
    });

    private void ReachDayBoundary()
    {
        CancelSleep(SleepCancellation.DayBoundary);
        _phase = WorldPhase.TransitionPending;
        _clockAccumulator = TimeSpan.Zero;
        foreach (var player in _online.Values.OrderBy(p => p.PlayerId).ToArray())
        {
            InterruptCharge(player.PlayerId, ToolPowerReason.DayEnded);
            ReleaseLocks(player, "day boundary");
            _sessions[player.SessionId].Presentations.Clear();
            if (player.Sleep != SleepState.Sleeping) PassOut(player, PassoutReason.DayBoundary);
        }
        Broadcast(Emit(new DayBoundaryReached(_calendar)));
        Emit(new WorldClockPaused("day transition"));
    }

    private Task<CommandResult> StartDayTransition(long expectedDay)
    {
        if (_phase == WorldPhase.Stopping) return Task.FromResult(Reject(ErrorCode.ServerStopping));
        if (expectedDay != _calendar.DayId) return Task.FromResult(Reject(ErrorCode.StaleEntity));
        if (_transition is not null || (_phase == WorldPhase.Running && _online.Count == 0)
            || _revision > long.MaxValue - 2) return Task.FromResult(Reject(ErrorCode.InvalidPhase));
        if (_phase == WorldPhase.Running)
        {
            // An explicit host end-of-day advances all deadlines to the same boundary as the clock.
            var previous = _calendar;
            _calendar = previous with { TimeOfDay = 2600 };
            _revision++;
            Broadcast(Emit(new GameTimeAdvanced(previous, _calendar)));
            AdvanceDropDeadlines();
            AdvanceMachines();
            AdvanceFishing();
            AdvanceOrbs();
            AdvanceNpcs();
            ExpireArcade();
            if (_worldEvents.Mist?.EndStep <= _calendar.Step) ClearMist("expired");
            CancelInvitations();
            ExpireBuffs();
            ReachDayBoundary();
        }

        _transition = new(Guid.NewGuid(), expectedDay, DayStage.Settlement);
        _dayDraft = Capture();
        _correlation = _transition.TransitionId;
        Broadcast(Emit(new DayTransitionStarted(_transition.TransitionId, _calendar)));
        return RunDayStages();
    }

    // Hooks transform immutable drafts only. A successful stage is retained during retries.
    private sealed record DayUpdateHook(DayStage Stage, Func<WorldSnapshot, Guid, WorldSnapshot> Apply);
    private readonly DayUpdateHook[] _dayHooks;
    private static DayUpdateHook[] CreateDayHooks(ServerOptions options) =>
    [
        new(DayStage.Settlement, SettleEconomy),
        new(DayStage.Overnight, (world, _) => world with
        {
            Calendar = world.Calendar.NextMorning(),
            Players = world.Players.Select(p => Recover(p, overnight: true) with { Searches = null }).ToImmutableArray(),
            Revision = checked(world.Revision + 1)
        }),
        new(DayStage.Overnight, OutdoorCycle.Advance),
        new(DayStage.Overnight, (world, _) => world with
        {
            Shop = ShopState.Fresh(world.Calendar.DayId),
            Conditions = DailyConditions.Create(world.WorldId, world.Calendar.DayId, world.Conditions)
        }),
        new(DayStage.Overnight, WorldEvents.Morning),
        new(DayStage.Overnight, RestorationState.Morning),
        new(DayStage.Overnight, ToolUpgradeOrder.Complete),
        new(DayStage.Overnight, FishPondState.Advance),
        new(DayStage.Overnight, BuildingState.Advance),
        new(DayStage.Overnight, FixtureState.Weather),
        new(DayStage.Overnight, AnimalState.Update),
        new(DayStage.Overnight, Companions.Advance),
        new(DayStage.Overnight, Fishing.Advance),
        new(DayStage.Overnight, Bond.Advance),
        new(DayStage.Overnight, IslandState.Morning),
        new(DayStage.Overnight, NpcState.Morning),
        new(DayStage.Overnight, ObjectiveState.Advance),
        new(DayStage.Overnight, MailState.Advance),
        new(DayStage.Overnight, (world, _) => UpdateSoilOvernight(world)),
        new(DayStage.Overnight, (world, _) => UpdateTrees(world)),
        new(DayStage.Overnight, (world, _) => SpreadOvernight(world, options)),
        new(DayStage.Overnight, FestivalState.Morning),
        new(DayStage.Overnight, DiscoveryState.Morning)
    ];

    private Task<CommandResult> RunDayStages()
    {
        var completion = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dayCompletion = completion;
        var id = _transition!.TransitionId;
        _correlation = id;
        try
        {
            foreach (var stage in _dayHooks.GroupBy(h => h.Stage))
            {
                if (_transition.Stage != stage.Key) continue;
                var next = _dayDraft!;
                foreach (var hook in stage) next = hook.Apply(next, id);
                if (stage.Key == DayStage.Settlement)
                {
                    _dayDraft = next;
                    _transition = _transition with { Stage = DayStage.Overnight };
                    Broadcast(Emit(new DaySettlementCompleted(next.LastSettlement!)));
                }
                else
                {
                    InitialWorld.Validate(next);
                    _dayDraft = next;
                    _transition = _transition with { Stage = DayStage.Saving };
                    int recovered = next.Players.Count(p => p.Vitals != _players[p.Id].Vitals);
                    Broadcast(Emit(new OvernightWorldUpdated(id, next.Calendar, recovered)));
                }
            }
            if (_saveJob is null) StartDaySave();
        }
        catch (Exception ex) { FailDay(ex); }
        return completion.Task;
    }

    private void StartDaySave()
    {
        _correlation = _transition!.TransitionId;
        // A disconnect can move the save watermark while a failed draft waits for retry.
        // It cannot change the projected resume position captured at the boundary.
        if (_revision == long.MaxValue)
        {
            FailDay(new InvalidOperationException("World revision exhausted."));
            return;
        }
        _dayDraft = _dayDraft! with { Revision = _revision + 1 };
        StartSave("day transition", _dayDraft);
    }

    private void FailDay(Exception error)
    {
        _transition = _transition! with { Failure = error.Message };
        Broadcast(Emit(new DayTransitionFailed(_transition.TransitionId, _transition.Stage, error.Message)));
        _dayCompletion!.TrySetResult(Reject(_transition.Stage == DayStage.Saving
            ? ErrorCode.StorageFailed : ErrorCode.InvalidPhase, error.Message));
        _dayCompletion = null;
    }

    private void ResumeDay(SaveJob job)
    {
        var draft = job.Snapshot;
        var id = _transition!.TransitionId;
        var previous = _calendar;
        _calendar = draft.Calendar;
        _lastSettlement = draft.LastSettlement;
        // Disconnects during the write can have advanced the live revision independently.
        _revision++;
        Broadcast(Emit(new DayTransitionSaveCompleted(id, job.Id, draft.Revision)));
        if (previous.Year != _calendar.Year) Broadcast(Emit(new YearChanged(previous.Year, _calendar.Year)));
        if (previous.Season != _calendar.Season) Broadcast(Emit(new SeasonChanged(previous.Season, _calendar.Season)));
        PublishEconomy(draft);
        PublishRestoration(draft);
        PublishConstruction(draft);
        PublishWeathering(draft);
        PublishOutdoorProduction(draft);
        PublishLivestock(draft);
        PublishCrabPots(draft);
        PublishFamily(draft);
        PublishOrders(draft);
        PublishVisitors(draft.Island);
        PublishFestival(draft);
        foreach (var n in draft.Entities!.Npcs) CommitNpc(_npcs[n.Id], n);
        _shop = draft.Shop;
        Broadcast(Emit(new ShopStockRefreshed(_shop)));
        _worldEvents = draft.Events;
        if (_worldEvents.LastNight is { } night) Broadcast(Emit(new OvernightRandomEventResolved(night)));
        PublishMorningConditions(draft.Conditions);
        ApplySoilUpdates(draft.Entities!.Soil, MoistureCause.Overnight);
        ApplyTreeUpdates(draft.Entities.Trees);
        ApplyResourceUpdates(draft.Entities.Resources);
        foreach (var player in draft.Players)
        {
            var before = _players[player.Id];
            ApplyRecovery(before, player, overnight: true);
            PublishPetCare(before, player);
            PublishQuests(before, player);
            PublishMail(before, player);
            PublishAchievements(before, player);
            if (before.Upgrade is { Ready: false } && player.Upgrade is { Ready: true } ready)
                Broadcast(Emit(new ToolUpgradeCompleted(player.Id, ready)));
        }
        foreach (var player in _online.Values.OrderBy(p => p.PlayerId).ToArray())
            foreach (var buff in player.Buffs.Values) EndBuff(_online[player.PlayerId], buff, "overnight");
        foreach (var floor in Levels())
            if (!LocationInUse(floor.Room.Id)) RetireFloor(floor, "overnight");
        _transition = null;
        _dayDraft = null;
        _phase = WorldPhase.Running;
        _clockAccumulator = TimeSpan.Zero;
        Broadcast(Emit(new DayStarted(id, _calendar)));
        if (_online.Count > 0) Emit(new WorldClockResumed());
        _dayCompletion!.TrySetResult(Applied());
        _dayCompletion = null;
    }
}
