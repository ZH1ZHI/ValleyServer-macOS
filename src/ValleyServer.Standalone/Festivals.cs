using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum FestivalPhase { Scheduled, Gathering, Contest, Results, Ended }
public sealed record FestivalEntry(long PlayerId, bool Contestant, ImmutableArray<ProjectContribution> Produce, RewardReceipt? Reward = null)
{
    public int Score => Produce.Sum(c => c.Item.DefinitionId == "turnip" ? 2 : 3);
    public bool Qualified => Score >= 4;
}
public sealed record FestivalState(Guid Id, long DayId, long Version, FestivalPhase Phase,
    ImmutableSortedDictionary<long, FestivalEntry> Entries)
{
    internal static readonly ItemStack Prize = new("berry", 3);
    internal string Source => $"fair:{Id:N}";
    internal FestivalState Finish() => this with { Phase = FestivalPhase.Ended, Version = Version + 1 };
    internal static WorldSnapshot Morning(WorldSnapshot w, Guid _)
    {
        if (w.Festivals.LastOrDefault() is not { Phase: not FestivalPhase.Ended } f || f.DayId >= w.Calendar.DayId) return w;
        return w with { Festivals = w.Festivals.Replace(f, f.Finish()) };
    }

    internal static void Validate(WorldSnapshot w, RewardAudit audit)
    {
        if (w.Festivals.IsDefault || w.SchemaVersion < 53 && !w.Festivals.IsEmpty) throw new InvalidDataException("Invalid festivals.");
        long previous = 0;
        var ids = new HashSet<Guid>();
        foreach (var f in w.Festivals)
        {
            if (f == null || f.Id == Guid.Empty || !ids.Add(f.Id) || f.DayId <= previous || f.Version < 0 || f.Version > w.Revision
                || f.Entries == null || !Enum.IsDefined(f.Phase) || f.Phase == FestivalPhase.Scheduled && (f.DayId < w.Calendar.DayId
                    || !f.Entries.IsEmpty || f.Version != 0)
                || f.Phase != FestivalPhase.Ended && f != w.Festivals[^1]
                || f.Phase is not (FestivalPhase.Scheduled or FestivalPhase.Ended) && f.DayId != w.Calendar.DayId
                || f.Phase != FestivalPhase.Scheduled && f.Version == 0)
                throw new InvalidDataException("Invalid festival phase.");
            previous = f.DayId;
            int contestants = 0;
            foreach (var (id, e) in f.Entries)
            {
                if (e == null || !w.WasPlayer(id) || id != e.PlayerId || e.Produce.IsDefault || e.Produce.Length > 3
                    || !e.Contestant && !e.Produce.IsEmpty || f.Phase == FestivalPhase.Gathering && e.Contestant)
                    throw new InvalidDataException("Invalid festival entry.");
                if (e.Contestant) contestants++;
                foreach (var c in e.Produce)
                {
                    if (c == null || c.PlayerId != id || c.DisplaySlot.HasValue
                        || c.Item is not { Quantity: 1, Instance: null, DefinitionId: "turnip" or "bean" })
                        throw new InvalidDataException("Invalid contest produce.");
                    audit.Cost(c.CostId, id, c.Item, f.Source);
                }
                if (e.Reward != null)
                {
                    if (f.Phase is not (FestivalPhase.Results or FestivalPhase.Ended) || !e.Qualified)
                        throw new InvalidDataException("Unearned festival prize.");
                    audit.Add(e.Reward, Prize, f.Source, id);
                }
            }
            if (f.Phase is FestivalPhase.Contest or FestivalPhase.Results && contestants == 0)
                throw new InvalidDataException("Empty contest.");
        }
    }
}

public sealed record ScheduleFestival(long DayId, long ExpectedRevision);
public sealed record StartFestival(Guid FestivalId, long ExpectedVersion);
public sealed record AdvanceFestivalPhase(Guid FestivalId, long ExpectedVersion);
public sealed record EndFestival(Guid FestivalId, long ExpectedVersion);
public abstract record FestivalCommand(Guid SessionId, Guid FestivalId, long ExpectedVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public sealed record JoinFestival(Guid SessionId, Guid FestivalId, long ExpectedVersion, long ExpectedMovementEpoch)
    : FestivalCommand(SessionId, FestivalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record SetFestivalReady(Guid SessionId, Guid FestivalId, long ExpectedVersion, long ExpectedMovementEpoch, bool Ready)
    : FestivalCommand(SessionId, FestivalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record SubmitFestivalAction(Guid SessionId, Guid FestivalId, long ExpectedVersion, long ExpectedMovementEpoch,
    int Slot, long ExpectedBackpackVersion) : FestivalCommand(SessionId, FestivalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record ClaimFestivalReward(Guid SessionId, Guid FestivalId, long ExpectedVersion, long ExpectedMovementEpoch,
    int Slot, long ExpectedBackpackVersion) : FestivalCommand(SessionId, FestivalId, ExpectedVersion, ExpectedMovementEpoch);

public sealed record FestivalScheduled(FestivalState Festival) : ServerEvent;
public sealed record FestivalStarted(Guid FestivalId, long DayId, long Version) : ServerEvent;
public sealed record FestivalParticipationChanged(Guid FestivalId, long PlayerId, bool Ready, long Version) : ServerEvent;
public sealed record FestivalPhaseChanged(FestivalPhase Before, FestivalState Festival) : ServerEvent;
public sealed record FestivalScoreChanged(Guid FestivalId, FestivalEntry Entry, long Version) : ServerEvent;
public sealed record FestivalRewardGranted(Guid FestivalId, RewardReceipt Receipt, long Version) : ServerEvent;
public sealed record FestivalEnded(FestivalState Festival, string Reason) : ServerEvent;
