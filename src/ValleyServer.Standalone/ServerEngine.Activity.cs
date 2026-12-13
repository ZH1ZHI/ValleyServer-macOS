using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private sealed record ActivityChange(PlayerActivity State, StatChanged Stat, CollectionEntryRecorded? Entry = null);

    private static ActivityChange? PlanStat(PlayerRecord player, PlayerStat stat, long amount, string source)
    {
        var activity = player.Activity;
        var before = activity.Counter(stat);
        if (amount > long.MaxValue - before.Value) return null;
        var after = new StatCounter(before.Value + amount, before.Version + 1);
        return new(activity with { Stats = activity.Stats.SetItem(stat, after) }, new(player.Id, stat, before, after, source));
    }

    // Plan both updates before committing any inventory, vitals or world changes.
    private ActivityChange? PlanCollection(PlayerRecord player, CollectionKind category, string itemId,
        long quantity, ItemQuality quality, string source, int fishSize = 0) =>
        PlanCollectionAt(player, category, itemId, quantity, quality, source, _revision + 1, fishSize);

    private static ActivityChange? PlanCollectionAt(PlayerRecord player, CollectionKind category, string itemId,
        long quantity, ItemQuality quality, string source, long revision, int fishSize = 0)
    {
        var change = PlanStat(player, PlayerActivity.TotalFor(category), quantity, source);
        if (change is null) return null;
        var collections = change.State.Collections;
        var entries = collections.GetValueOrDefault(category, ImmutableDictionary<string, CollectionEntry>.Empty);
        var before = entries.GetValueOrDefault(itemId);
        // The validated category total bounds each individual count and version.
        var after = new CollectionEntry((before?.Count ?? 0) + quantity,
            before is not null && before.BestQuality > quality ? before.BestQuality : quality,
            before?.FirstRevision ?? revision, revision, (before?.Version ?? 0) + 1)
        {
            BestFishSize = Math.Max(before?.BestFishSize ?? 0, fishSize)
        };
        return change with
        {
            State = change.State with { Collections = collections.SetItem(category, entries.SetItem(itemId, after)) },
            Entry = new(player.Id, category, itemId, quality, before, after, source)
        };
    }

    private void PublishActivity(ActivityChange change)
    {
        Broadcast(Emit(change.Stat));
        if (change.Entry is not null) Broadcast(Emit(change.Entry));
        ApplyObjectiveFact(change.Stat);
    }

    private CommandResult CommitActivity(PlayerRecord player, ActivityChange? change)
    {
        if (change is null) return Reject(ErrorCode.CapacityExceeded);
        _players[player.Id] = player with { Activity = change.State };
        _revision++;
        PublishActivity(change);
        return Applied();
    }

    private ErrorCode CheckActivity(long playerId, long amount, string source, out PlayerRecord player)
    {
        player = null!;
        if (_phase == WorldPhase.Stopping) return ErrorCode.ServerStopping;
        if (_phase != WorldPhase.Running || _revision == long.MaxValue) return ErrorCode.InvalidPhase;
        if (!_players.TryGetValue(playerId, out player!)) return ErrorCode.RoleUnavailable;
        if (amount <= 0 || !ItemFlowModel.ValidReference(source)) return ErrorCode.InvalidPayload;
        return ErrorCode.None;
    }

    public Task<CommandResult> IncrementStatAsync(IncrementStat command) => InvokeAsync(() =>
    {
        var error = CheckActivity(command.PlayerId, command.Amount, command.Source, out var player);
        if (error != ErrorCode.None) return Reject(error);
        // Collection totals and tool uses are maintained by their owning transactions.
        if (command.Stat is not (PlayerStat.StepsTaken or PlayerStat.QuestsCompleted or PlayerStat.MonstersDefeated))
            return Reject(ErrorCode.InvalidPayload);
        if (player.Activity.Counter(command.Stat).Version != command.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        return CommitActivity(player, PlanStat(player, command.Stat, command.Amount, command.Source));
    });

    public Task<CommandResult> RecordCollectionEntryAsync(RecordCollectionEntry command) => InvokeAsync(() =>
    {
        var error = CheckActivity(command.PlayerId, command.Quantity, command.Source, out var player);
        if (error != ErrorCode.None) return Reject(error);
        if (!Enum.IsDefined(command.Category) || command.Category is CollectionKind.Crafted or CollectionKind.Eaten
            || !Enum.IsDefined(command.Quality) || string.IsNullOrWhiteSpace(command.ItemId)
            || !_itemDefinitions.ContainsKey(command.ItemId)) return Reject(ErrorCode.InvalidPayload);
        if (command.Category == CollectionKind.Shipped && command.Quantity >
            long.MaxValue - player.Activity.Counter(PlayerStat.ItemsShipped).Value
            - _shipping.Pending.Where(e => e.PlayerId == player.Id).Sum(e => (long)e.Item.Quantity))
            return Reject(ErrorCode.CapacityExceeded);
        var before = player.Activity.Entry(command.Category, command.ItemId);
        if ((before?.Version ?? 0) != command.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        return CommitActivity(player, PlanCollection(player, command.Category, command.ItemId, command.Quantity,
            command.Quality, command.Source));
    });
}
