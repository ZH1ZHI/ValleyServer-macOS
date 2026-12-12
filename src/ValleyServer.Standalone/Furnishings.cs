using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum FixtureKind { Furniture, Fence, Gate }
public sealed record FixtureState(FixtureKind Kind, [property: JsonRequired] int Rotation = 0,
    [property: JsonRequired] int Durability = 0, [property: JsonRequired] bool Open = false)
{
    public const int Life = 7;
    internal bool Blocks => Kind != FixtureKind.Furniture && Durability > 0 && !Open;
    internal static FixtureState New(FixtureKind kind) => new(kind, Durability: kind == FixtureKind.Furniture ? 0 : Life);
    internal static readonly ImmutableArray<ItemDefinition> Samples =
    [
        new("chair", "Chair", 99, PlaceableObject: true, Fixture: FixtureKind.Furniture),
        new("table", "Table", 99, PlaceableObject: true, Fixture: FixtureKind.Furniture),
        new("fence", "Fence", 99, PlaceableObject: true, Fixture: FixtureKind.Fence),
        new("gate", "Gate", 99, PlaceableObject: true, Fixture: FixtureKind.Gate)
    ];

    internal static bool Home(LocationDefinition location, IEnumerable<BuildingState> buildings) =>
        location.Id == "Cabin" || location.BuildingId is Guid id && buildings.Any(b => b.Id == id && b.Kind == BuildingKind.House);

    internal static void Validate(WorldSnapshot w, Dictionary<string, LocationDefinition> locations,
        Dictionary<string, ItemDefinition> definitions)
    {
        var buildings = w.Entities!.Buildings;
        foreach (var room in locations.Values)
            if (room.Style is { } style && (w.SchemaVersion < 38 || !Home(room, buildings)
                || style.Version < 1 || style.Version > w.Revision || style.Floor is < 0 or > 255
                || style.Wallpaper is < 0 or > 255 || style.Renovated && room.Width <= 4))
                throw new InvalidDataException("Invalid house decoration.");
        if (w.Entities.Objects.IsDefaultOrEmpty) return;
        foreach (var obj in w.Entities.Objects)
        {
            var kind = definitions[obj.ReturnItem.DefinitionId].Fixture;
            if (kind != obj.Fixture?.Kind) throw new InvalidDataException("Fixture type mismatch.");
            if (obj.Fixture is not { } f) continue;
            var location = locations[obj.LocationId];
            if (w.SchemaVersion < 38 || obj.Version > w.Revision || f.Rotation is < 0 or > 3
                || f.Durability is < 0 or > Life || f.Open && (f.Kind != FixtureKind.Gate || f.Durability == 0)
                || (f.Kind == FixtureKind.Furniture
                    ? !Home(location, buildings) || f.Durability != 0
                        || w.Players.Any(p => p.HomeLocationId == location.Id && p.BedPosition == obj.Position)
                    : location.Id != "Farm" || f.Rotation != 0 || !BuildingState.Suitable(location, obj.Position)))
                throw new InvalidDataException("Invalid furniture, gate or fence.");
        }
    }

    internal static WorldSnapshot Weather(WorldSnapshot world, Guid _)
    {
        var entities = world.Entities!;
        if (!entities.Objects.Any(o => o.Fixture?.Durability > 0)) return world;
        var objects = entities.Objects.Select(o => o.Fixture is { Durability: > 0 } f
            ? o with { Version = o.Version + 1, Fixture = f with { Durability = f.Durability - 1, Open = f.Open && f.Durability > 1 } }
            : o).ToImmutableArray();
        return world with { Entities = entities with { Objects = objects } };
    }
}

public sealed record RoomStyle(long Version = 0, int Wallpaper = 0, int Floor = 0, bool Renovated = false);
public sealed record RenovateHouse(Guid SessionId, long ExpectedVersion, long ExpectedMovementEpoch, long ExpectedWalletVersion)
    : AwakePlayerCommand(SessionId);
public sealed record ChangeDecoration(Guid SessionId, int Wallpaper, int Floor, long ExpectedVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);

public abstract record FixtureCommand(Guid SessionId, string ObjectId, long ExpectedVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public sealed record MoveFurniture(Guid SessionId, string ObjectId, long ExpectedVersion, long ExpectedMovementEpoch,
    Position Position, int Rotation) : FixtureCommand(SessionId, ObjectId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record ToggleGate(Guid SessionId, string ObjectId, long ExpectedVersion, long ExpectedMovementEpoch,
    bool Open) : FixtureCommand(SessionId, ObjectId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record RepairFence(Guid SessionId, string ObjectId, long ExpectedVersion, long ExpectedMovementEpoch,
    int SourceSlot, long ExpectedBackpackVersion) : FixtureCommand(SessionId, ObjectId, ExpectedVersion, ExpectedMovementEpoch);

public sealed record HouseRenovated(long PlayerId, LocationDefinition Before, LocationDefinition After, long Paid) : ServerEvent;
public sealed record RoomDecorationChanged(long PlayerId, string LocationId, RoomStyle Before, RoomStyle After) : ServerEvent;
public sealed record FurniturePlaced(long PlayerId, WorldObjectState Furniture) : ServerEvent;
public sealed record FurnitureMoved(long PlayerId, WorldObjectState Before, WorldObjectState After) : ServerEvent;
public sealed record FurnitureRemoved(long PlayerId, WorldObjectState Furniture) : ServerEvent;
public sealed record FenceStateChanged(WorldObjectState? Before, WorldObjectState? After, string Reason) : ServerEvent;
public sealed record GateStateChanged(long? PlayerId, WorldObjectState Before, WorldObjectState After) : ServerEvent;
