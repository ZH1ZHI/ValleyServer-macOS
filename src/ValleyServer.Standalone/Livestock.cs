using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum AnimalKind { Hen, Cow, WhiteChicken, BrownChicken, Duck, Rabbit, WhiteCow, BrownCow, Goat, Sheep, Pig }
public sealed record AnimalProduct(long DayId, ItemStack Item);
public sealed record AnimalState(Guid Id, AnimalKind Kind, Guid HomeId, long BornDayId, long DayId,
    [property: JsonRequired] long Version = 0, int Mood = 50, int Friendship = 0,
    bool Fed = false, bool Petted = false, bool GaveBirth = false, AnimalProduct? Produce = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Name { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Stall { get; init; }
    // Old saves and hand-fed animals have no reserved trough. The hay
    // has already been charged and cannot be recovered as a second item.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? TroughSlot { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? LastProducedDayId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? OwnerId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool AllowReproduction { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? ParentId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? HatchedFrom { get; init; }
    // User names also appear in chat. Keep common punctuation, spaces,
    // non-Latin letters and combining marks, without chat or item markup.
    public static bool ValidName(string name) => name.Length is > 0 and <= 24 && PlayerRoster.ValidName(name) &&
        name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '·' or '\'' or '’' ||
            char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or
                System.Globalization.UnicodeCategory.SpacingCombiningMark);

    public long Age => DayId - BornDayId;
    public bool Adult => Age >= (Ranch.Kinds.GetValueOrDefault(Kind)?.Maturity ?? 2);
    public static int Price(AnimalKind kind) => Ranch.Kinds.TryGetValue(kind, out var species)
        ? species.Price : kind == AnimalKind.Hen ? 60 : 90;
    public static string Product(AnimalKind kind) => Ranch.Kinds.TryGetValue(kind, out var species)
        ? StandardBundles.ItemId(species.Product) : kind == AnimalKind.Hen ? "egg" : "milk";
    internal static readonly ImmutableArray<ItemDefinition> Samples =
        [new("egg", "Egg", 99, Food: new(3, 6)), new("milk", "Milk", 99, Food: new(4, 8))];

    internal static bool Available(AnimalKind kind, Dictionary<string, ItemDefinition> definitions) =>
        Enum.IsDefined(kind) && definitions.TryGetValue(Product(kind), out var d) && InventoryModel.SupportsResource(d, 1)
        && definitions.TryGetValue(Ranch.Kinds.ContainsKey(kind) ? "cc-178" : "fiber", out var feed)
        && InventoryModel.SupportsResource(feed, 1)
        && (Ranch.Kinds.GetValueOrDefault(kind)?.Special is not int extra ||
            definitions.TryGetValue(StandardBundles.ItemId(extra), out var rare) && InventoryModel.SupportsResource(rare, 1));

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        var animals = world.Entities!.Animals;
        var barns = world.Entities.Buildings.Where(b => (b.IsRanch || b.Kind == BuildingKind.Barn) && b.Level > 0).ToDictionary(b => b.Id);
        if (animals.IsDefault || (world.SchemaVersion < 40 && !animals.IsEmpty)
            || world.Entities.Buildings.Any(b => b.AnimalDoorOpen && (world.SchemaVersion < 40 || !barns.ContainsKey(b.Id))))
            throw new InvalidDataException("Invalid livestock or barn door.");
        var ids = new Dictionary<Guid, AnimalState>();
        var counts = new Dictionary<Guid, int>();
        var stalls = new HashSet<(Guid, int)>();
        var troughs = new HashSet<(Guid, int)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var network = new HashSet<long> { 0 };
        foreach (var a in animals)
        {
            if (a == null || a.Id == Guid.Empty || !ids.TryAdd(a.Id, a) || !Available(a.Kind, definitions)
                || a.Name is { } name && (!Ranch.Kinds.ContainsKey(a.Kind) || !ValidName(name) || !names.Add(name))
                || !barns.TryGetValue(a.HomeId, out var barn) || a.BornDayId < 1 || a.DayId != world.Calendar.DayId
                || a.TroughSlot is int trough && (!a.Fed || !barn.IsRanch || trough < 0 || trough >= barn.Capacity ||
                    !troughs.Add((barn.Id, trough)))
                || a.Age < 0 || a.Version < a.Age || a.Version > world.Revision || a.Mood is < 0 or > 100
                || a.Friendship is < 0 or > 100 || a.GaveBirth && (a.Kind != AnimalKind.Cow || !a.Adult || !a.Fed)
                || a.Produce is { } product && (product.DayId > a.DayId ||
                    product.Item is not { Quantity: 1, Instance: null } || !Enum.IsDefined(product.Item.Quality)))
                throw new InvalidDataException("Invalid farm animal.");
            if (Ranch.Kinds.TryGetValue(a.Kind, out var species))
            {
                if (a.AllowReproduction && !Ranch.CanBreed(a, barn) ||
                    a.ParentId is Guid parent && (species.House != BuildingKind.LivestockBarn ||
                        Ranch.NetworkId(parent) == 0 || a.BornDayId <= species.Maturity + 1))
                    throw new InvalidDataException("Invalid breeding state.");
                if (!species.Accepts(barn) || a.Stall is not int slot || slot < 0 || slot >= barn.Capacity ||
                    !stalls.Add((barn.Id, slot)) || !network.Add(Ranch.NetworkId(a.Id)) ||
                    a.OwnerId is not long owner || !world.WasPlayer(owner) ||
                    a.LastProducedDayId is long last && (last < a.BornDayId + species.Maturity || last > a.DayId) ||
                    a.Produce is { } p && (a.LastProducedDayId != p.DayId || !species.Produces(p.Item.DefinitionId)))
                    throw new InvalidDataException("Invalid animal stall, tier, owner or production.");
            }
            else if (barn.IsRanch || a.Stall != null || a.OwnerId != null || a.LastProducedDayId != null ||
                a.AllowReproduction || a.ParentId.HasValue ||
                a.Produce is { } old && (old.DayId < a.BornDayId + 2 ||
                    old.Item.Quality is not (ItemQuality.Normal or ItemQuality.Gold) || old.Item.DefinitionId != Product(a.Kind)))
                throw new InvalidDataException("Invalid legacy animal.");
            int count = counts[a.HomeId] = counts.GetValueOrDefault(a.HomeId) + 1;
            if (count > barn.Capacity) throw new InvalidDataException("Overcrowded barn.");
        }
        // A sold parent can leave the farm. A resident parent must have
        // been an adult of the same species on the previous evening.
        foreach (var a in animals)
            if (a.ParentId is Guid parent && ids.TryGetValue(parent, out var mother) &&
                (mother.Kind != a.Kind || a.BornDayId - mother.BornDayId <= Ranch.Kinds[a.Kind].Maturity))
                throw new InvalidDataException("Invalid animal parent.");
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

    internal static WorldSnapshot Update(WorldSnapshot world, Guid _)
    {
        var houses = world.Entities!.Buildings.ToDictionary(b => b.Id);
        var animals = world.Entities.Animals.Select(a => Ranch.Kinds.TryGetValue(a.Kind, out var species)
            ? Ranch.Advance(a, species, houses[a.HomeId], world)
            : a.Advance(world.Calendar.DayId)).ToImmutableArray();
        return world with { Entities = world.Entities with { Animals = animals.AddRange(Ranch.Births(world, houses)) } };
    }
}

