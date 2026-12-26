using System.Globalization;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // The phase list is used by the client's sprite and harvest checks. The engine
    // advances the sample crops using its own definitions, seasons and soil state.
    private sealed record CropProfile(string Id, string Seed, string Harvest, int Row, int[] Phases,
        int RegrowDays = 0, bool Trellis = false);
    private static readonly CropProfile[] Profiles =
    [
        new("turnip-seed", "472", "24", 0, [1, 1, 1, 1, 99999]),
        new("bean-seed", "473", "188", 1, [1, 1, 1, 3, 4, 99999], 3, true),
        .. MarketCrop.All.Select(c => new CropProfile(c.SeedId, c.SeedNumber.ToString(CultureInfo.InvariantCulture),
            c.ProductNumber.ToString(CultureInfo.InvariantCulture), c.SeedNumber switch
            {
                427 => 26, 429 => 27, 453 => 28, 455 => 29, 431 => 30, 425 => 31, 273 => 34,
                302 => 37, 301 => 38, 299 => 39, _ => c.SeedNumber - 472
            }, [.. c.StageDays, 99999], c.RegrowDays, c.SeedNumber is 301 or 302)),
        .. SpecialCrop.All.Select(c => new CropProfile(c.SeedId, c.Seed, c.Harvest, c.Row,
            [.. c.Stages, 99999], c.Regrow))
    ];
    private static readonly Dictionary<string, CropProfile> Crops = Profiles.ToDictionary(p => p.Id);
    private static readonly Dictionary<(int, string), CropProfile> CropRows =
        Profiles.ToDictionary(p => (p.Row, p.Harvest));

    internal static void WriteFertilizer(BinaryWriter w, FertilizerState? fertilizer)
    {
        if (fertilizer?.ItemId == "fertilizer") Text(w, "(O)368");
        else if (fertilizer?.ItemId == "quality-fertilizer") Text(w, "(O)369");
        else if (fertilizer?.ItemId == "retaining-soil") Text(w, "(O)370");
        else w.Write(false);
    }

    internal static void WriteCrop(BinaryWriter w, CropState? crop, NetVersion version)
    {
        version.Write(w);
        if (crop == null || !Crops.TryGetValue(crop.SeedId, out var profile))
        {
            w.Write("");
            return;
        }
        w.Write("StardewValley.Crop");
        w.Write(profile.Phases.Length);
        Reference(w, "Netcode.NetArray`2");
        w.Write("System.Int32"); w.Write("Netcode.NetInt");
        w.Write(10);
        foreach (int days in profile.Phases) w.Write(days);
        Zeros(w, (10 - profile.Phases.Length) * 4);
        int last = profile.Phases.Length - 1;
        bool regrowing = crop.LastHarvestDayId.HasValue;
        int phase = crop.IsMature || regrowing ? last : Math.Min(last - 1, crop.Stage);
        int progress = regrowing && !crop.IsMature ? Math.Max(1, profile.RegrowDays - crop.GrowthDays)
            : phase < last ? Math.Clamp(crop.GrowthDays - profile.Phases.Take(phase).Sum(), 0, profile.Phases[phase] - 1) : 0;
        w.Write(profile.Row); w.Write(-1); w.Write(phase);
        Text(w, profile.Harvest);
        w.Write(progress);
        if (profile.Row == 23)
        {
            Text(w, profile.Seed);
            Text(w, "(O)" + crop.CropId[3..]);
        }
        else Zeros(w, 2);
        w.Write(0); // tint
        w.Write(false); w.Write(regrowing); w.Write(profile.Trellis);
        w.Write(false); w.Write(crop.IsWithered); w.Write(false);
        if (profile.Row == 23) w.Write(false); else Text(w, profile.Seed);
        w.Write(false); w.Write(0); // texture override, mod data
    }

    // Read only recognized seed identities from a freshly planted crop. No client
    // growth, harvest yield, maturity, textures or mod data enter the world.
    internal static bool ReadPlanting(ref NetReader crop, NetVersion clock, out string? definition)
    {
        definition = null;
        var version = crop.Version();
        if (version.Host > clock.Host || version.Client > clock.Client || version == default) return false;
        string type = crop.String(20);
        if (type.Length == 0) return crop.End;
        if (type != "StardewValley.Crop") return false;
        int count = crop.Int32();
        if (count is < 3 or > 6 || crop.Version() != default || !crop.Match("Netcode.NetArray`2"u8) ||
            !crop.Match("System.Int32"u8) || !crop.Match("Netcode.NetInt"u8) || crop.Int32() != 10) return false;
        // Different crops can have the same number and lengths of phases.
        // Require the row, every duration, the harvest and the seed to agree.
        Span<int> phases = stackalloc int[10];
        for (int i = 0; i < phases.Length; i++) phases[i] = crop.Int32();
        int row = crop.Int32();
        if (crop.Int32() != -1 || crop.Int32() != 0 || !crop.Boolean() ||
            !CropRows.TryGetValue((row, crop.String(20)), out var profile) ||
            !phases[..count].SequenceEqual(profile.Phases) || phases[count..].ContainsAnyExcept(0) ||
            crop.Int32() != 0) return false;
        if (row == 23)
        {
            if (!crop.Boolean() || crop.String(4) != profile.Seed || !crop.Boolean()) return false;
            string predicted = crop.String(12);
            if (!predicted.StartsWith("(O)", StringComparison.Ordinal) ||
                !SpecialCrop.WildProduct(profile.Id, "cc-" + predicted[3..])) return false;
        }
        else if (crop.Int16() != 0) return false;
        crop.Int32(); crop.Boolean(); // tint and flip are display-only
        if (crop.Boolean() || crop.Boolean() != profile.Trellis ||
            crop.Boolean() && profile.Seed is not ("427" or "429" or "453" or "455" or "425") ||
            crop.Boolean() || crop.Boolean()) return false;
        if (row == 23 ? crop.Boolean() : !crop.Boolean() || crop.String(20) != profile.Seed) return false;
        if (crop.Boolean() || crop.Int32() != 0 || !crop.End) return false;
        definition = profile.Id;
        return true;
    }
}

