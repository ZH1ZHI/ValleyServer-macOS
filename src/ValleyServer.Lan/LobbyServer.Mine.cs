using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // Contact audio and player motion use different roots. A hint can arrive
    // one message before the move. Only a validated server position can hurt a player.
    private sealed record PendingContact(long Epoch, long Deadline);

    // The game may omit a hurt effect when an enemy moves onto a stationary
    // farmer. Give the player time to step away, then use the same cooldown
    // and engine-side reach check as a client-reported collision.
    private async Task<bool> CheckMineCollisionAsync(NetConnection connection, PeerSession session, OnlinePlayer actor)
    {
        long now = Environment.TickCount64;
        if (session.CollisionAt == 0 || now < session.CollisionAt || session.MineTarget is not { } target ||
            MineSite.At(actor.LocationId) is not { } site || Math.Abs(actor.Position.X - target.X) > 0.6 ||
            Math.Abs(actor.Position.Y - target.Y) > 0.6) return true;
        session.CollisionAt = now + 950;
        session.Contact = new(actor.MovementEpoch, now + 300);
        return await ApplyMineContactAsync(connection, session, actor, site);
    }

    private async Task<bool> ApplyMineContactAsync(NetConnection source, PeerSession session, OnlinePlayer actor, MineSite site)
    {
        if (session.Contact is not { } pending) return true;
        session.Contact = null;
        if (pending.Epoch != actor.MovementEpoch || Environment.TickCount64 > pending.Deadline) return true;
        var receipt = await engine.ResolveMineContactAsync(session.Id, actor.MovementEpoch, site);
        if (receipt.Result.Error == ErrorCode.OutOfReach) session.Contact = pending;
        if (receipt.Vitals is not { } vitals) return true;
        session.CollisionAt = Environment.TickCount64 + 950;
        if (receipt.Recovered is { } home)
        {
            checkpoints?.Request("mine rescue");
            session.Actor = home;
            session.MineTarget = null;
            session.MineDrops.Reset();
            session.AwaitingMineLanding = false;
            session.ArrivalUntil = 0;
            session.CorrectPlayer = true;
            ClearSleep();
            string notice = $"Rescued / 已获救回家 · HP {vitals.Health}/{vitals.MaxHealth} · -{receipt.Fee}g";
            return await RestoreSceneAsync(source, session, home, notice, relocate: true) &&
                JoinScene(source, session, home);
        }
        // Farmer.health is local in the supported client. Share the host's
        // verified result with the floor without overwriting a peer's farmer.
        string message = $"P{actor.PlayerId} HP {vitals.Health}/{vitals.MaxHealth}";
        foreach (var (connection, viewer) in sessions)
            if (viewer.Actor is { } player && player.LocationId == site.LocationId)
                Send(connection, LobbyProtocol.Notice(player.PlayerId, message));
        return true;
    }

    private async Task<bool> MineInputAsync(NetConnection source, PeerSession session, OnlinePlayer actor, MineSite site, MineAttackDelta delta)
    {
        if (!session.MineClock.Accept(delta.Clock.Client, delta.Clock.Host)) return true;
        if (delta.Contact && delta.Cue is { IsFinite: true } cue && session.MineTarget is { } target &&
            Math.Abs(cue.X - target.X) <= 2 && Math.Abs(cue.Y - target.Y) <= 2)
        {
            session.Contact = new(actor.MovementEpoch, Environment.TickCount64 + 300);
            if (!await ApplyMineContactAsync(source, session, actor, site)) return false;
            if (session.Actor?.MovementEpoch != actor.MovementEpoch) return true;
        }
        if (delta.Attack) await StrikeAsync(session, actor, site, delta);
        return true;
    }

    private async Task<bool> StrikeAsync(PeerSession session, OnlinePlayer actor, MineSite site, MineAttackDelta? prediction)
    {
        var bag = session.Private?.Backpack;
        string? equipped = bag?.ActiveSlot is int slot && slot >= 0 && slot < bag.Slots.Length
            ? bag.Slots[slot]?.DefinitionId : null;
        bool hit = equipped is ("tool" or "rusty-sword") && CanExchange(session) && session.Sale == null &&
            (await engine.StrikeMineTargetAsync(session.Id, actor.MovementEpoch, site, equipped)).Kind == ResultKind.Applied;
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        if (maps?.State.MineTargetHealth is not int hp) return false;
        if (hit && hp == 0) checkpoints?.Request("mine defeat");
        foreach (var (connection, peerSession) in sessions)
        {
            if (peerSession.Actor?.LocationId != site.LocationId) continue;
            if (hp == 0) peerSession.MineTarget = null;
            bool local = peerSession == session && prediction != null;
            if (!hit && !local) continue;
            // Only a native tool swing predicts damage. Send the difference,
            // or restore a prematurely removed monster at its authoritative HP.
            var clock = peerSession.MineClock;
            bool removed = local && prediction!.Removed;
            int delta = (local && !removed ? 1 : 0) - (hit ? MineSite.StrikePower(equipped) : 0);
            if (hp == 0 ? !removed : removed || delta != 0)
                clock.Send(tick => Send(connection, LobbyProtocol.MineImpact(site,
                    new(tick, clock.Received ?? 0), hp, removed, delta, maps.State.MineTargetPosition)));
            if (hit && hp == 0 && site.HasNext)
                clock.Send(tick => Send(connection, LobbyProtocol.MineLadder(site, tick, clock.Received ?? 0)));
        }
        return hit;
    }
}
