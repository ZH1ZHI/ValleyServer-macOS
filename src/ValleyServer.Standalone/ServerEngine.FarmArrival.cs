namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    // Older farms can have a fence on a fixed map entrance. Resolve the landing
    // and commit the warp in the same engine turn without moving the obstacle.
    public Task<(CommandResult Result, Position Landing)> WarpWithFarmFallbackAsync(
        ChangePlayerLocation request, int farmWidth, int farmHeight) => InvokeAsync(() =>
    {
        var result = Dispatch(request);
        var target = request.Position;
        if (request.LocationId != "Farm" || result.Error != ErrorCode.PositionBlocked)
            return (result, target);

        var farm = _locations["Farm"];
        int width = Math.Min(farm.Width, farmWidth), height = Math.Min(farm.Height, farmHeight);
        foreach (var landing in NearbyLandings(target, width + height))
        {
            if (landing.X < 0 || landing.Y < 0 || landing.X >= width || landing.Y >= height) continue;
            var tile = TileOf(landing);
            if (tile == farm.WaterSource || _walls.Contains(tile) || _occupancy.Contains(("Farm", tile))) continue;
            return (Dispatch(request with { Position = landing }), landing);
        }
        return (result, target);
    });

    // Search one Manhattan ring at a time, keeping the client's fractional sprite offset.
    private static IEnumerable<Position> NearbyLandings(Position target, int limit)
    {
        for (int radius = 1; radius < limit; radius++)
        for (int dx = -radius; dx <= radius; dx++)
        {
            int dy = radius - Math.Abs(dx);
            yield return new(target.X + dx, target.Y - dy);
            if (dy != 0) yield return new(target.X + dx, target.Y + dy);
        }
    }
}
