using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// The LAN board publishes only the requesting farmer's current work or the
// shared farm orders. No other player's history, grant IDs or counters leave it.
public enum TaskAction { Take, Submit, Claim, Cancel }
public sealed record UseTaskBoard(Guid SessionId, long ExpectedMovementEpoch, long ExpectedDayId, bool Team,
    ObjectiveKind Kind, TaskAction Action, long ExpectedBackpackVersion, int VisibleSlots) : AwakePlayerCommand(SessionId);
public sealed record TaskRow(ObjectiveKind Kind, QuestStage Stage, int Count, int Target, long ThroughDay);
public sealed record TaskBoard(long DayId, ImmutableArray<TaskRow> Entries);

// Only the most recent outstanding task for each board and kind is
// addressable. Omit actor counters, grant IDs and closed task history.
public sealed record JournalEntry(bool Team, ObjectiveKind Kind, QuestStage Stage, int Count, int Target, long ThroughDay)
{
    internal static ImmutableArray<JournalEntry> For(PlayerRecord owner, ImmutableArray<ObjectiveState> orders) =>
        owner.Quests.IsEmpty && orders.IsEmpty ? [] : owner.Quests.Concat(orders)
            .Where(q => q.Stage is QuestStage.Active or QuestStage.Completed)
            .GroupBy(q => (q.Team, q.Kind)).Select(g => g.Last())
            .OrderBy(q => q.Team).ThenBy(q => q.Kind)
            .Select(q => new JournalEntry(q.Team, q.Kind, q.Stage, q.Count, q.Target, q.ThroughDay))
            .ToImmutableArray();
}

public sealed partial class ServerEngine
{
    private ObjectiveState? CurrentTask(long player, bool team, ObjectiveKind kind)
    {
        var list = team ? _orders : _players[player].Quests;
        for (int i = list.Length - 1; i >= 0; i--)
        {
            var q = list[i];
            if (q.Kind == kind && (q.StartDay == _calendar.DayId ||
                q.Stage is QuestStage.Offered or QuestStage.Active or QuestStage.Completed)) return q;
        }
        return null;
    }

    public Task<TaskBoard?> GetTaskBoardAsync(Guid sessionId, bool team) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var actor)) return null;
        long day = _calendar.DayId;
        var entries = Enum.GetValues<ObjectiveKind>().Select(kind =>
            CurrentTask(actor.PlayerId, team, kind) is { } q
                ? new TaskRow(kind, q.Stage, q.Count, q.Target, q.ThroughDay)
                : new TaskRow(kind, QuestStage.Offered, 0, ObjectiveState.TargetFor(kind, team), day + (team ? 2 : 1)));
        return new TaskBoard(day, entries.ToImmutableArray());
    });

    private CommandResult UseBoard(UseTaskBoard request)
    {
        var error = CheckActor(request.SessionId, request.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (request.ExpectedDayId != _calendar.DayId) return Reject(ErrorCode.StaleEntity);
        if (!Enum.IsDefined(request.Kind) || !Enum.IsDefined(request.Action) || request.VisibleSlots < 1)
            return Reject(ErrorCode.InvalidPayload);

        long id = actor.PlayerId;
        var task = CurrentTask(id, request.Team, request.Kind);
        if (request.Action == TaskAction.Take)
        {
            if (task != null && task.Stage != QuestStage.Offered) return Reject(ErrorCode.ResourceBusy);
            if (!request.Team) return StartObjective(request.Kind, request.ExpectedDayId, id);
            // Materialize an order only on first acceptance. Browsing the board
            // neither mutates the farm nor creates an unbounded daily backlog.
            if (task == null)
            {
                if (_revision >= long.MaxValue - 1) return Reject(ErrorCode.CapacityExceeded);
                var result = StartObjective(request.Kind, request.ExpectedDayId, null);
                if (result.Kind != ResultKind.Applied) return result;
                task = _orders[^1];
            }
            return HandleObjective(new AcceptSpecialOrder(request.SessionId, task.Id, task.Version));
        }
        if (task == null) return Reject(ErrorCode.InvalidPhase);
        if (request.Action == TaskAction.Cancel)
            return HandleObjective(new CancelQuest(request.SessionId, task.Id, task.Version));
        var bag = _inventories[InventoryModel.BackpackId(id)];
        if (request.Action == TaskAction.Submit && task is { Stage: QuestStage.Active, Kind: ObjectiveKind.Delivery })
        {
            if (request.ExpectedBackpackVersion != bag.Version) return Reject(ErrorCode.StaleInventory);
            int limit = Math.Min(request.VisibleSlots, bag.Slots.Length);
            int slot = Enumerable.Range(0, limit).FirstOrDefault(i =>
                bag.Slots[i] is { DefinitionId: "wood", Quality: ItemQuality.Normal } wood && wood.Quantity >= task.Target, -1);
            if (slot < 0) return Reject(ErrorCode.InsufficientItems);
            return HandleObjective(new SubmitQuestItem(request.SessionId, task.Id, task.Version, slot, bag.Version));
        }
        if (request.Action != TaskAction.Claim || task.Stage != QuestStage.Completed)
            return Reject(ErrorCode.InvalidPhase);
        if (request.ExpectedBackpackVersion != bag.Version) return Reject(ErrorCode.StaleInventory);
        int target = FindReceiveSlot(bag, task.Prize, request.VisibleSlots);
        if (target < 0) return Reject(ErrorCode.InventoryFull);
        return HandleObjective(new ClaimQuestReward(request.SessionId, task.Id, task.Version, target, bag.Version));
    }
}
