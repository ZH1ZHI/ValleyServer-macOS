using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum ObjectiveKind { Harvest, Fishing, Monsters, Delivery }
public enum QuestStage { Offered, Active, Completed, Claimed, Cancelled, Expired }
public sealed record RewardReceipt(Guid GrantId, long PlayerId);

// Claims are linked to the exact grant in the immutable inventory ledger.
internal sealed class RewardAudit(WorldSnapshot world)
{
    private readonly Dictionary<Guid, (long Id, ItemStack Item, string Source, ItemFlowKind Kind)> _expected = [];

    internal void Add(RewardReceipt receipt, ItemStack item, string source, long? owner = null)
    {
        if ((owner.HasValue && owner != receipt.PlayerId) || !world.WasPlayer(receipt.PlayerId)
            || !_expected.TryAdd(receipt.GrantId, (receipt.PlayerId, item, source, ItemFlowKind.Grant)))
            throw new InvalidDataException("Invalid reward recipient or duplicate grant.");
    }

    internal void Cost(Guid costId, long owner, ItemStack item, string source)
    {
        if (!world.WasPlayer(owner) || !_expected.TryAdd(costId, (owner, item, source, ItemFlowKind.Consume)))
            throw new InvalidDataException("Invalid or duplicated contribution.");
    }

    internal void Verify()
    {
        if (_expected.Count == 0) return;
        foreach (var f in world.ItemFlows!)
            if (_expected.Remove(f.OperationId, out var reward) && (f.Kind != reward.Kind
                || f.RuleReference != reward.Source || f.Item != reward.Item || f.Change.InventoryId != InventoryModel.BackpackId(reward.Id)))
                throw new InvalidDataException("Reward grant mismatch.");
        if (_expected.Count != 0) throw new InvalidDataException("Missing reward grant.");
    }
}

public sealed record ObjectiveState(Guid Id, ObjectiveKind Kind, bool Team, long StartDay, long ThroughDay, QuestStage Stage,
    int Count, long Version, ImmutableSortedDictionary<long, long> LastCounters, Guid? Submission = null, RewardReceipt? Reward = null)
{
    public int Target => TargetFor(Kind, Team);
    internal static int TargetFor(ObjectiveKind kind, bool team) =>
        (kind switch { ObjectiveKind.Delivery => 3, ObjectiveKind.Monsters => 1, _ => 2 }) * (team ? 2 : 1);
    public ItemStack Prize => Team ? new("ore", 2) : new("berry", 1);
    internal string Source => $"quest:{Id:N}";
    internal PlayerStat? Stat => Kind switch
    {
        ObjectiveKind.Harvest => PlayerStat.ItemsHarvested, ObjectiveKind.Fishing => PlayerStat.FishCaught,
        ObjectiveKind.Monsters => PlayerStat.MonstersDefeated, _ => null
    };
    internal static ObjectiveState Create(ObjectiveKind kind, bool team, long day) =>
        new(Guid.NewGuid(), kind, team, day, day + (team ? 2 : 1), team ? QuestStage.Offered : QuestStage.Active,
            0, 0, ImmutableSortedDictionary<long, long>.Empty);

    internal ObjectiveState Apply(StatChanged fact)
    {
        if (Stage != QuestStage.Active || Stat != fact.Stat || LastCounters.GetValueOrDefault(fact.PlayerId) >= fact.After.Version)
            return this;
        int count = Count + (int)Math.Min(Target - Count, fact.After.Value - fact.Before.Value);
        return this with { Count = count, Version = Version + 1, LastCounters = LastCounters.SetItem(fact.PlayerId, fact.After.Version),
            Stage = count == Target ? QuestStage.Completed : Stage };
    }

    private ObjectiveState Expire(long day) => day > ThroughDay && Stage is QuestStage.Active or QuestStage.Offered
        ? this with { Stage = QuestStage.Expired, Version = Version + 1 } : this;

    internal static WorldSnapshot Advance(WorldSnapshot world, Guid _) => world with
    {
        Players = world.Players.Select(p => p.Quests.IsEmpty ? p : p with
        {
            Quests = p.Quests.Select(q => q.Expire(world.Calendar.DayId)).ToImmutableArray()
        }).ToImmutableArray(),
        Orders = world.Orders.Select(q => q.Expire(world.Calendar.DayId)).ToImmutableArray()
    };

    internal static void Validate(WorldSnapshot w, Dictionary<string, ItemDefinition> definitions, RewardAudit rewards)
    {
        var ids = new HashSet<Guid>();
        var submissions = new Dictionary<Guid, (ObjectiveState Quest, long? Owner)>();
        var players = w.Players.ToDictionary(p => p.Id);
        void Check(ImmutableArray<ObjectiveState> list, long? owner)
        {
            if (list.IsDefault || w.SchemaVersion < 47 && !list.IsEmpty) throw new InvalidDataException("Missing quest data.");
            var days = new HashSet<(ObjectiveKind, long)>();
            foreach (var q in list)
            {
                if (q == null || q.Id == Guid.Empty || !ids.Add(q.Id) || !Enum.IsDefined(q.Kind) || !Enum.IsDefined(q.Stage)
                    || q.Team == owner.HasValue || q.Version < 0 || q.Version > w.Revision || q.StartDay < 1
                    || q.StartDay > w.Calendar.DayId || q.ThroughDay != q.StartDay + (q.Team ? 2 : 1)
                    || !days.Add((q.Kind, q.StartDay)) || q.Count < 0 || q.Count > q.Target
                    || (q.Stage is QuestStage.Completed or QuestStage.Claimed) != (q.Count == q.Target)
                    || (q.Stage == QuestStage.Claimed) != (q.Reward != null)
                    || (q.Stage == QuestStage.Offered && (!q.Team || q.Count != 0 || q.Version != 0))
                    || (q.Stage == QuestStage.Cancelled && q.Team) || (q.Stage == QuestStage.Expired && q.ThroughDay >= w.Calendar.DayId)
                    || (q.Stage is QuestStage.Active or QuestStage.Offered && q.ThroughDay < w.Calendar.DayId)
                    || q.LastCounters == null || !definitions.TryGetValue(q.Prize.DefinitionId, out var d)
                    || !InventoryModel.SupportsResource(d, q.Prize.Quantity))
                    throw new InvalidDataException("Invalid quest state or deadline.");
                if (q.Kind == ObjectiveKind.Delivery)
                {
                    if (!q.LastCounters.IsEmpty || q.Count != 0 && q.Count != q.Target
                        || (q.Submission != null) != (q.Count == q.Target)
                        || q.Submission is Guid id && !submissions.TryAdd(id, (q, owner)))
                        throw new InvalidDataException("Invalid delivery progress.");
                }
                else if (q.Submission.HasValue || q.LastCounters.IsEmpty != (q.Count == 0) || q.LastCounters.Any(pair =>
                    (owner.HasValue && pair.Key != owner) || !w.WasPlayer(pair.Key) || pair.Value < 1 || pair.Value > w.Revision
                    || players.TryGetValue(pair.Key, out var p) && pair.Value > p.Activity.Counter(q.Stat!.Value).Version))
                    throw new InvalidDataException("Invalid objective cursor.");
                if (q.Reward is { } receipt) rewards.Add(receipt, q.Prize, q.Source, owner);
            }
        }
        Check(w.Orders, null);
        foreach (var p in w.Players) Check(p.Quests, p.Id);
        if (submissions.Count == 0) return;
        foreach (var flow in w.ItemFlows!)
            if (submissions.Remove(flow.OperationId, out var entry) && (flow.Kind != ItemFlowKind.Consume
                || flow.Item.DefinitionId != "wood" || flow.Item.Quantity != entry.Quest.Target
                || flow.RuleReference != entry.Quest.Source || (entry.Owner is long owner
                    && flow.Change.InventoryId != InventoryModel.BackpackId(owner))))
                throw new InvalidDataException("Delivery item mismatch.");
        if (submissions.Count != 0) throw new InvalidDataException("Missing delivery cost.");
    }
}

