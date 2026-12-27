using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record RanchSpecies(AnimalKind Kind, string Key, string Name, BuildingKind House, int Tier,
    int Price, int Maturity, int Interval, int Product, int? Special = null, string? Tool = null)
{
    public bool Accepts(BuildingState house) => house.Kind == House && house.Level >= Tier;
    public bool Produces(string item) => item == StandardBundles.ItemId(Product) ||
        Special is int special && item == StandardBundles.ItemId(special);
}

public sealed record RanchProduct(int Number, string Name, int Category, int Price, int Food = -300)
{
    public string ItemId => StandardBundles.ItemId(Number);
}

public static partial class Ranch
{
    public static readonly ImmutableArray<RanchSpecies> Species =
    [
        new(AnimalKind.WhiteChicken, "chicken", "White Chicken", BuildingKind.Coop, 1, 800, 3, 1, 176, 174),
        new(AnimalKind.BrownChicken, "brown-chicken", "Brown Chicken", BuildingKind.Coop, 1, 800, 3, 1, 180, 182),
        new(AnimalKind.Duck, "duck", "Duck", BuildingKind.Coop, 2, 1200, 5, 2, 442, 444),
        new(AnimalKind.Rabbit, "rabbit", "Rabbit", BuildingKind.Coop, 3, 8000, 6, 4, 440, 446),
        new(AnimalKind.WhiteCow, "cow", "White Cow", BuildingKind.LivestockBarn, 1, 1500, 5, 1, 184, 186, "milk-pail"),
        new(AnimalKind.BrownCow, "brown-cow", "Brown Cow", BuildingKind.LivestockBarn, 1, 1500, 5, 1, 184, 186, "milk-pail"),
        new(AnimalKind.Goat, "goat", "Goat", BuildingKind.LivestockBarn, 2, 4000, 5, 2, 436, 438, "milk-pail"),
        new(AnimalKind.Sheep, "sheep", "Sheep", BuildingKind.LivestockBarn, 3, 8000, 4, 3, 440, Tool: "shears"),
        new(AnimalKind.Pig, "pig", "Pig", BuildingKind.LivestockBarn, 3, 16000, 10, 1, 430)
    ];

    public static readonly ImmutableDictionary<AnimalKind, RanchSpecies> Kinds = Species.ToImmutableDictionary(x => x.Kind);
    public static readonly ImmutableDictionary<string, RanchProduct> Products = new RanchProduct[]
    {
        new(176, "Egg", -5, 50, 10), new(180, "Egg", -5, 50, 10),
        new(174, "Large Egg", -5, 95, 15), new(182, "Large Egg", -5, 95, 15),
        new(184, "Milk", -6, 125, 15), new(186, "Large Milk", -6, 190, 20),
        new(436, "Goat Milk", -6, 225, 25), new(438, "L. Goat Milk", -6, 345, 35),
        new(440, "Wool", -18, 340), new(442, "Duck Egg", -5, 95, 15),
        new(444, "Duck Feather", -18, 250), new(446, "Rabbit's Foot", -18, 565),
        new(430, "Truffle", -17, 625, 5)
    }.ToImmutableDictionary(x => x.ItemId);

    internal static IEnumerable<ItemDefinition> Definitions =>
        Products.Values.OrderBy(p => p.Number).Select(p => new ItemDefinition(p.ItemId, p.Name, 999))
            .Append(new("grass-starter", "Grass Starter", 999))
            .Append(new("scythe", "Scythe", 1))
            .Append(new("milk-pail", "Milk Pail", 1)).Append(new("shears", "Shears", 1));

    public static Position TroughPosition(BuildingKind house, int slot) =>
        new((house == BuildingKind.Coop ? 6 : 8) + slot, 3);

    public static Position StallPosition(BuildingKind house, int stall) => house == BuildingKind.Coop
        ? new(3 + stall % 6 * 2, 7 - stall / 6 * 2)
        : new(7 + stall % 5 * 2, 12 - stall / 5 * 2);

    // No separate pickup is saved. The object beside a fixed stall lives
    // only as long as this precise animal has unclaimed ground produce.
    public static Position? GroundTile(AnimalState animal)
    {
        if (animal.Produce == null || animal.Stall is not int slot ||
            !Kinds.TryGetValue(animal.Kind, out var species) || species.Tool != null) return null;
        var stall = StallPosition(species.House, slot);
        return stall with { X = stall.X + 1 };
    }

    // Keep a stable positive network ID when players rejoin in another order.
    public static long NetworkId(Guid id) =>
        System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(id.ToByteArray()) & long.MaxValue;

    internal static AnimalState Advance(AnimalState animal, RanchSpecies species, BuildingState home, WorldSnapshot w)
    {
        long day = w.Calendar.DayId;
        int mood = Math.Clamp(animal.Mood + (animal.Fed ? 8 : -18) + (animal.Petted ? 4 : -2), 0, 100);
        int friendship = Math.Max(0, animal.Friendship - (animal.Fed ? 0 : 2));
        var product = animal.Produce;
        var last = animal.LastProducedDayId;
        bool canDig = home.AnimalDoorOpen && w.Calendar.Season != 3 &&
            w.Conditions.Regions[WeatherRegion.Farm].Today.Kind is WeatherKind.Sunny or WeatherKind.Wind;
        if (animal.Fed && mood > 0 && product == null && day - animal.BornDayId >= species.Maturity &&
            (last == null || day - last >= species.Interval) && (animal.Kind != AnimalKind.Pig || canDig))
        {
            // One deterministic draw per eligible day. Retried saves cannot reroll a rare product.
            uint draw = DailyConditions.Draw(w.WorldId, day, $"produce/{animal.Id:N}");
            int chance = animal.Kind is AnimalKind.Rabbit or AnimalKind.Duck ? friendship / 3 : friendship;
            int number = species.Special is int special && mood >= 70 && friendship >= 25 && draw % 100 < chance
                ? special : species.Product;
            var quality = (friendship, mood) switch
            {
                (>= 90, >= 90) => ItemQuality.Iridium, (>= 60, >= 75) => ItemQuality.Gold,
                (>= 30, >= 60) => ItemQuality.Silver, _ => ItemQuality.Normal
            };
            product = new(day, new(StandardBundles.ItemId(number), 1, quality));
            last = day;
        }
        return animal with { DayId = day, Version = animal.Version + 1, Fed = false, TroughSlot = null, Petted = false,
            Friendship = friendship, Mood = mood, Produce = product, LastProducedDayId = last };
    }
}
