using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// One supported gift suggestion per indoor resident. Scores use the farm's
// existing 100-point scale, including for saves created before birthdays.
public sealed record ResidentProfile(string Name, int Season, int Day, string PreferredItem,
    int PreferredPoints, bool Dateable = false)
{
    public static ImmutableArray<ResidentProfile> All { get; } =
    [
        new("Haley", 0, 14, "cc-421", 20, true),
        new("Shane", 0, 20, "cc-260", 20, true),
        new("Pierre", 0, 26, "turnip", 15),
        new("Emily", 0, 27, "cc-428", 20, true),
        new("Sam", 1, 17, "cc-446", 20, true),
        new("Demetrius", 1, 19, "cc-176", 15),
        new("Willy", 1, 24, "cc-276", 20),
        new("Marnie", 2, 18, "cc-428", 15),
        new("Robin", 2, 21, "cc-636", 20),
        new("Harvey", 3, 14, "cc-348", 20, true),
        new("Clint", 3, 26, "cc-62", 20)
    ];

    public static ResidentProfile? Find(string name) => All.FirstOrDefault(p => p.Name == name);
    public string SeasonName => Season switch { 0 => "spring", 1 => "summer", 2 => "fall", _ => "winter" };
    public bool IsBirthday(Calendar date) => Season == date.Season && Day == date.Day;

    public int GiftPoints(ItemStack gift, bool birthday)
    {
        int value = gift.DefinitionId == PreferredItem ? PreferredPoints : 10;
        int bonus = gift.Quality switch { ItemQuality.Silver => 1, ItemQuality.Gold => 2, ItemQuality.Iridium => 3, _ => 0 };
        return (value + bonus) * (birthday ? 2 : 1);
    }

    // One displayed heart takes 250 client points. Indoor residents currently
    // stay friends, so the last two dating hearts remain locked.
    public int ClientPoints(int points) => Math.Min(points * 25, Dateable ? 2000 : 2500);
}
