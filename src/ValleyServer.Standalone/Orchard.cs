using System.Collections.Frozen;
using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// The old sample apple has its own persisted identity. Orchard fruit uses
// the same identity as a purchased apple or a bulletin board contribution.
public sealed record Orchard(int Sapling, int Fruit, int Season, int Price, int SalePrice)
{
    public const int Days = 28;
    public string SeedId { get; } = FormattableString.Invariant($"sapling-{Sapling}");
    public string ProductId { get; } = StandardBundles.ItemId(Fruit);

    public static ImmutableArray<Orchard> All { get; } =
    [
        new(628, 638, 0, 3400, 80), new(629, 634, 0, 2000, 50),
        new(630, 635, 1, 4000, 100), new(631, 636, 1, 6000, 140),
        new(632, 637, 2, 6000, 140), new(633, 613, 2, 4000, 100),
        new(69, 91, 1, 0, 150), new(835, 834, 1, 0, 130)
    ];

    public static readonly FrozenDictionary<string, Orchard> Seeds = All.ToFrozenDictionary(c => c.SeedId);
    public static readonly FrozenDictionary<string, Orchard> Products = All.ToFrozenDictionary(c => c.ProductId);
    internal static IEnumerable<ItemDefinition> Definitions => All.SelectMany(o => new[]
    {
        new ItemDefinition(o.SeedId, o.SeedId, 999, Tree: TreeKind.Orchard),
        new ItemDefinition(o.ProductId, o.ProductId, 999)
    });

    internal static IEnumerable<Position> Ring(Position center, int radius = 1)
    {
        for (int x = -radius; x <= radius; x++)
            for (int y = -radius; y <= radius; y++)
                if (x != 0 || y != 0) yield return new(center.X + x, center.Y + y);
    }
}
