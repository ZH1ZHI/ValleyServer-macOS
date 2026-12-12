using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// The top-left planting's consumption ID identifies the group without another random draw.
public sealed record GiantCrop(Guid Id, Position Origin, long FormedDayId)
{
    internal static IEnumerable<Position> Area(Position origin)
    {
        for (int y = 0; y < 3; y++)
            for (int x = 0; x < 3; x++)
                yield return new(origin.X + x, origin.Y + y);
    }

    internal static ImmutableArray<SoilTile> FormGiantCrops(ImmutableArray<SoilTile> previous,
        ImmutableArray<SoilTile> morning, Dictionary<string, CropDefinition> seeds, long day)
    {
        // CaptureSoil establishes location, row, column order. Earlier squares claim overlaps first.
        var candidates = new Dictionary<(string, Position), int>();
        for (int i = 0; i < morning.Length; i++)
        {
            var tile = morning[i];
            if (tile.Giant is null && tile.Crop is { IsMature: true } crop && seeds[crop.SeedId].GiantYield > 0)
                candidates.Add((tile.LocationId, tile.Position), i);
        }
        if (candidates.Count < 9) return morning;
        var result = morning.ToBuilder();
        var members = new List<int>(9);
        foreach (var tile in morning)
        {
            if (!candidates.ContainsKey((tile.LocationId, tile.Position))) continue;
            members.Clear();
            foreach (var position in Area(tile.Position))
            {
                if (!candidates.TryGetValue((tile.LocationId, position), out int index)
                    || morning[index].Crop!.SeedId != tile.Crop!.SeedId) break;
                members.Add(index);
            }
            if (members.Count != 9) continue;
            var giant = new GiantCrop(tile.Crop!.ConsumptionId, tile.Position, day);
            foreach (int index in members)
            {
                var member = morning[index];
                candidates.Remove((member.LocationId, member.Position));
                result[index] = member with { Giant = giant, Version = checked(previous[index].Version + 1) };
            }
        }
        return result.ToImmutable();
    }

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        var tiles = world.Entities!.Soil;
        if (tiles.IsDefaultOrEmpty) return;
        foreach (var group in tiles.Where(t => t.Giant != null).GroupBy(t => t.Giant!.Id))
        {
            var first = group.First();
            var giant = first.Giant!;
            var expected = Area(giant.Origin).ToHashSet();
            if (world.SchemaVersion < 27 || giant.FormedDayId > world.Calendar.DayId
                || !group.Any(t => t.Position == giant.Origin && t.Crop?.ConsumptionId == giant.Id)
                || group.Any(t => t.LocationId != first.LocationId || t.Giant != giant || !expected.Remove(t.Position)
                    || t.Crop is not { IsMature: true } crop || crop.MaturedDayId > giant.FormedDayId
                    || crop.SeedId != first.Crop?.SeedId || definitions[crop.SeedId].Crop!.GiantYield <= 0)
                || expected.Count != 0)
                throw new InvalidDataException("Invalid giant crop footprint.");
        }
    }
}

public sealed record GiantCropFormed(long DayId, ImmutableArray<SoilTile> Tiles) : ServerEvent;
public sealed record GiantCropHarvested(long PlayerId, GiantCrop Giant, ImmutableArray<SoilTile> Before,
    ImmutableArray<SoilTile> After, ItemStack Produce, Guid GrantId) : ServerEvent;
