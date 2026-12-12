using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum AnimalKind { Hen, Cow }
public sealed record AnimalProduct(long DayId, ItemStack Item);
public sealed record AnimalState(Guid Id, AnimalKind Kind, Guid HomeId, long BornDayId, long DayId,
    [property: JsonRequired] long Version = 0, int Mood = 50, int Friendship = 0,
    bool Fed = false, bool Petted = false, bool GaveBirth = false, AnimalProduct? Produce = null)
{
    public long Age => DayId - BornDayId;
    public bool Adult => Age >= 2;
    public static int Price(AnimalKind kind) => kind == AnimalKind.Hen ? 60 : 90;
    public static string Product(AnimalKind kind) => kind == AnimalKind.Hen ? "egg" : "milk";
    internal static readonly ImmutableArray<ItemDefinition> Samples =
        [new("egg", "Egg", 99, Food: new(3, 6)), new("milk", "Milk", 99, Food: new(4, 8))];

    internal static bool Available(AnimalKind kind, Dictionary<string, ItemDefinition> definitions) =>
        Enum.IsDefined(kind) && definitions.TryGetValue(Product(kind), out var d) && InventoryModel.SupportsResource(d, 1)
        && definitions.TryGetValue("fiber", out var feed) && InventoryModel.SupportsResource(feed, 1);

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        var animals = world.Entities!.Animals;
        var barns = world.Entities.Buildings.Where(b => b.Kind == BuildingKind.Barn && b.Level > 0).ToDictionary(b => b.Id);
        if (animals.IsDefault || (world.SchemaVersion < 40 && !animals.IsEmpty)
            || world.Entities.Buildings.Any(b => b.AnimalDoorOpen && (world.SchemaVersion < 40 || !barns.ContainsKey(b.Id))))
            throw new InvalidDataException("Invalid livestock or barn door.");
        var ids = new HashSet<Guid>();
        var counts = new Dictionary<Guid, int>();
        foreach (var a in animals)
        {
            if (a == null || a.Id == Guid.Empty || !ids.Add(a.Id) || !Available(a.Kind, definitions)
                || !barns.TryGetValue(a.HomeId, out var barn) || a.BornDayId < 1 || a.DayId != world.Calendar.DayId
                || a.Age < 0 || a.Version < a.Age || a.Version > world.Revision || a.Mood is < 0 or > 100
                || a.Friendship is < 0 or > 100 || a.GaveBirth && (a.Kind != AnimalKind.Cow || !a.Adult || !a.Fed)
                || a.Produce is { } product && (product.DayId < a.BornDayId + 2 || product.DayId > a.DayId
                    || product.Item is not { Quantity: 1, Instance: null, Quality: ItemQuality.Normal or ItemQuality.Gold }
                    || product.Item.DefinitionId != Product(a.Kind)))
                throw new InvalidDataException("Invalid farm animal.");
            int count = counts[a.HomeId] = counts.GetValueOrDefault(a.HomeId) + 1;
            if (count > barn.Level * 2) throw new InvalidDataException("Overcrowded barn.");
        }
    }

    private AnimalState Advance(long day)
    {
        int mood = Math.Clamp(Mood + (Fed ? 8 : -12) + (Petted ? 4 : 0), 0, 100);
        var product = Produce;
        if (product == null && Fed && Age + 1 >= 2 && mood > 0)
            product = new(day, new(Product(Kind), 1, mood >= 80 ? ItemQuality.Gold : ItemQuality.Normal));
        return this with { Mood = mood, DayId = day, Version = Version + 1, Fed = false, Petted = false,
            GaveBirth = false, Produce = product };
    }

    internal static WorldSnapshot Update(WorldSnapshot world, Guid _) => world with
    {
        Entities = world.Entities! with
        {
            Animals = world.Entities.Animals.Select(a => a.Advance(world.Calendar.DayId)).ToImmutableArray()
        }
    };
}

// Movement belongs to the current run. A new placement token invalidates delayed simulation updates.
public sealed record AnimalPresence(Guid AnimalId, string LocationId, Position Position, Guid Token);
public sealed record MoveAnimal(Guid AnimalId, Guid ExpectedToken, string LocationId, Position Position);
public sealed record RegisterAnimalBirth(Guid ParentId, long ExpectedVersion, long ExpectedDayId);
public sealed record RemoveAnimal(Guid AnimalId, long ExpectedVersion, string Reason);
public sealed record SetAnimalDoor(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch, bool Open)
    : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record BuyAnimal(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    AnimalKind Kind, long ExpectedWalletVersion) : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record HatchAnimal(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    int EggSlot, long ExpectedBackpackVersion) : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch);
public abstract record AnimalCommand(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public sealed record ChangeAnimalHome(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch, Guid NewHomeId,
    long ExpectedHomeVersion) : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record PetAnimal(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch)
    : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record FeedAnimal(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch, int SourceSlot,
    long ExpectedBackpackVersion) : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record CollectAnimalProduce(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch, int TargetSlot,
    long ExpectedBackpackVersion) : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record SellAnimal(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch, long ExpectedWalletVersion)
    : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch);

public sealed record AnimalDoorChanged(long PlayerId, BuildingChange Change) : ServerEvent;
public sealed record AnimalPurchased(long PlayerId, AnimalState Animal, long Paid, long WalletVersion) : ServerEvent;
public sealed record AnimalBorn(Guid ParentId, AnimalState Animal) : ServerEvent;
public sealed record AnimalHatched(long PlayerId, AnimalState Animal, Guid ConsumptionId) : ServerEvent;
public sealed record AnimalHomeChanged(long PlayerId, AnimalState Before, AnimalState After) : ServerEvent;
public sealed record AnimalFed(long PlayerId, AnimalState Animal, Guid ConsumptionId) : ServerEvent;
public sealed record AnimalPetted(long PlayerId, AnimalState Animal) : ServerEvent;
public sealed record AnimalStateChanged(AnimalState Before, AnimalState After, string Reason) : ServerEvent;
public sealed record AnimalPositionChanged(AnimalPresence? Before, AnimalPresence After) : ServerEvent;
public sealed record AnimalProduceCreated(Guid AnimalId, AnimalProduct Product, long Version) : ServerEvent;
public sealed record AnimalProduceCollected(long PlayerId, AnimalState Animal, AnimalProduct Product, Guid GrantId) : ServerEvent;
public sealed record AnimalSold(long PlayerId, AnimalState Animal, long Price, long WalletVersion) : ServerEvent;
public sealed record AnimalRemoved(AnimalState Animal, string Reason) : ServerEvent;
