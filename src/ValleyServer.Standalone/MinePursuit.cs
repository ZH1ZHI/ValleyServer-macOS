namespace ValleyServer.Standalone;

public sealed record MineTargetMoved(string LocationId, Position Position) : ServerEvent;

public sealed partial class ServerEngine
{
    // No client map files are required. Follow the connected trail of valid
    // steps seen on this floor. A warp or a gap never opens a shortcut.
    private sealed class Pursuit(MineSite site, long day)
    {
        public long Day { get; } = day;
        public Position Target { get; private set; } = site.Target;
        private readonly HashSet<Position> trail = [site.Target];
        private readonly HashSet<Position> obstacles = [site.Entrance, site.Ladder, .. site.Veins.Select(v => v.Tile)];
        private TimeSpan elapsed;
        private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(800);

        private static Position Tile(Position pos) => new(Math.Floor(pos.X + 0.5), Math.Floor(pos.Y + 0.5));

        public void Observe(Position position)
        {
            var tile = Tile(position);
            double dx = tile.X - site.Target.X, dy = tile.Y - site.Target.Y;
            if (dx * dx + dy * dy <= 25 && tile.X >= 0 && tile.Y >= 0 && tile.X < site.Width && tile.Y < site.Height &&
                !obstacles.Contains(tile) && site.Elevator != tile) trail.Add(tile);
        }

        public bool Advance(TimeSpan delta, IEnumerable<OnlinePlayer> members)
        {
            elapsed += delta > Period ? Period : delta;
            if (elapsed < Period) return false;
            elapsed -= Period;
            if (trail.Count == 1) return false;
            // At most 81 tiles and one step per simulation input, even after a stall.
            var route = new Dictionary<Position, (Position First, int Cost)> { [Target] = (Target, 0) };
            var queue = new Queue<Position>();
            queue.Enqueue(Target);
            while (queue.TryDequeue(out var p))
            {
                void Visit(Position next)
                {
                    if (!trail.Contains(next) || route.ContainsKey(next)) return;
                    route[next] = (p == Target ? next : route[p].First, route[p].Cost + 1);
                    queue.Enqueue(next);
                }
                Visit(new(p.X - 1, p.Y));
                Visit(new(p.X + 1, p.Y));
                Visit(new(p.X, p.Y - 1));
                Visit(new(p.X, p.Y + 1));
            }
            var nearest = members.Where(p => route.ContainsKey(Tile(p.Position)))
                .OrderBy(p => route[Tile(p.Position)].Cost).ThenBy(p => p.PlayerId).FirstOrDefault();
            var next = nearest == null ? route[site.Target].First : route[Tile(nearest.Position)].First;
            if (next == Target) return false;
            Target = next;
            return true;
        }
    }

    private readonly Dictionary<string, Pursuit> _pursuits = new(StringComparer.Ordinal);

    private Position MineTargetPosition(MineSite site) =>
        _pursuits.TryGetValue(site.LocationId, out var chase) && chase.Day == _calendar.DayId
            ? chase.Target : site.Target;

    private void ObserveMineStep(string location, Position position)
    {
        if (MineSite.At(location) is not { RestFloor: false } site ||
            site.Health(_calendar.DayId, _teamFlags.GetValueOrDefault(site.Key)) == 0) return;
        if (!_pursuits.TryGetValue(location, out var chase) || chase.Day != _calendar.DayId)
            _pursuits[location] = chase = new(site, _calendar.DayId);
        chase.Observe(position);
    }

    private bool AdvancePursuits(TimeSpan elapsed)
    {
        bool moved = false;
        foreach (var (location, chase) in _pursuits)
        {
            if (chase.Day != _calendar.DayId || !chase.Advance(elapsed, _members[location].Select(id => _online[id]))) continue;
            var update = new EventUpdate(Emit(new MineTargetMoved(location, chase.Target)));
            foreach (long id in _members[location]) Send(_sessions[_online[id].SessionId], update);
            moved = true;
        }
        return moved;
    }
}
