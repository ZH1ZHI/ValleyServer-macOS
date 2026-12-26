using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // Contact audio and player motion use different roots. A hint can arrive
    // one message before the move. Only a validated server position can hurt a player.
    private sealed record PendingContact(long Epoch, long Deadline);

    private async Task ApplyMineContactAsync(PeerSession session, OnlinePlayer actor, MineSite site)
    {
        if (session.Contact is not { } pending) return;
        session.Contact = null;
        if (pending.Epoch != actor.MovementEpoch || Environment.TickCount64 > pending.Deadline) return;
        var result = await engine.TouchMineTargetAsync(session.Id, actor.MovementEpoch, site);
        if (result.Error == ErrorCode.OutOfReach) session.Contact = pending;
        if (result.Kind != ResultKind.Applied) return;
        var state = await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId);
        if (state == null) return;
        // Farmer.health is local in the supported client. Share the host's
        // verified result with the floor without overwriting a peer's farmer.
        string message = $"P{actor.PlayerId} HP {state.Vitals.Health}/{state.Vitals.MaxHealth}";
        foreach (var (connection, viewer) in sessions)
            if (viewer.Actor is { } player && player.LocationId == site.LocationId)
                Send(connection, LobbyProtocol.Notice(player.PlayerId, message));
    }

    private async Task MineInputAsync(PeerSession session, OnlinePlayer actor, MineSite site, MineAttackDelta delta)
    {
        if (!session.MineClock.Accept(delta.Clock.Client, delta.Clock.Host)) return;
        if (delta.Contact && delta.Cue is { IsFinite: true } cue &&
            Math.Abs(cue.X - site.Target.X) <= 2 && Math.Abs(cue.Y - site.Target.Y) <= 2)
        {
            session.Contact = new(actor.MovementEpoch, Environment.TickCount64 + 300);
            await ApplyMineContactAsync(session, actor, site);
        }
        if (delta.Attack) await StrikeAsync(session, actor, site, delta);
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
            bool local = peerSession == session && prediction != null;
            if (!hit && !local) continue;
            // Only a native tool swing predicts damage. Send the difference,
            // or restore a prematurely removed monster at its authoritative HP.
            var clock = peerSession.MineClock;
            bool removed = local && prediction!.Removed;
            int delta = (local && !removed ? 1 : 0) - (hit ? MineSite.StrikePower(equipped) : 0);
            if (hp == 0 ? !removed : removed || delta != 0)
                clock.Send(tick => Send(connection, LobbyProtocol.MineImpact(site,
                    new(tick, clock.Received ?? 0), hp, removed, delta)));
            if (hit && hp == 0 && site.HasNext)
                clock.Send(tick => Send(connection, LobbyProtocol.MineLadder(site, tick, clock.Received ?? 0)));
        }
        return hit;
    }
}
