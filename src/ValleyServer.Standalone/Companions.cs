using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum PetKind { Cat, Dog }
public sealed record PetState(Guid Id, PetKind Kind, string Name, long AdoptedDayId,
    [property: JsonRequired] long Version = 0, int Friendship = 0, bool BowlFull = false);
public sealed record HorseState(Guid Id, Guid StableId, Position Position, [property: JsonRequired] long Version = 0);

internal static class Companions
{
    internal static void Validate(WorldSnapshot w, Dictionary<string, LocationDefinition> locations)
    {
        var ids = new HashSet<Guid>();
        var stables = new HashSet<Guid>();
        foreach (var p in w.Players)
        {
            if (p.Pet is { } pet && (w.SchemaVersion < 41 || pet.Id == Guid.Empty || !ids.Add(pet.Id)
                || !PlayerRoster.ValidName(pet.Name) || !Enum.IsDefined(pet.Kind) || pet.AdoptedDayId < 1
                || pet.AdoptedDayId > w.Calendar.DayId || pet.Version < 0 || pet.Version > w.Revision
                || pet.Friendship is < 0 or > 100 || pet.Friendship % 5 != 0
                || pet.Friendship / 5 > w.Calendar.DayId - pet.AdoptedDayId
                || pet.Version < pet.Friendship / 5 * 2 + (pet.BowlFull ? 1 : 0)))
                throw new InvalidDataException("Invalid pet.");
            if (p.Horse is { } h && (w.SchemaVersion < 41 || h.Id == Guid.Empty || !ids.Add(h.Id)
                || h.Version < 0 || h.Version > w.Revision || !stables.Add(h.StableId)
                || !w.Entities!.Buildings.Any(b => b.Id == h.StableId && b.Kind == BuildingKind.Stable && b.Level > 0)
                || !locations.TryGetValue("Farm", out var farm) || !farm.Contains(h.Position)))
                throw new InvalidDataException("Invalid horse or stable.");
        }
    }

    internal static WorldSnapshot Advance(WorldSnapshot w, Guid _) => w with
    {
        Players = w.Players.Select(p => p.Pet is { BowlFull: true } pet
            ? p with { Pet = pet with { Version = pet.Version + 1, BowlFull = false, Friendship = Math.Min(100, pet.Friendship + 5) } }
            : p).ToImmutableArray()
    };
}

public sealed record AdoptPet(Guid SessionId, PetKind Kind, string Name, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record FillPetBowl(Guid SessionId, Guid PetId, long ExpectedVersion, long ExpectedMovementEpoch,
    long ExpectedBackpackVersion, long ExpectedPowerVersion) : AwakePlayerCommand(SessionId);
public sealed record AssignHorse(Guid StableId, long? PlayerId, long ExpectedRevision);
public sealed record MountHorse(Guid SessionId, Guid HorseId, long ExpectedHorseVersion, long ExpectedMountVersion,
    long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record DismountHorse(Guid SessionId, Guid HorseId, long ExpectedMountVersion) : AwakePlayerCommand(SessionId);

public sealed record PetAdopted(long PlayerId, PetState Pet) : ServerEvent;
public sealed record PetFriendshipChanged(long PlayerId, PetState Before, PetState After) : ServerEvent;
public sealed record PetBowlFilled(long PlayerId, PetState Pet, bool Full) : ServerEvent;
public sealed record HorseOwnershipChanged(long? PreviousOwnerId, long? OwnerId, HorseState Horse) : ServerEvent;
public sealed record HorseLocationChanged(long PlayerId, HorseState Before, HorseState After) : ServerEvent;
public sealed record PlayerMountChanged(long PlayerId, Guid? Before, Guid? After, long MountVersion, string Reason) : ServerEvent;
