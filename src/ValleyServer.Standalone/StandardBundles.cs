using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public sealed record StandardIngredient(int ObjectId, int Count = 1, ItemQuality Minimum = ItemQuality.Normal);
public sealed record StandardBundle(int Id, int Room, int Needed, ImmutableArray<StandardIngredient> Items, int Price = 0);

// Numeric compatibility keys for standard (not remixed) offerings. The client owns the
// translated descriptions, art and cinematics. Repeated object IDs occupy distinct slots.
public static partial class StandardBundles
{
    private static StandardBundle Set(int id, int room, int needed, params int[] objects) =>
        new(id, room, needed, objects.Select(x => new StandardIngredient(x)).ToImmutableArray());

    public static ImmutableArray<StandardBundle> All { get; } =
    [
        Set(0, 0, 4, 24, 188, 190, 192),
        Set(1, 0, 4, 256, 260, 258, 254),
        Set(2, 0, 4, 270, 272, 276, 280),
        new(3, 0, 3, [new(24, 5, ItemQuality.Gold), new(254, 5, ItemQuality.Gold),
            new(276, 5, ItemQuality.Gold), new(270, 5, ItemQuality.Gold)]),
        Set(4, 0, 5, 186, 182, 174, 438, 440, 442),
        Set(5, 0, 6, 432, 428, 426, 424, 340, 344, 613, 634, 635, 636, 637, 638),
        Set(6, 2, 4, 145, 143, 706, 699),
        Set(7, 2, 4, 136, 142, 700, 698),
        Set(8, 2, 4, 131, 130, 150, 701),
        Set(9, 2, 3, 140, 132, 148),
        Set(10, 2, 4, 128, 156, 164, 734),
        Set(11, 2, 5, 715, 716, 717, 718, 719, 720, 721, 722, 723, 372),
        Set(13, 1, 4, 16, 18, 20, 22),
        Set(14, 1, 3, 396, 398, 402),
        Set(15, 1, 4, 404, 406, 408, 410),
        Set(16, 1, 4, 412, 414, 416, 418),
        new(17, 1, 4, [new(388, 99), new(388, 99), new(390, 99), new(709, 10)]),
        Set(19, 1, 5, 88, 90, 78, 420, 422, 724, 725, 726, 257),
        Set(20, 3, 3, 334, 335, 336),
        Set(21, 3, 4, 80, 86, 84, 82),
        new(22, 3, 2, [new(766, 99), new(767, 10), new(768), new(769)]),
        new(23, 4, 1, [], 2500), new(24, 4, 1, [], 5000), new(25, 4, 1, [], 10000), new(26, 4, 1, [], 25000),
        Set(31, 5, 6, 724, 259, 430, 376, 228, 194),
        Set(32, 5, 4, 422, 392, 702, 536),
        Set(33, 5, 4, 725, 348, 446, 637),
        Set(34, 5, 6, 420, 397, 421, 444, 62, 266),
        new(35, 5, 3, [new(262, 10), new(178, 10), new(613, 3)])
    ];

    public static StandardBundle? Find(int id) => All.FirstOrDefault(b => b.Id == id);
    public static Position Note(int room) => room switch
    {
        0 => new(14, 5), 1 => new(14, 23), 2 => new(40, 10),
        // The bulletin icon is on Front at (46,11). Only the tile
        // directly below it is actionable from the walkable aisle.
        3 => new(63, 14), 4 => new(55, 6), 5 => new(46, 12),
        _ => throw new ArgumentOutOfRangeException(nameof(room))
    };
    public static string ItemId(int objectId) => objectId switch
    {
        24 => "turnip", 188 => "bean", 388 => "wood", 390 => "stone",
        _ => FormattableString.Invariant($"cc-{objectId}")
    };
    public static ImmutableArray<int> ObjectIds { get; } = All.SelectMany(b => b.Items.Select(i => i.ObjectId))
        .Concat([337, 787]).Distinct().Order().ToImmutableArray();
    public static ImmutableArray<ItemDefinition> Definitions { get; } = ObjectIds.Where(x => x is not (24 or 188 or 388 or 390))
        .Select(x => new ItemDefinition(ItemId(x), $"Offering {x}", 999)).ToImmutableArray();

    private static readonly ImmutableArray<ItemDefinition> FarmMaterials =
        [.. new[] { 881, 851, 852, 719, 770, 92, 330 }.Select(id => new ItemDefinition(ItemId(id), ItemId(id), 999))];

    public static WorldSnapshot WithDefinitions(WorldSnapshot world)
    {
        var entities = world.Entities!;
        var known = entities.ItemDefinitions.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var extra = Definitions.Concat(MarketCrop.All.Select(c => c.Definition))
            .Concat(MarketCrop.All.Select(c => new ItemDefinition(c.ProductId, c.ProductId, 999)))
            .Concat(Workshop.Definitions).Concat(Ranch.Definitions).Concat(FarmMaterials).Concat(SpecialCrop.Definitions).Concat(Orchard.Definitions).Concat(Woodlot.Definitions).Append(FertilizerState.Quality)
            .Where(d => known.Add(d.Id)).ToArray();
        return extra.Length == 0 ? world : world with { Entities = entities with
            { ItemDefinitions = entities.ItemDefinitions.AddRange(extra) } };
    }
}

public sealed partial record RestorationState
{
    public long Version { get; init; }
    public ImmutableDictionary<long, long> ScrollDays { get; init; } = ImmutableDictionary<long, long>.Empty;
    public ImmutableSortedSet<long> Readers { get; init; } = [];
    public ImmutableDictionary<int, ImmutableArray<int>> Slots { get; init; } = ImmutableDictionary<int, ImmutableArray<int>>.Empty;
    public long ScrollDay(long playerId) => ScrollDays.GetValueOrDefault(playerId);
    public bool CanRead(long playerId) => Readers.Contains(playerId);
    public bool Completed(int bundleId) => Slots.TryGetValue(bundleId, out var entries) &&
        StandardBundles.Find(bundleId) is { } bundle && entries.Length == bundle.Needed;
    public bool RoomComplete(int room) => room is >= 0 and <= 5 &&
        StandardBundles.All.Where(b => b.Room == room).All(b => Completed(b.Id));
    [JsonIgnore] public int CompletedCount => StandardBundles.All.Count(b => Completed(b.Id));
    public bool RoomUnlocked(int room) => room switch
    {
        1 => true, 0 or 2 => CompletedCount >= 1, 3 => CompletedCount >= 2,
        5 => CompletedCount >= 3, 4 => CompletedCount >= 4, _ => false
    };
    [JsonIgnore] public bool Complete => CompletedCount == StandardBundles.All.Length;
}
