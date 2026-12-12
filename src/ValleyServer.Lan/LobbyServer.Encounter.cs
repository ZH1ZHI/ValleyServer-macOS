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
        var delta = LobbyProtocol.EncounterUpdate(encounter.Health);
        foreach (var (target, other) in sessions)
            if (other.Actor is { LocationId: "Mine" } viewer && Send(target, delta))
                Send(target, LobbyProtocol.Notice(viewer.PlayerId, encounter.Health == 0
                    ? "Target defeated / 目标已被击败" : "Hit / 命中 1 HP"));
        return true;
    }
}