// Movement belongs to the current run. A new placement token invalidates delayed simulation updates.
public sealed record AnimalPresence(Guid AnimalId, string LocationId, Position Position, Guid Token);
public sealed record MoveAnimal(Guid AnimalId, Guid ExpectedToken, string LocationId, Position Position);
public sealed record RegisterAnimalBirth(Guid ParentId, long ExpectedVersion, long ExpectedDayId);
public sealed record RemoveAnimal(Guid AnimalId, long ExpectedVersion, string Reason);
public sealed record SetAnimalDoor(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch, bool Open)
    : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record BuyAnimal(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    AnimalKind Kind, long ExpectedWalletVersion) : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch)
{
    public string? Name { get; init; }
}
public sealed record HatchAnimal(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    int EggSlot, long ExpectedBackpackVersion) : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch);
public abstract record AnimalCommand(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public sealed record ChangeAnimalHome(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch, Guid NewHomeId,
    long ExpectedHomeVersion) : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record PetAnimal(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch)
    : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record NameOffspring(Guid SessionId, Guid AnimalId, long ExpectedVersion,
    long ExpectedMovementEpoch, string Name) : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record SetAnimalReproduction(Guid SessionId, Guid AnimalId, long ExpectedVersion,
    long ExpectedMovementEpoch, bool Allow) : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record FeedAnimal(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch, int SourceSlot,
    long ExpectedBackpackVersion) : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch)
{
    public int? TroughSlot { get; init; }
}
public enum AnimalCollection { Direct, Ground, Tool }
public sealed record CollectAnimalProduce(Guid SessionId, Guid AnimalId, long ExpectedVersion, long ExpectedMovementEpoch, int TargetSlot,
    long ExpectedBackpackVersion) : AnimalCommand(SessionId, AnimalId, ExpectedVersion, ExpectedMovementEpoch)
{
    public AnimalCollection Method { get; init; }
}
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
public sealed record AnimalGrazed(AnimalState Animal, ResourceNode Grass) : ServerEvent;
public sealed record AnimalPositionChanged(AnimalPresence? Before, AnimalPresence After) : ServerEvent;
public sealed record AnimalProduceCreated(Guid AnimalId, AnimalProduct Product, long Version) : ServerEvent;
public sealed record AnimalProduceCollected(long PlayerId, AnimalState Animal, AnimalProduct Product, Guid GrantId) : ServerEvent;
public sealed record AnimalSold(long PlayerId, AnimalState Animal, long Price, long WalletVersion) : ServerEvent;
public sealed record AnimalRemoved(AnimalState Animal, string Reason) : ServerEvent;
