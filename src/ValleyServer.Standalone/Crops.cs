using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public sealed record CropDefinition(string Id, ImmutableArray<int> Seasons, ImmutableArray<int> StageDays,
    int Yield = 1, int RegrowDays = 0, int GiantYield = 0)
{
    internal static readonly ImmutableArray<ItemDefinition> Samples =
    [
        new("turnip", "Sample turnip", 99), new("bean", "Sample bean", 99),
        new("turnip-seed", "Sample turnip seed", 99, Crop: new("turnip", [0], [1, 2], GiantYield: 12)),
        new("bean-seed", "Sample bean seed", 99, Crop: new("bean", [0, 1], [1, 2, 1], Yield: 2, RegrowDays: 2))
    ];

    internal bool CanProduce(ItemDefinition item) => item.Id == Id && item.MaxStack >= Math.Max(Yield, GiantYield)
        && !item.IsInstance && (item.Crop is null || item.Id == "seed-433" && item.Crop.Id == Id) && !item.PlaceableObject && item.ChestCapacity is null
        && item.Tree is null && item.Fertilizer is null && item.Equipment is null && item.WaterCapacity is null;

    internal bool Valid() => ItemFlowModel.ValidReference(Id) && Yield > 0 && RegrowDays >= 0
        && GiantYield >= 0 && (GiantYield == 0 || RegrowDays == 0) && !Seasons.IsDefaultOrEmpty
        && Seasons.All(s => s is >= 0 and <= 3) && Seasons.Distinct().Count() == Seasons.Length
        && !StageDays.IsDefaultOrEmpty && StageDays.All(d => d > 0) && StageDays.Sum(d => (long)d) <= int.MaxValue;

    internal bool InSeason(long dayId) => Seasons.Contains((int)((dayId - 1) / 28 % 4));

    internal long? FirstWitherDay(long planted, long today)
    {
        long boundary = ((planted - 1) / 28 + 1) * 28 + 1;
        for (int i = 0; i < 4 && boundary <= today; i++, boundary += 28)
            if (!InSeason(boundary)) return boundary;
        return null;
    }

    internal int StageAt(int days, bool regrowing)
    {
        if (regrowing) return days == RegrowDays ? StageDays.Length : StageDays.Length - 1;
        int stage = 0;
        foreach (int duration in StageDays)
        {
            if (days < duration) break;
            days -= duration;
            stage++;
        }
        return stage;
    }
}

