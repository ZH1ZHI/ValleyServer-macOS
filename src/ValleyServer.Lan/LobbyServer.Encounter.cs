using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Process-local training encounter. No rewards or permanent world changes.
internal sealed class MineEncounter
{
    public const int X = 18, Y = 11, MaxHealth = 2;
    public int Health { get; private set; } = MaxHealth;
    private readonly Dictionary<long, long> readyAt = new();

    public bool TryHit(long playerId, Position position, long now)
    {
        double dx = position.X - X, dy = position.Y - Y;
        if (Health <= 0 || !position.IsFinite || dx * dx + dy * dy > 2.5 * 2.5 ||
            readyAt.TryGetValue(playerId, out long next) && now < next) return false;
        readyAt[playerId] = now + 800;
        Health--;
        return true;
    }
}

internal sealed partial class LobbyServer
{
    private readonly MineEncounter encounter = new();

    private static bool MineRoute(OnlinePlayer actor, ref WarpRequest warp, bool ladderOpen)
    {
        bool Near(int x, int y) => Math.Abs(actor.Position.X - x) <= 1.25 && Math.Abs(actor.Position.Y - y) <= 1.5;
        // The client requests (6,6) for an uninitialized mine. Use the actual
        // landing below its ladder and never trust the requested underground tile.
        if (MineSite.At(warp.Location) is { } destination)
        {
            if (destination == MineSite.First && actor.LocationId == "Mine" && Near(23, 9))
                warp = warp with { Tile = new(10, 4), NeedsMap = true };
            else if (destination == MineSite.Second && actor.LocationId == MineSite.First.LocationId &&
                     ladderOpen && Near(11, 6))
                warp = warp with { Tile = new(4, 5), NeedsMap = true };
            else return false;
        }
        else if (MineSite.At(actor.LocationId) is { } origin)
        {
            if (warp.Location != "Mine" || !(origin == MineSite.First ? Near(10, 3) : Near(4, 4))) return false;
            warp = warp with { Tile = new(23, 8) };
        }
        return true;
    }

    private async Task<bool> ApplyEncounterChatAsync(NetConnection connection, PeerSession session,
        OnlinePlayer actor, ChatInput chat)
    {
        if (chat.Recipient != 0 || !chat.Text.Equals("!attack", StringComparison.OrdinalIgnoreCase)) return false;
        var view = await engine.InspectAsync();
        var current = view.OnlinePlayers.SingleOrDefault(p => p.SessionId == session.Id);
        if (view.Phase != WorldPhase.Running || current is not { LocationId: "Mine" } ||
            current.MovementEpoch != actor.MovementEpoch ||
            !encounter.TryHit(actor.PlayerId, current.Position, Environment.TickCount64))
        {
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, encounter.Health == 0
                ? "Target defeated / 目标已被击败"
                : "Move near Mine (18,11) and wait 0.8 s / 请靠近矿洞目标并等待冷却"));
            return true;
        }
        foreach (var (target, other) in sessions)
            if (other.Actor is { LocationId: "Mine" } viewer && SyncEncounter(target, other))
                Send(target, LobbyProtocol.Notice(viewer.PlayerId, encounter.Health == 0
                    ? "Target defeated / 目标已被击败" : "Hit / 命中 1 HP"));
        return true;
    }

    // A visitor may have replaced this map more often than other players,
    // or missed a hit while away and returned to a cached entrance.
    private bool SyncEncounter(NetConnection connection, PeerSession session)
    {
        if (session.EncounterHealth == encounter.Health) return true;
        var clock = session.Outdoors["Mine"].Clock;
        if (!clock.Send(tick => Send(connection,
                LobbyProtocol.EncounterUpdate(encounter.Health, new NetVersion(tick, clock.Received ?? 0))))) return false;
        session.EncounterHealth = encounter.Health;
        return true;
    }
}
