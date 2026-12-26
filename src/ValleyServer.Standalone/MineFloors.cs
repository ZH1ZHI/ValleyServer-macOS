using System.Collections.Frozen;
using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial record MineSite
{
    public const int LastFloor = 120;
    public static readonly ImmutableArray<MineSite> Floors =
        Enumerable.Range(1, LastFloor).Select(Create).ToImmutableArray();
    private static readonly FrozenDictionary<string, MineSite> ById = Floors.ToFrozenDictionary(s => s.LocationId, StringComparer.Ordinal);
    private static readonly FrozenDictionary<string, MineSite> ByKey = Floors.ToFrozenDictionary(s => s.Key, StringComparer.Ordinal);
    public static MineSite First => Floors[0];
    public static MineSite Second => Floors[1];
    public static MineSite? At(string? id) => id == null ? null : ById.GetValueOrDefault(id);
    internal static MineSite? FromKey(string? key) => key == null ? null : ByKey.GetValueOrDefault(key);
    public bool RestFloor => Floor % 10 == 0;
    public int StartingHealth => RestFloor ? 0 : MaxHealth;
    public bool HasNext => Floor < LastFloor;
    public bool LiftStop => Floor % 5 == 0;

    // Only map identifiers, dimensions and interaction anchors. The client
    // supplies all local content. The three zones reuse compatible layouts.
    private static MineSite Create(int floor)
    {
        int layout = floor == LastFloor ? 120 : (floor % 40) switch { 0 => 20, 30 => 10, int n => n };
        (int width, int height, int x, int y) = layout switch
        {
            1 => (20, 20, 10, 4), 2 => (35, 35, 4, 5), 3 => (35, 35, 9, 31),
            4 => (35, 35, 18, 4), 5 => (35, 35, 12, 6), 6 => (35, 45, 6, 38),
            7 => (45, 35, 27, 24), 8 => (45, 35, 20, 5), 9 => (45, 35, 19, 9),
            10 or 120 => (20, 16, 6, 6), 11 => (45, 30, 4, 5), 12 => (80, 15, 8, 4),
            13 => (35, 35, 17, 4), 14 => (50, 40, 27, 21), 15 => (40, 35, 12, 9),
            16 => (50, 30, 23, 4), 17 => (40, 50, 8, 5), 18 => (50, 40, 22, 4),
            19 => (50, 50, 4, 4), 20 => (50, 22, 6, 10), 21 => (30, 25, 7, 6),
            22 => (30, 45, 24, 22), 23 => (40, 40, 20, 9), 24 => (55, 40, 15, 5),
            25 => (45, 25, 34, 5), 26 => (40, 35, 30, 5), 27 => (55, 25, 24, 7),
            28 => (55, 50, 10, 5), 29 => (55, 50, 23, 5), 31 => (35, 30, 13, 5),
            32 => (40, 40, 19, 7), 33 => (30, 30, 13, 4), 34 => (45, 30, 10, 4),
            35 => (35, 20, 9, 7), 36 => (40, 35, 22, 6), 37 => (50, 25, 10, 4),
            38 => (40, 30, 4, 17), 39 => (20, 60, 5, 4),
            _ => throw new ArgumentOutOfRangeException(nameof(floor))
        };
        Position? elevator = layout switch
        {
            5 => new(10, 5), 10 => new(12, 5), 15 => new(7, 8), 20 => new(12, 9),
            25 => new(29, 4), 35 => new(6, 6), _ => null
        };
        bool narrow = layout is 3 or 32;
        var target = new Position(narrow ? x - 1 : x, y + 2);
        // The initial vanilla warp may briefly report (6,6). Keep the exit
        // distinct from that placeholder even on layout 39.
        var ladder = narrow ? new Position(x - 2, y + 1) : new Position(layout == 39 ? x - 1 : x + 1, y + 2);
        return new(FormattableString.Invariant($"UndergroundMine{floor}"), floor, target, ladder, layout,
            width, height, new(x, y), elevator);
    }
}
