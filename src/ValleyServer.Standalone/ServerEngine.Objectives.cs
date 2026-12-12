using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private ImmutableArray<ObjectiveState> _orders;

    private CommandResult StartObjective(ObjectiveKind kind, long day, long? owner)
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (day != _calendar.DayId) return Reject(ErrorCode.StaleEntity);
        if (!Enum.IsDefined(kind)) return Reject(ErrorCode.InvalidPayload);
        var quest = ObjectiveState.Create(kind, !owner.HasValue, day);
        if (!_itemDefinitions.TryGetValue(quest.Prize.DefinitionId, out var prize) || !InventoryModel.SupportsResource(prize, quest.Prize.Quantity)
            || (kind == ObjectiveKind.Delivery && (!_itemDefinitions.TryGetValue("wood", out var wood)
                || !InventoryModel.SupportsResource(wood, quest.Target)))) return Reject(ErrorCode.InvalidPayload);
        var list = owner is long id ? _players[id].Quests : _orders;
        if (list.Any(q => q.Kind == kind && (q.StartDay == day || q.Stage is QuestStage.Offered or QuestStage.Active or QuestStage.Completed)))
            return Reject(ErrorCode.ResourceBusy);
        _revision++;
        if (owner is long playerId)
        {
            _players[playerId] = _players[playerId] with { Quests = list.Add(quest) };
            Personal(playerId, new QuestAccepted(playerId, quest));
        }
        else
        {
            _orders = list.Add(quest);
            Broadcast(Emit(new SpecialOrderOffered(quest)));
        }
        return Applied();
    }

    public Task<CommandResult> OfferSpecialOrderAsync(OfferSpecialOrder c) => InvokeAsync(() => StartObjective(c.Kind, c.ExpectedDayId, null));

    private CommandResult AcceptPersonal(AcceptQuest c) => TryPlayer(c.SessionId, out var a)
        ? StartObjective(c.Kind, c.ExpectedDayId, a.PlayerId) : Reject(ErrorCode.InvalidSession);

    private void PutObjective(long id, ObjectiveState before, ObjectiveState next)
    {
        if (before.Team) _orders = _orders.Replace(before, next);
        else _players[id] = _players[id] with { Quests = _players[id].Quests.Replace(before, next) };
    }

    private void Progress(long id, ObjectiveState before, ObjectiveState next)
    {
        if (before == next) return;
        PutObjective(id, before, next);
        if (before.Team)
        {
            Broadcast(Emit(new SpecialOrderProgressChanged(id, before, next)));
            if (next.Stage == QuestStage.Completed) Broadcast(Emit(new SpecialOrderCompleted(id, next)));
        }
        else
        {
            Personal(id, new QuestProgressChanged(id, before, next));
            if (next.Stage == QuestStage.Completed)
            {
                Personal(id, new QuestCompleted(id, next));
                if (PlanStat(_players[id], PlayerStat.QuestsCompleted, 1, "quest") is { } update)
                {
                    _players[id] = _players[id] with { Activity = update.State };
                    Broadcast(Emit(update.Stat));
                }
            }
        }
    }

    // Called directly by the original transaction, never by replaying the diagnostic log.
    private void ApplyObjectiveFact(StatChanged fact)
    {
        if (fact.Stat is not (PlayerStat.ItemsHarvested or PlayerStat.FishCaught or PlayerStat.MonstersDefeated)) return;
        var quests = _players[fact.PlayerId].Quests;
        foreach (var q in quests) Progress(fact.PlayerId, q, q.Apply(fact));
        foreach (var q in _orders) Progress(fact.PlayerId, q, q.Apply(fact));
    }

    private CommandResult HandleObjective(ObjectiveCommand c)
    {
        if (!TryPlayer(c.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        long id = actor.PlayerId;
        var q = _players[id].Quests.FirstOrDefault(q => q.Id == c.QuestId) ?? _orders.FirstOrDefault(q => q.Id == c.QuestId);
        if (q == null || q.Version != c.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        var next = q with { Version = q.Version + 1 };
        switch (c)
        {
            case AcceptSpecialOrder when q.Stage == QuestStage.Offered:
                next = next with { Stage = QuestStage.Active };
                _revision++;
                PutObjective(id, q, next);
                Broadcast(Emit(new SpecialOrderAccepted(id, next)));
                return Applied();
            case CancelQuest when !q.Team && q.Stage == QuestStage.Active:
                next = next with { Stage = QuestStage.Cancelled };
                _revision++;
                PutObjective(id, q, next);
                Personal(id, new QuestCancelled(id, next));
                return Applied();
            case SubmitQuestItem submit when q.Stage == QuestStage.Active && q.Kind == ObjectiveKind.Delivery:
                var cost = ConsumeResource(id, submit.SourceSlot, submit.ExpectedBackpackVersion, "wood", q.Target, q.Source, out var costId);
                if (cost.Kind != ResultKind.Applied) return cost;
                Progress(id, q, next with { Count = q.Target, Submission = costId, Stage = QuestStage.Completed });
                return Applied();
            case ClaimQuestReward reward when q.Stage == QuestStage.Completed:
                var granted = GrantReward(id, reward.TargetSlot, reward.ExpectedBackpackVersion, q.Prize, q.Source, out var receipt);
                if (granted.Kind != ResultKind.Applied) return granted;
                next = next with { Stage = QuestStage.Claimed, Reward = receipt };
                PutObjective(id, q, next);
                var fact = new QuestRewardClaimed(id, next);
                if (q.Team) Broadcast(Emit(fact)); else Personal(id, fact);
                return Applied();
            default: return Reject(ErrorCode.InvalidPhase);
        }
    }

    private CommandResult GrantReward(long id, int slot, long bagVersion, ItemStack item, string source, out RewardReceipt receipt)
    {
        receipt = new(Guid.NewGuid(), id);
        return ApplyItemFlow(ItemFlowKind.Grant, receipt.GrantId, InventoryModel.BackpackId(id), slot, item, bagVersion, source);
    }

    private void PublishOrders(WorldSnapshot draft)
    {
        for (int i = 0; i < draft.Orders.Length; i++)
            if (draft.Orders[i].Stage == QuestStage.Expired && _orders[i].Stage != QuestStage.Expired)
                Broadcast(Emit(new SpecialOrderFailed(draft.Orders[i])));
        _orders = draft.Orders;
    }

    private void PublishQuests(PlayerRecord before, PlayerRecord next)
    {
        for (int i = 0; i < next.Quests.Length; i++)
            if (next.Quests[i].Stage == QuestStage.Expired && before.Quests[i].Stage != QuestStage.Expired)
                Personal(next.Id, new QuestExpired(next.Id, next.Quests[i]));
    }
}