public sealed record CropState(string SeedId, string CropId, long PlayerId, Guid ConsumptionId, long PlantedDayId,
    [property: JsonRequired] int GrowthDays, [property: JsonRequired] int Stage,
    [property: JsonRequired] int FertilizedDays, long? MaturedDayId)
{
    public long? LastHarvestDayId { get; init; }
    public long? WitheredDayId { get; init; }
    // Record actual growing days. A dry day, a fertilizer swap on the day
    // of harvest and a previous harvest cannot raise the quality.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int QualityFertilizedDays { get; init; }
    internal ItemQuality HarvestQuality => GrowthDays == 0 || FertilizedDays < GrowthDays ? ItemQuality.Normal :
        QualityFertilizedDays == GrowthDays ? ItemQuality.Gold : ItemQuality.Silver;
    public bool IsWithered => WitheredDayId.HasValue;
    public bool IsMature => !IsWithered && MaturedDayId.HasValue;

    internal static string Destination(SoilTile tile) =>
        FormattableString.Invariant($"plant:{tile.LocationId}:{tile.Position.X}:{tile.Position.Y}");

    // The soil still represents the closing day, even though the draft calendar is already tomorrow.
    internal CropState AdvanceCropGrowth(CropDefinition definition, SoilTile tile, long morning)
    {
        if (IsWithered) return this;
        bool indoor = tile.LocationId == "Greenhouse";
        if (!indoor && !definition.InSeason(morning)) return this with { WitheredDayId = morning };
        if (IsMature || !tile.IsWet && SeedId != "seed-885" || !indoor && !definition.InSeason(morning - 1)) return this;
        int days = GrowthDays + 1;
        int stage = definition.StageAt(days, LastHarvestDayId.HasValue);
        return this with
        {
            GrowthDays = days, Stage = stage,
            FertilizedDays = FertilizedDays + (tile.Fertilizer?.Kind is FertilizerKind.Basic or FertilizerKind.Quality ? 1 : 0),
            QualityFertilizedDays = QualityFertilizedDays + (tile.Fertilizer?.Kind == FertilizerKind.Quality ? 1 : 0),
            MaturedDayId = stage == definition.StageDays.Length ? morning : null
        };
    }

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        var tiles = world.Entities!.Soil;
        if (tiles.IsDefaultOrEmpty) return;
        var pending = new Dictionary<Guid, SoilTile>();
        foreach (var tile in tiles)
        {
            if (tile.Crop is not { } c) continue;
            bool indoor = tile.LocationId == "Greenhouse";
            if (world.SchemaVersion < 26 || tile.Version <= c.GrowthDays || string.IsNullOrWhiteSpace(c.SeedId)
                || !definitions.TryGetValue(c.SeedId, out var seed) || seed.Crop is not { } def || SpecialCrop.Pick(c.SeedId, def.Id, c.ConsumptionId) != c.CropId
                || c.PlantedDayId < tile.TilledDayId || c.PlantedDayId > world.Calendar.DayId || !indoor && (!def.InSeason(c.PlantedDayId) || c.SeedId == "seed-802")
                || c.GrowthDays < 0 || c.GrowthDays > (c.LastHarvestDayId.HasValue ? def.RegrowDays : def.StageDays.Sum())
                || c.Stage != def.StageAt(c.GrowthDays, c.LastHarvestDayId.HasValue)
                || (c.LastHarvestDayId is long harvested && (def.RegrowDays == 0
                    || harvested < c.PlantedDayId + def.StageDays.Sum() || harvested > world.Calendar.DayId))
                || c.FertilizedDays < 0 || c.FertilizedDays > c.GrowthDays
                || c.QualityFertilizedDays < 0 || c.QualityFertilizedDays > c.FertilizedDays
                || c.MaturedDayId.HasValue != (c.Stage == def.StageDays.Length)
                || c.WitheredDayId != (indoor ? null : def.FirstWitherDay(c.PlantedDayId, world.Calendar.DayId))
                || (c.WitheredDayId is long dead && (c.MaturedDayId >= dead || c.LastHarvestDayId >= dead
                    || (c.LastHarvestDayId ?? c.PlantedDayId) + c.GrowthDays >= dead))
                || (c.LastHarvestDayId ?? c.PlantedDayId) + c.GrowthDays > (c.MaturedDayId ?? world.Calendar.DayId)
                || (c.MaturedDayId is long day && (day > world.Calendar.DayId || !indoor && !def.InSeason(day - 1)))
                || !world.WasPlayer(c.PlayerId) || !pending.TryAdd(c.ConsumptionId, tile))
                throw new InvalidDataException("Invalid planted crop.");
        }
        if (pending.Count == 0) return;
        foreach (var flow in world.ItemFlows!)
        {
            if (!pending.Remove(flow.OperationId, out var tile)) continue;
            var crop = tile.Crop!;
            if (flow.Kind != ItemFlowKind.Consume || flow.Item.DefinitionId != crop.SeedId || flow.Item.Quantity != 1
                || flow.Change.InventoryId != InventoryModel.BackpackId(crop.PlayerId) || flow.RuleReference != Destination(tile))
                throw new InvalidDataException("Seed consumption mismatch.");
        }
        if (pending.Count > 0) throw new InvalidDataException("Missing seed consumption.");
    }
}

public sealed record PlantCrop(Guid SessionId, Position Target, int SourceSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedSoilVersion)
    : SoilItemAction(SessionId, Target, SourceSlot, ExpectedBackpackVersion, ExpectedMovementEpoch, ExpectedSoilVersion);
public sealed record CropPlanted(long PlayerId, SoilTile Before, SoilTile After) : ServerEvent;
public sealed record CropGrowthChange(SoilTile Before, SoilTile After);
public sealed record CropGrowthAdvanced(long DayId, ImmutableArray<CropGrowthChange> Changes) : ServerEvent;
public sealed record CropMatured(long DayId, ImmutableArray<SoilTile> Tiles) : ServerEvent;

public sealed record HarvestCrop(Guid SessionId, Position Target, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedSoilVersion) : SoilAction(SessionId, Target, ExpectedMovementEpoch, ExpectedSoilVersion);
public sealed record CropHarvested(long PlayerId, SoilTile Before, SoilTile After, ItemStack Produce, Guid GrantId) : ServerEvent;
public sealed record CropRegrowthStarted(long PlayerId, SoilTile Tile, int RequiredDays) : ServerEvent;
public sealed record RemoveCrop(Guid SessionId, Position Target, long ExpectedMovementEpoch, long ExpectedSoilVersion)
    : SoilAction(SessionId, Target, ExpectedMovementEpoch, ExpectedSoilVersion);
public sealed record CropRemoved(long PlayerId, SoilTile Before, SoilTile After) : ServerEvent;
public sealed record CropWithered(long DayId, ImmutableArray<SoilTile> Tiles) : ServerEvent;

// Trusted rule input. A seed consumption identifies one planting across all regrowth cycles.
public sealed record ResolveCropDamage(string LocationId, Position Target, long ExpectedDayId,
    long ExpectedSoilVersion, Guid ExpectedPlantingId, string Source);
public sealed record CropEaten(string Source, long DayId, SoilTile Before, SoilTile After) : ServerEvent;
