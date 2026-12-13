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
        new("bean-seed", "473", "188", 1, [1, 1, 1, 3, 4, 99999], 2, true),
        .. MarketCrop.All.Select(c => new CropProfile(c.SeedId, c.SeedNumber.ToString(CultureInfo.InvariantCulture),
            c.ProductNumber.ToString(CultureInfo.InvariantCulture), c.SeedNumber == 453 ? 28 : c.SeedNumber - 472,
            [.. c.StageDays, 99999], c.RegrowDays))
    ];
    private static readonly Dictionary<string, CropProfile> Crops = Profiles.ToDictionary(p => p.Id);
    private static readonly Dictionary<int, CropProfile> CropRows = Profiles.ToDictionary(p => p.Row);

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
        // The two older sample crops have shortened server seasons. New
        // produce uses the full stage lengths, including multi-day phases.
        bool market = MarketCrop.Seeds.ContainsKey(crop.SeedId);
        int phase = crop.IsMature || regrowing ? last : Math.Min(last - 1, market ? crop.Stage : crop.GrowthDays);
        int progress = regrowing && !crop.IsMature ? Math.Max(1, profile.RegrowDays - crop.GrowthDays)
            : market && phase < last ? crop.GrowthDays - profile.Phases.Take(phase).Sum() : 0;
        w.Write(profile.Row); w.Write(-1); w.Write(phase);
        Text(w, profile.Harvest);
        w.Write(progress);
        Zeros(w, 2 + 4); // forage type, replacement object and tint
        w.Write(false); w.Write(regrowing); w.Write(profile.Trellis);
        w.Write(false); w.Write(crop.IsWithered); w.Write(false);
        Text(w, profile.Seed);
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
        if (count is not (5 or 6) || crop.Version() != default || !crop.Match("Netcode.NetArray`2"u8) ||
            !crop.Match("System.Int32"u8) || !crop.Match("Netcode.NetInt"u8) || crop.Int32() != 10) return false;
        // Different crops can have the same number and lengths of phases.
        // Require the row, every duration, the harvest and the seed to agree.
        Span<int> phases = stackalloc int[10];
        for (int i = 0; i < phases.Length; i++) phases[i] = crop.Int32();
        if (!CropRows.TryGetValue(crop.Int32(), out var profile) || !phases[..count].SequenceEqual(profile.Phases) ||
            phases[count..].ContainsAnyExcept(0) || crop.Int32() != -1 || crop.Int32() != 0 ||
            !crop.Boolean() || crop.String(5) != profile.Harvest || crop.Int32() != 0 || crop.Int16() != 0)
            return false;
        crop.Int32(); crop.Boolean(); // tint and flip are display-only
        if (crop.Boolean() || crop.Boolean() != profile.Trellis || crop.Boolean() || crop.Boolean() ||
            crop.Boolean() || !crop.Boolean() || crop.String(4) != profile.Seed || crop.Boolean() ||
            crop.Int32() != 0 || !crop.End) return false;
        definition = profile.Id;
        return true;
    }
}
