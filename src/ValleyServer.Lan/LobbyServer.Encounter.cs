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

    internal static bool MineRoute(OnlinePlayer actor, ref WarpRequest warp, bool ladderOpen, int depth)
    {
        bool Near(Position p) => Math.Abs(actor.Position.X - p.X) <= 1.25 && Math.Abs(actor.Position.Y - p.Y) <= 1.5;
        var origin = MineSite.At(actor.LocationId);
        bool atLift = actor.LocationId == "Mine" ? Near(new(17, 3)) : origin?.Elevator is { } lift && Near(lift);
        // A fresh client requests the placeholder (6,6). Only the active
        // ladder or an earned elevator stop may select a destination.
        if (MineSite.At(warp.Location) is { } next)
        {
            bool climbing = next == MineSite.First && actor.LocationId == "Mine" && Near(new(23, 9)) ||
                origin != null && next.Floor == origin.Floor + 1 && ladderOpen && Near(origin.Ladder);
            if (climbing)
                warp = warp with { Tile = next.Entrance, NeedsMap = true };
            else if (atLift && next.LiftStop && next.Floor <= depth && origin != next)
                warp = warp with { Tile = next.Elevator is { } door ? new(door.X, door.Y + 1) : next.Entrance, NeedsMap = true };
            else return false;
        }
        else if (origin != null)
        {
            if (warp.Location != "Mine") return false;
            if (atLift) warp = warp with { Tile = new(17, 4) };
            else if (Near(new(origin.Entrance.X, origin.Entrance.Y - 1))) warp = warp with { Tile = new(23, 8) };
            else return false;
        }
        return true;
    }

    private async Task<bool> ApplyEncounterChatAsync(NetConnection connection, PeerSession session,
        OnlinePlayer actor, ChatInput chat)
    {
        if (chat.Recipient != 0) return false;
        if (await ApplyMiningChatAsync(connection, session, actor, chat.Text)) return true;
        bool attack = chat.Text.Equals("!attack", StringComparison.OrdinalIgnoreCase);
        if (MineSite.At(actor.LocationId) is { } site &&
            (attack || chat.Text.Equals("!mine", StringComparison.OrdinalIgnoreCase)))
        {
            bool miss = attack && !await StrikeAsync(session, actor, site, null);
            var info = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
            if (info?.State.MineTargetHealth is not int hp) return true;
            var target = info.State.MineTargetPosition ?? site.Target;
            string status = hp == 0
                ? site.HasNext ? $"Ladder / 下行梯 ({site.Ladder.X},{site.Ladder.Y})" : "Bottom / 已到底层"
                : $"{site.Enemy!.Name} ({target.X},{target.Y}) HP {hp}/{site.StartingHealth}";
            if (!attack)
                foreach (var vein in info.Forage.Where(f => f.Vein != null))
                    status += $" · !mine {vein.Node.Position.X} {vein.Node.Position.Y}";
            if (hp > 0 && miss) status += " · Equip sword or hoe / 选中剑或锄头，靠近后等冷却 · !sword";
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, $"Floor {site.Floor} · {status}"));
            return true;
        }
        if (!attack) return false;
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
