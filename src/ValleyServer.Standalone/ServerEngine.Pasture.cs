namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private const int PastureRadius = 6;
    private static readonly (int X, int Y)[] Directions = [(0, 1), (1, 0), (0, -1), (-1, 0)];

    // One step per game clock advance. Resident slots and ground produce stay
    // in the house. Only the consumed grass and the meal need persistence.
    private void AdvancePasture()
    {
        if (_animals.Count == 0) return;
        bool daylight = _calendar.TimeOfDay is >= 800 and < 1700 && _calendar.Season != 3 &&
            _conditions.Regions[WeatherRegion.Farm].Today.Kind is WeatherKind.Sunny or WeatherKind.Wind;
        var occupied = _animalPositions.Values.Where(a => a.LocationId == "Farm").Select(a => TileOf(a.Position)).ToHashSet();
        if (occupied.Count == 0 && (!daylight || !_buildings.Values.Any(h => h.IsRanch && h.AnimalDoorOpen))) return;
        var blocked = _members["Farm"].Select(id => TileOf(_online[id].Position)).ToHashSet();
        foreach (var player in _players.Values)
            if (player.Horse is { } horse) blocked.Add(TileOf(horse.Position));
        var grass = _resources.Values.Where(n => n.LocationId == "Farm" && n.Kind == ResourceNodeKind.Grass)
            .Select(n => n.Position).ToHashSet();
        // An occupant gets to leave the doorway before the next resident exits.
        // Sorting by ID also resolves races for a single patch deterministically.
        var order = _animalPositions.Values.Where(a => _animals[a.AnimalId].Stall.HasValue)
            .OrderByDescending(a => a.LocationId == "Farm").ThenBy(a => a.AnimalId).ToArray();
        foreach (var before in order)
        {
            var animal = _animals[before.AnimalId];
            var home = _buildings[animal.HomeId];
            var exit = Ranch.AnimalExit(home);
            bool leave = daylight && home.AnimalDoorOpen && home.Project == null;
            bool onFarm = before.LocationId == "Farm";
            if (!leave && !onFarm) continue;
            Position here = TileOf(before.Position);
            if (onFarm && !leave && (here == exit || _calendar.TimeOfDay >= 1900))
            {
                occupied.Remove(here);
                PositionAnimal(InBarn(animal));
                continue;
            }
            bool Free(Position p) => Math.Abs(p.X - exit.X) <= PastureRadius && Math.Abs(p.Y - exit.Y) <= PastureRadius &&
                !occupied.Contains(p) && !blocked.Contains(p) && !_options.FarmExclusions.Contains(p) &&
                BuildingState.Suitable(_locations["Farm"], p) &&
                (!_occupancy.Contains(("Farm", p)) || grass.Contains(p));
            Position next;
            if (!onFarm)
            {
                if (!Free(exit)) continue;
                next = exit;
            }
            else
            {
                int bias = (int)(DailyConditions.Draw(animal.Id, _calendar.Step, "pasture") & 3);
                if (!leave) next = Route(here, Free, p => p == exit, bias) ?? here;
                else if (!animal.Fed && grass.Contains(here)) next = here;
                else if (!animal.Fed && grass.Count > 0 && Route(here, Free, grass.Contains, bias) is Position step)
                    next = step;
                else next = Roam(here, Free, bias);
                if (next != here) occupied.Remove(here);
            }
            if (!onFarm || here != next)
            {
                occupied.Add(next);
                PositionAnimal(new(animal.Id, "Farm", next, Guid.NewGuid()));
            }
            if (leave && !animal.Fed && grass.Remove(next))
            {
                var key = ("Farm", next);
                var patch = _resources[key];
                var fed = animal with { Fed = true, Version = animal.Version + 1 };
                _animals[animal.Id] = fed;
                _resources.Remove(key);
                _occupancy.Remove(key);
                _revision++;
                Broadcast(Emit(new AnimalGrazed(fed, patch)));
            }
        }
    }

    private static Position Adjacent(Position p, int direction)
    {
        var d = Directions[direction & 3];
        return new(p.X + d.X, p.Y + d.Y);
    }

    private static Position Roam(Position start, Func<Position, bool> free, int bias)
    {
        for (int i = 0; i < 4; i++)
        {
            var next = Adjacent(start, bias + i);
            if (free(next)) return next;
        }
        return start;
    }

    // Breadth-first search is bounded to the 13 x 13 yard by the caller.
    // Re-plan after every step, so a gate or another animal may change the path.
    private static Position? Route(Position start, Func<Position, bool> free, Func<Position, bool> target, int bias)
    {
        HashSet<Position> seen = [start];
        Queue<(Position At, Position First)> queue = new();
        queue.Enqueue((start, start));
        while (queue.TryDequeue(out var current))
            for (int i = 0; i < 4; i++)
            {
                var next = Adjacent(current.At, bias + i);
                if (!seen.Add(next) || !free(next)) continue;
                var first = current.At == start ? next : current.First;
                if (target(next)) return first;
                queue.Enqueue((next, first));
            }
        return null;
    }
}
