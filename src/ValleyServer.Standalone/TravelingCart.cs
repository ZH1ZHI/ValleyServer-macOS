using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Numerics;

namespace ValleyServer.Standalone;

public sealed record CartProduct(int Number, int Index, int BasePrice)
{
    public string ItemId => StandardBundles.ItemId(Number);
}

public sealed record CartOffer(int Shelf, string ItemId, int UnitPrice, int Stock);
public sealed record CartSelection(int Shelf, int Remaining);

// Vanilla 1.6.15, standard farm, normal margins, default randomization.
// The slot in the shared stock key is a position in the *entire* day's
// assortment. Skipping an unsupported item must not renumber later shelves.
public static class TravelingCart
{
    public static readonly ImmutableArray<CartProduct> Products =
    [
        // Animal and artisan options.
        new(186, 132, 190), new(182, 130, 95), new(174, 127, 95), new(438, 333, 345),
        new(440, 335, 340), new(442, 337, 95), new(432, 328, 1065), new(428, 326, 470),
        new(426, 325, 400), new(424, 324, 230), new(340, 268, 100), new(344, 272, 160),
        new(613, 479, 100), new(634, 493, 50), new(635, 494, 100), new(636, 495, 140),
        new(637, 496, 140), new(638, 497, 80),
        // Rod, mine and trap catches.
        new(145, 98, 30), new(143, 96, 200), new(706, 529, 60), new(699, 522, 150),
        new(136, 89, 100), new(142, 95, 30), new(700, 523, 75), new(698, 521, 200),
        new(131, 87, 40), new(130, 86, 100), new(150, 103, 50), new(701, 524, 75),
        new(140, 93, 105), new(132, 88, 45), new(148, 101, 85), new(128, 84, 200),
        new(164, 117, 75), new(734, 553, 75), new(156, 109, 45),
        new(715, 534, 120), new(716, 535, 75), new(717, 536, 100), new(718, 537, 50),
        new(719, 538, 30), new(720, 539, 60), new(721, 540, 65), new(722, 541, 20),
        new(723, 542, 40), new(372, 283, 50),
        // Bars, essences, bulletin board and repairs.
        new(334, 263, 60), new(335, 264, 120), new(336, 265, 250), new(337, 266, 1000),
        new(787, 579, 500), new(709, 532, 15), new(768, 568, 40), new(769, 569, 50),
        new(724, 543, 200), new(259, 199, 90), new(430, 327, 625), new(228, 170, 220),
        new(194, 137, 35), new(422, 322, 250), new(392, 292, 120), new(725, 544, 150),
        new(348, 275, 400), new(446, 339, 565), new(397, 297, 160), new(421, 321, 80),
        new(444, 338, 250), new(376, 469, 140), new(262, 202, 25), new(266, 204, 260),
        new(420, 320, 75), new(702, 525, 50)
    ];

    public static readonly FrozenDictionary<string, CartProduct> ByItem = Products.ToFrozenDictionary(p => p.ItemId);
    private static readonly FrozenDictionary<int, CartProduct> ByIndex = Products.ToFrozenDictionary(p => p.Index);

    // Eligible positions observed across standard client shop visits. Keep
    // only the selection mask. No external item database or game runtime.
    private static readonly (int Start, int End)[] Ranges =
    [
        (8,12), (40,40), (46,48), (84,104), (107,109), (117,118), (120,120), (126,127),
        (129,134), (136,186), (190,200), (202,210), (212,212), (214,214), (216,223),
        (225,225), (228,228), (230,236), (238,239), (241,243), (253,256), (258,268),
        (270,270), (272,275), (277,277), (279,283), (285,294), (296,302), (304,312),
        (314,316), (318,318), (320,322), (324,329), (331,331), (333,333), (335,335),
        (337,339), (345,346), (348,348), (353,381), (383,388), (464,482), (484,497),
        (509,512), (516,532), (534,553), (566,569), (571,573), (579,579), (602,602), (605,607)
    ];

    // Forest.GetTravelingMerchantCartTile is the anchor (23,10).
    // Only its offset (+4,+1) actually opens the Traveler menu.
    public static readonly Position Counter = new(27, 11);
    public static bool Visits(long day) => day > 0 && day % 7 is 5 or 0;
    public static long GameId(Guid id) => Math.Max(1, BinaryPrimitives.ReadInt64LittleEndian(id.ToByteArray()) & long.MaxValue);

    // XXH32 with seed 0 on five little-endian words: the day, the game
    // number divided by two, and three zero words. The client accepts
    // doubles before taking the remainders, including for 63-bit game IDs.
    private static int Seed(long game, long day)
    {
        const uint p1 = 2654435761, p2 = 2246822519, p3 = 3266489917, p4 = 668265263;
        static uint Rotate(uint x, int count) => BitOperations.RotateLeft(x, count);
        static uint Mix(uint a, uint b) => unchecked(Rotate(a + b * p2, 13) * p1);
        unchecked
        {
            uint a = (uint)(day % int.MaxValue), b = (uint)((double)(game / 2) % int.MaxValue);
            uint h = Rotate(Mix(p1 + p2, a), 1) + Rotate(Mix(p2, b), 7) +
                Rotate(Mix(0, 0), 12) + Rotate(Mix(0 - p1, 0), 18) + 20;
            h = Rotate(h, 17) * p4;
            h = (h ^ (h >> 15)) * p2;
            h = (h ^ (h >> 13)) * p3;
            return (int)(h ^ (h >> 16));
        }
    }

    public static ImmutableArray<CartOffer> Offers(Guid id, long day)
    {
        if (!Visits(day)) return [];
        var random = new Random(Seed(GameId(id), day));
        var ranked = new List<(int Order, int Index)>(334);
        int range = 0;
        for (int i = 0; i < 807; i++)
        {
            int order = random.Next();
            while (range < Ranges.Length && i > Ranges[range].End) range++;
            if (range < Ranges.Length && i >= Ranges[range].Start) ranked.Add((order, i));
        }
        ranked.Sort();
        var offers = ImmutableArray.CreateBuilder<CartOffer>();
        for (int i = 0; i < 10; i++)
        {
            int minimum = random.Next(1, 11) * 100, factor = random.Next(3, 6);
            int stock = random.NextDouble() < 0.1 ? 5 : 1;
            if (ByIndex.TryGetValue(ranked[i].Index, out var item))
                offers.Add(new(i + 1, item.ItemId, Math.Max(minimum, item.BasePrice * factor), stock));
        }
        return offers.ToImmutable();
    }

    public static ImmutableArray<CartSelection> Sold(Guid id, ShopState shop)
    {
        if (!Visits(shop.DayId) || !shop.Purchases.Any(p => ByItem.ContainsKey(p.ItemId))) return [];
        var result = ImmutableArray.CreateBuilder<CartSelection>();
        foreach (var offer in Offers(id, shop.DayId))
        {
            int taken = shop.Purchases.Where(p => p.ItemId == offer.ItemId).Sum(p => p.Quantity);
            if (taken > 0) result.Add(new(offer.Shelf, offer.Stock - taken));
        }
        return result.ToImmutable();
    }
}
