using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

[JsonConverter(typeof(JsonStringEnumConverter<WeatherRegion>))]
public enum WeatherRegion { Farm, Town }
[JsonConverter(typeof(JsonStringEnumConverter<WeatherKind>))]
public enum WeatherKind { Sunny, Rain, Storm, Wind, Snow }

public sealed record WeatherReading(long DayId, [property: JsonRequired] WeatherKind Kind, [property: JsonRequired] long Version);
public sealed record RegionalWeather(WeatherReading Today, WeatherReading Forecast);
public sealed record DailyLuck(long DayId, [property: JsonRequired] decimal Value, [property: JsonRequired] long Version);

public sealed record DailyConditions(ImmutableSortedDictionary<WeatherRegion, RegionalWeather> Regions, DailyLuck Luck)
{
    public RegionalWeather? ForLocation(LocationDefinition location) =>
        location.Region is WeatherRegion region ? Regions[region] : null;

    // Stable, independent draws. No process hash, transition ID, collection order or mutable RNG cursor.
    internal static uint Draw(Guid worldId, long dayId, string stream)
    {
        var key = FormattableString.Invariant($"daily-v1/{worldId:N}/{dayId}/{stream}");
        return BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    private static int Season(long dayId) => (int)((dayId - 1) / 28 % 4);

    internal static bool ValidWeather(long dayId, WeatherKind kind) => kind switch
    {
        WeatherKind.Sunny or WeatherKind.Wind => true,
        WeatherKind.Snow => Season(dayId) == 3,
        WeatherKind.Rain or WeatherKind.Storm => Season(dayId) != 3,
        _ => false
    };

    internal static bool ValidLuck(decimal value) => value is >= -0.1m and <= 0.1m && decimal.Round(value, 3) == value;

    private static WeatherReading Generate(Guid worldId, long dayId, WeatherRegion region)
    {
        uint roll = Draw(worldId, dayId, $"weather/{region}") % 100;
        var kind = (Season(dayId), roll) switch
        {
            (3, < 40) => WeatherKind.Snow,
            (1, < 15) => WeatherKind.Storm,
            (_, < 5) => WeatherKind.Storm,
            (_, < 30) => WeatherKind.Rain,
            (_, < 45) => WeatherKind.Wind,
            _ => WeatherKind.Sunny
        };
        return new(dayId, kind, 0);
    }

    public static DailyConditions Create(Guid worldId, long dayId, DailyConditions? previous = null)
    {
        if (dayId < 1 || dayId == long.MaxValue) throw new ArgumentOutOfRangeException(nameof(dayId));
        if (previous is not null && previous.Luck.DayId != dayId - 1)
            throw new ArgumentException("Expected the previous day's conditions.", nameof(previous));
        var regions = Enum.GetValues<WeatherRegion>().ToImmutableSortedDictionary(region => region, region =>
            new RegionalWeather(previous is null ? Generate(worldId, dayId, region)
                : previous.Regions[region].Forecast with { Version = 0 }, Generate(worldId, dayId + 1, region)));
        decimal luck = ((int)(Draw(worldId, dayId, "luck") % 201) - 100) / 1000m;
        return new(regions, new(dayId, luck, 0));
    }

    internal bool IsValid(long dayId, long revision)
    {
        bool Valid(WeatherReading? reading, long date) => reading is not null && reading.DayId == date
            && reading.Version >= 0 && reading.Version <= revision && ValidWeather(date, reading.Kind);
        var regions = Enum.GetValues<WeatherRegion>();
        return Luck is not null && Luck.DayId == dayId && ValidLuck(Luck.Value) && Luck.Version >= 0 && Luck.Version <= revision
            && Regions is not null && Regions.Count == regions.Length
            && regions.All(r => Regions.TryGetValue(r, out var value) && value is not null
                && Valid(value.Today, dayId) && Valid(value.Forecast, dayId + 1));
    }
}

// Host inputs use the current world day and the version of the specific field being edited.
public sealed record SetWeatherForecast(WeatherRegion Region, WeatherKind Kind, long ExpectedDayId, long ExpectedVersion);
public sealed record SetLocationWeather(WeatherRegion Region, WeatherKind Kind, long ExpectedDayId, long ExpectedVersion);
public sealed record SetDailyLuck(decimal Value, long ExpectedDayId, long ExpectedVersion);

public sealed record WeatherForecastChanged(WeatherRegion Region, WeatherReading Before, WeatherReading After) : ServerEvent;
public sealed record LocationWeatherChanged(WeatherRegion Region, WeatherReading Before, WeatherReading After) : ServerEvent;
public sealed record DailyLuckChanged(DailyLuck Before, DailyLuck After) : ServerEvent;
