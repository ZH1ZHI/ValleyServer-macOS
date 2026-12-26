using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record StationaryCharacter(string Name, int X, int Y, Guid Key, bool Female = false, bool Teen = false);

// Original indoor routes for this sample world. No save migration or wall clock:
// projections at a given world time use the same identity and spot for every viewer.
public static class ResidentSchedule
{
    private sealed record IndoorRoute(StationaryCharacter Daytime, (int X, int Y) A,
        (int X, int Y) B, (int X, int Y) C, WeatherRegion Region = WeatherRegion.Town);

    private static readonly Dictionary<string, IndoorRoute> Residents = new(StringComparer.Ordinal)
    {
        ["SeedShop"] = new(new("Pierre", 4, 17, new("8b40f629-7cbf-46ae-93a7-b4225c5b4dc4")), (3, 17), (5, 17), (6, 17)),
        ["Saloon"] = new(new("Emily", 13, 21, new("203a7c81-9846-462d-9f90-dd0ee8b6f4cb"), Female: true), (12, 21), (14, 21), (15, 21)),
        ["FishShop"] = new(new("Willy", 5, 4, new("526577ae-b30d-4879-8b37-f4adc26cdf81")), (4, 6), (5, 6), (5, 7)),
        ["Hospital"] = new(new("Harvey", 9, 16, new("7c939382-4b3b-40cb-b6a9-9a541d7ca195")), (9, 15), (9, 14), (10, 14)),
        ["AnimalShop"] = new(new("Shane", 12, 17, new("bbd6c91c-c44f-4d43-90a7-534590de9f07")), (12, 16), (13, 16), (14, 16), WeatherRegion.Farm),
        ["Blacksmith"] = new(new("Clint", 4, 16, new("55491e63-acb6-46e9-865c-e0e7120ef120")), (3, 16), (4, 15), (5, 15)),
        ["ScienceHouse"] = new(new("Demetrius", 5, 21, new("11cc68e0-936e-48c8-bb7d-5c2917fa446f")), (4, 21), (5, 20), (6, 20)),
        ["SamHouse"] = new(new("Sam", 3, 20, new("4a75ff49-2bd3-41c7-a3a8-134ac85664ce"), Teen: true), (3, 19), (4, 19), (4, 18)),
        ["HaleyHouse"] = new(new("Haley", 1, 20, new("1bbac98d-341d-41ff-8a91-5dae5a6bd69a"), Female: true), (2, 20), (2, 19), (3, 20)),
    };

    // Each counter needs its own shopkeeper. Keep the other resident's
    // route and identity stable even when the counter closes.
    private static readonly StationaryCharacter Rancher =
        new("Marnie", 12, 14, new("78839356-e3f4-493a-8b4f-5633732317cf"), Female: true);

    private static readonly StationaryCharacter Carpenter =
        new("Robin", 8, 18, new("ab890794-9f67-4e84-91e6-fad0ed937265"), Female: true);

    public static string? NameOf(Guid id) => id == Rancher.Key ? Rancher.Name : id == Carpenter.Key ? Carpenter.Name :
        Residents.Values.FirstOrDefault(route => route.Daytime.Key == id)?.Daytime.Name;

    public static ImmutableArray<StationaryCharacter> ResidentsAt(string location, Calendar date, DailyConditions conditions)
    {
        if (ResidentAt(location, date, conditions) is not { } resident) return [];
        bool open = RetailCatalog.WithinHours(location, date.TimeOfDay);
        return location switch
        {
            "AnimalShop" => [resident, open && RetailCatalog.RanchDay(date.DayId)
                ? Rancher : Rancher with { X = 16, Y = 17 }],
            "ScienceHouse" => [resident, open && RetailCatalog.CarpenterDay(date.DayId)
                ? Carpenter : Carpenter with { X = 12, Y = 21 }],
            _ => [resident]
        };
    }

    public static StationaryCharacter? ResidentAt(string location, Calendar date, DailyConditions conditions)
    {
        if (!Residents.TryGetValue(location, out var route)) return null;
        if (date.TimeOfDay is >= 900 and < 1700) return route.Daytime;
        var weather = conditions.Regions[route.Region].Today.Kind;
        int wet = weather is WeatherKind.Rain or WeatherKind.Storm or WeatherKind.Snow ? 1 : 0;
        int evening = date.TimeOfDay >= 1700 ? 1 : 0;
        var spot = ((date.DayId - 1 + evening + wet) % 3) switch
        {
            0 => route.A,
            1 => route.B,
            _ => route.C
        };
        return route.Daytime with { X = spot.X, Y = spot.Y };
    }
}