public sealed record OfferSpecialOrder(ObjectiveKind Kind, long ExpectedDayId);
public sealed record AcceptQuest(Guid SessionId, ObjectiveKind Kind, long ExpectedDayId) : AwakePlayerCommand(SessionId);
public abstract record ObjectiveCommand(Guid SessionId, Guid QuestId, long ExpectedVersion) : AwakePlayerCommand(SessionId);
public sealed record AcceptSpecialOrder(Guid SessionId, Guid QuestId, long ExpectedVersion)
    : ObjectiveCommand(SessionId, QuestId, ExpectedVersion);
public sealed record SubmitQuestItem(Guid SessionId, Guid QuestId, long ExpectedVersion, int SourceSlot, long ExpectedBackpackVersion)
    : ObjectiveCommand(SessionId, QuestId, ExpectedVersion);
public sealed record CancelQuest(Guid SessionId, Guid QuestId, long ExpectedVersion)
    : ObjectiveCommand(SessionId, QuestId, ExpectedVersion);
public sealed record ClaimQuestReward(Guid SessionId, Guid QuestId, long ExpectedVersion, int TargetSlot, long ExpectedBackpackVersion)
    : ObjectiveCommand(SessionId, QuestId, ExpectedVersion);

public sealed record QuestAccepted(long PlayerId, ObjectiveState Quest) : ServerEvent;
public sealed record QuestProgressChanged(long PlayerId, ObjectiveState Before, ObjectiveState After) : ServerEvent;
public sealed record QuestCompleted(long PlayerId, ObjectiveState Quest) : ServerEvent;
public sealed record QuestRewardClaimed(long PlayerId, ObjectiveState Quest) : ServerEvent;
public sealed record QuestCancelled(long PlayerId, ObjectiveState Quest) : ServerEvent;
public sealed record QuestExpired(long PlayerId, ObjectiveState Quest) : ServerEvent;
public sealed record SpecialOrderOffered(ObjectiveState Order) : ServerEvent;
public sealed record SpecialOrderAccepted(long PlayerId, ObjectiveState Order) : ServerEvent;
public sealed record SpecialOrderProgressChanged(long PlayerId, ObjectiveState Before, ObjectiveState After) : ServerEvent;
public sealed record SpecialOrderCompleted(long PlayerId, ObjectiveState Order) : ServerEvent;
public sealed record SpecialOrderFailed(ObjectiveState Order) : ServerEvent;