internal static partial class LobbyProtocol
{
    private static void AddSpecialCrops()
    {
        foreach (var crop in SpecialCrop.All)
        {
            (string name, int value, string? harvest, int category) = crop.Seed switch
            {
                "478" => ("Rhubarb Seeds", 50, "Rhubarb", -79),
                "745" => ("Strawberry Seeds", 0, "Strawberry", -79),
                "486" => ("Starfruit Seeds", 200, "Starfruit", -79),
                "494" => ("Beet Seeds", 10, "Beet", -75),
                "347" => ("Rare Seed", 200, "Sweet Gem Berry", -17),
                "499" => ("Ancient Seeds", 30, "Ancient Fruit", -79),
                "433" => ("Coffee Bean", 15, null, 0),
                "802" => ("Cactus Seeds", 0, "Cactus Fruit", -79),
                "831" => ("Taro Tuber", 20, "Taro Root", -75),
                "833" => ("Pineapple Seeds", 240, "Pineapple", -79),
                "495" => ("Spring Seeds", 35, null, 0),
                "496" => ("Summer Seeds", 55, null, 0),
                "497" => ("Fall Seeds", 45, null, 0),
                "498" => ("Winter Seeds", 30, null, 0),
                "885" => ("Fiber Seeds", 5, "Fiber", -16),
                "890" => ("Qi Bean", 1, "Qi Fruit", -79),
                "CarrotSeeds" => ("Carrot Seeds", 15, "Carrot", -75),
                "SummerSquashSeeds" => ("Summer Squash Seeds", 20, "Summer Squash", -75),
                "BroccoliSeeds" => ("Broccoli Seeds", 40, "Broccoli", -75),
                "PowdermelonSeeds" => ("Powdermelon Seeds", 20, "Powdermelon", -79),
                _ => throw new InvalidOperationException($"Missing object for {crop.Seed}")
            };
            int Sprite(string key, int start) => int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                ? index : start + crop.Row - 48;
            Objects.Add(crop.SeedId, new(Sprite(crop.Seed, 84), name, -74, value, "Seeds", Key: crop.Seed));
            if (harvest != null)
                Objects.TryAdd(crop.ProductId, new(Sprite(crop.Harvest, 80), harvest, category, crop.Price, Key: crop.Harvest));
        }
    }
}
