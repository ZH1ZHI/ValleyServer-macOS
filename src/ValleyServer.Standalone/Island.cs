using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum WalnutSource { Beach, Grove, Spring, Puzzle }
public enum IslandUpgrade { Resort, Workshop }
public sealed record IslandState(long Version, ImmutableSortedDictionary<WalnutSource, long> Finds,
    ImmutableSortedSet<IslandUpgrade> Upgrades, bool Open, long LastVisitDay, ImmutableArray<Guid> Visitors,
    ImmutableArray<ProjectContribution> Requests)
{
    public static IslandState Empty { get; } = new(0, ImmutableSortedDictionary<WalnutSource, long>.Empty,
        ImmutableSortedSet<IslandUpgrade>.Empty, false, 0, [], []);
    public const int Price = 2;
    public int Balance => Finds.Count - Price * Upgrades.Count;
    public string? RequestedItem => Requests.Length switch { 0 => "turnip", 1 => "egg", _ => null };
    public bool HasKeepsake => Requests.Length == 2;
    internal static Position Point(WalnutSource source) => source switch
    {
        WalnutSource.Beach => new(2, 2), WalnutSource.Grove => new(5, 2),
        WalnutSource.Spring => new(5, 5), WalnutSource.Puzzle => new(2, 5),
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    internal static void Validate(WorldSnapshot world, RewardAudit audit)
    {
        var state = world.Island;
        if (state == null || state.Version < 0 || state.Version > world.Revision || state.Finds == null || state.Upgrades == null
            || state.Requests.IsDefault || state.Visitors.IsDefault || state.Balance < 0
            || state.Finds.Any(p => !Enum.IsDefined(p.Key) || !world.WasPlayer(p.Value))
            || state.Upgrades.Any(u => !Enum.IsDefined(u))
            || state.Version < state.Finds.Count + state.Upgrades.Count + state.Requests.Length
            || (world.SchemaVersion < 51 || !world.Community.Island.HasValue) && state.Version != 0
            || state.LastVisitDay < 0 || state.LastVisitDay > world.Calendar.DayId
            || (state.Open || state.LastVisitDay > 0) && !state.Upgrades.Contains(IslandUpgrade.Resort)
            || state.Visitors.Length > 2 || state.Visitors.Distinct().Count() != state.Visitors.Length
            || state.Requests.Length > 2 || !state.Requests.IsEmpty && !state.Upgrades.Contains(IslandUpgrade.Workshop))
            throw new InvalidDataException("Invalid island progress.");
        foreach (var id in state.Visitors)
        {
            var n = world.Entities!.Npcs.SingleOrDefault(n => n.Id == id);
            if (!state.Open || state.LastVisitDay != world.Calendar.DayId || world.Calendar.TimeOfDay >= 1800 || n == null
                || n != state.Visit(n, world.Community.IslandId!)) throw new InvalidDataException("Invalid resort visitor.");
        }
        for (int i = 0; i < state.Requests.Length; i++)
        {
            var c = state.Requests[i];
            if (c == null || c.DisplaySlot.HasValue || c.Item is not { Quantity: 1, Instance: null }
                || c.Item.DefinitionId != (i == 0 ? "turnip" : "egg")) throw new InvalidDataException("Invalid island delivery.");
            audit.Cost(c.CostId, c.PlayerId, c.Item, $"raccoon:{i}");
        }
    }

    internal NpcState Visit(NpcState npc, string location) => npc with
    {
        Activity = NpcActivity.Visiting, LocationId = location, Position = new(6 + Visitors.IndexOf(npc.Id), 6)
    };

    // Rotate deterministically across residents. A completed visit is never restarted on the same day.
    internal IslandState Schedule(IEnumerable<NpcState> residents, long day, bool ferry)
    {
        if (!Open || day <= LastVisitDay) return this;
        var ids = residents.OrderBy(n => n.Id).Select(n => n.Id).ToArray();
        if (!ferry || ids.Length == 0)
            return Visitors.IsEmpty ? this : this with { Visitors = [], Version = Version + 1 };
        int start = (int)((day - 1) % ids.Length);
        var selected = ids.Skip(start).Concat(ids.Take(start)).Take(2).ToImmutableArray();
        return this with { LastVisitDay = day, Visitors = selected, Version = Version + 1 };
    }

    internal static WorldSnapshot Morning(WorldSnapshot w, Guid _) =>
        w with { Island = w.Island.Schedule(w.Entities!.Npcs, w.Calendar.DayId, w.Community.Ferry) };
}

public sealed record RecordWalnut(long PlayerId, WalnutSource Source, long ExpectedVersion);
public sealed record ScheduleIslandVisitors(long ExpectedVersion, long ExpectedDayId);
public abstract record IslandCommand(Guid SessionId, long ExpectedVersion, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record SolveIslandPuzzle(Guid SessionId, long ExpectedVersion, long ExpectedMovementEpoch, string Sequence)
    : IslandCommand(SessionId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record PurchaseIslandUpgrade(Guid SessionId, long ExpectedVersion, long ExpectedMovementEpoch, IslandUpgrade Upgrade)
    : IslandCommand(SessionId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record SetResortState(Guid SessionId, long ExpectedVersion, long ExpectedMovementEpoch, bool Open)
    : IslandCommand(SessionId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record SubmitRaccoonRequest(Guid SessionId, long ExpectedVersion, long ExpectedMovementEpoch, int Slot, long ExpectedBackpackVersion)
    : IslandCommand(SessionId, ExpectedVersion, ExpectedMovementEpoch);

public sealed record GoldenWalnutFound(long PlayerId, WalnutSource Source, int Balance, long Version) : ServerEvent;
public sealed record IslandUpgradePurchased(long PlayerId, IslandUpgrade Upgrade, int Paid, int Balance, long Version) : ServerEvent;
public sealed record IslandPuzzleResolved(long PlayerId, string Puzzle, long Version) : ServerEvent;
public sealed record IslandResortStateChanged(bool Open, long Version) : ServerEvent;
public sealed record IslandVisitorScheduleChanged(long DayId, ImmutableArray<Guid> Visitors, long Version) : ServerEvent;
public sealed record RaccoonRequestChanged(string? RequestedItem, int Stage, long Version) : ServerEvent;
public sealed record RaccoonRequestCompleted(ProjectContribution Contribution, int Stage, long Version) : ServerEvent;
public sealed record SpecialCollectibleFound(long PlayerId, string Key, long Version) : ServerEvent;
