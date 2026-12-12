using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum NpcActivity { Home, Working, Visiting }
public enum DialogueChoice { Greeting, Advice }
public sealed record NpcStop(int Time, string LocationId, Position Position, NpcActivity Activity);
public sealed record NpcState(Guid Id, string Name, string Home, Position HomePosition, string LocationId, Position Position,
    NpcActivity Activity, ImmutableArray<NpcStop> Schedule, long Version = 0)
{
    internal static bool ValidSchedule(ImmutableArray<NpcStop> schedule, Func<string, Position, bool> valid)
    {
        if (schedule.IsDefault || schedule.Length > 24) return false;
        int prior = 599;
        foreach (var s in schedule)
        {
            if (s == null || s.Time <= prior || s.Time > 2550 || s.Time % 100 >= 60 || s.Time % 10 != 0
                || !Enum.IsDefined(s.Activity) || !valid(s.LocationId, s.Position)) return false;
            prior = s.Time;
        }
        return true;
    }

    internal static void Validate(WorldSnapshot w, Dictionary<string, LocationDefinition> locations)
    {
        bool Valid(string name, Position p) => !string.IsNullOrWhiteSpace(name) && locations.TryGetValue(name, out var l) && l.Contains(p);
        var npcs = w.Entities!.Npcs;
        var ids = new HashSet<Guid>();
        if (npcs.IsDefault || w.SchemaVersion < 46 && npcs.Length > 0) throw new InvalidDataException("Invalid NPC collection.");
        foreach (var npc in npcs)
            if (npc == null || npc.Id == Guid.Empty || !ids.Add(npc.Id) || !PlayerRoster.ValidName(npc.Name)
                || npc.Version < 0 || npc.Version > w.Revision || !Enum.IsDefined(npc.Activity)
                || !Valid(npc.Home, npc.HomePosition) || !Valid(npc.LocationId, npc.Position) || !ValidSchedule(npc.Schedule, Valid))
                throw new InvalidDataException("Invalid NPC or schedule.");
    }

    internal bool Uses(string location) => LocationId == location || Home == location || Schedule.Any(s => s.LocationId == location);

    internal NpcState At(int time)
    {
        var stop = Schedule.LastOrDefault(s => s.Time <= time);
        return this with { LocationId = stop?.LocationId ?? Home, Position = stop?.Position ?? HomePosition,
            Activity = stop?.Activity ?? NpcActivity.Home };
    }

    internal static WorldSnapshot Morning(WorldSnapshot world, Guid _)
    {
        var entities = world.Entities!;
        if (entities.Npcs.IsEmpty) return world;
        var residents = entities.Npcs.Select(n =>
        {
            if (world.Island.Visitors.Contains(n.Id))
            {
                var visitor = world.Island.Visit(n, world.Community.IslandId!);
                return visitor == n ? n : visitor with { Version = n.Version + 1 };
            }
            var family = world.Bonds.FirstOrDefault(b => b.Other.NpcId == n.Id && b.Status == RelationshipStatus.Married);
            var head = family == null ? null : world.Players.Single(p => p.Id == family.Householder);
            var today = head == null ? n.At(600) : n with { LocationId = head.HomeLocationId,
                Position = head.BedPosition!.Value, Activity = NpcActivity.Home };
            return today == n ? n : today with { Version = n.Version + 1 };
        }).ToImmutableArray();
        return world with { Entities = entities with { Npcs = residents } };
    }
}

public sealed record DialogueContext(Guid Id, Guid NpcId, long NpcVersion, long Epoch, long EndStep);
public sealed record SpawnNpc(string Name, string Home, Position Position, long ExpectedRevision);
public sealed record AssignNpcSchedule(Guid NpcId, ImmutableArray<NpcStop> Schedule, long ExpectedVersion);
public sealed record MoveNpc(Guid NpcId, string LocationId, Position Position, NpcActivity Activity, long ExpectedVersion);
public sealed record ChangeNpcHome(Guid NpcId, string Home, Position Position, long ExpectedVersion);
public sealed record RemoveNpc(Guid NpcId, long ExpectedVersion);
public sealed record TalkToNpc(Guid SessionId, Guid NpcId, long ExpectedVersion, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record ChooseDialogueOutcome(Guid SessionId, Guid DialogueId, DialogueChoice Choice) : AwakePlayerCommand(SessionId);

public sealed record NpcSpawned(NpcState Npc) : ServerEvent;
public sealed record NpcScheduleAssigned(Guid NpcId, ImmutableArray<NpcStop> Schedule, long Version) : ServerEvent;
public sealed record NpcPositionChanged(Guid NpcId, string LocationId, Position Before, Position After, long Version) : ServerEvent;
public sealed record NpcLocationChanged(Guid NpcId, string Before, string After, Position Position, long Version) : ServerEvent;
public sealed record NpcActivityChanged(Guid NpcId, NpcActivity Before, NpcActivity After, long Version) : ServerEvent;
public sealed record NpcDialogueOutcomeApplied(Guid NpcId, long PlayerId, Guid DialogueId, DialogueChoice Choice, long DayId) : ServerEvent;
public sealed record NpcHomeChanged(Guid NpcId, string PreviousHome, string Home, Position Position, long Version) : ServerEvent;
public sealed record NpcRemoved(NpcState Npc) : ServerEvent;
