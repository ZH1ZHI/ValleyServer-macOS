using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private sealed class SleepVote(ReadyCheck check)
    {
        public ReadyCheck Check { get; } = check;
        public HashSet<Guid> Waiting { get; } = [];
        public int Lock { get; set; }
        public long LockedAt { get; set; }
    }

    private SleepVote? sleep;
    private int lockSequence;

    // Being physically on a bed is not consent to end the day. Only a ready
    // request admits a session to this vote. The engine validates its own bed.
    private async Task SleepInputAsync(NetConnection source, PeerSession session, ReadyInput input)
    {
        var roster = await engine.GetSleepRosterAsync();
        var actor = roster.Players.SingleOrDefault(p => p.SessionId == session.Id);
        if (actor == null || roster.Phase != WorldPhase.Running) return;
        if (sleep != null && sleep.Check.Id != roster.Check?.Id) ClearSleep();
        if (input.Action == ReadyOperation.Ready)
        {
            if (sleep?.Waiting.Contains(session.Id) == true) return;
            var entered = await engine.ExecuteAsync(new EnterBed(session.Id, roster.DayId, actor.SleepVersion));
            if (entered.Kind == ResultKind.Rejected)
            {
                Send(source, LobbyProtocol.ReadyAmounts("sleep", sleep?.Waiting.Count ?? 0, roster.Players.Length));
                return;
            }
            var view = await engine.GetSleepRosterAsync();
            if (view.Check is not { } check || !check.Participants.Contains(actor.PlayerId)) return;
            if (sleep?.Check.Id != check.Id) sleep = new(check);
            sleep.Waiting.Add(session.Id);
            SendToParticipants(sleep, LobbyProtocol.ReadyAmounts("sleep", sleep.Waiting.Count, check.Participants.Count));
            if (sleep.Waiting.Count == check.Participants.Count)
            {
                sleep.Lock = NextLock();
                sleep.LockedAt = Environment.TickCount64;
                SendToParticipants(sleep, LobbyProtocol.ReadyLock("sleep", sleep.Lock));
            }
            return;
        }

        if (sleep is not { } vote || !vote.Waiting.Contains(session.Id) || actor.SleepCheckId != vote.Check.Id) return;
        if (input.Action == ReadyOperation.Cancel || input.Action == ReadyOperation.RejectLock && input.LockId == vote.Lock)
        {
            await engine.ExecuteAsync(new LeaveBed(session.Id, vote.Check.Id, actor.SleepVersion));
            ClearSleep();
            return;
        }
        if (input.Action != ReadyOperation.AcceptLock || vote.Lock == 0 || vote.Lock != input.LockId ||
            actor.Sleep != SleepState.InBed) return;

        var pending = engine.ExecuteAsync(new SetReady(session.Id, vote.Check.Id, true, actor.SleepVersion));
        if (roster.Check?.ReadyPlayers.Count == vote.Check.Participants.Count - 1)
        {
            sleep = null;
            settlement = new(roster.DayId, vote, pending);
            return;
        }
        if ((await pending).Kind == ResultKind.Rejected) await CancelSleepAsync();
    }

    private void SendToParticipants(SleepVote vote, byte[] frame)
    {
        foreach (var (target, member) in sessions)
            if (member.Actor is { } actor && vote.Check.Participants.Contains(actor.PlayerId))
                Send(target, frame);
    }

    private void ClearSleep()
    {
        if (sleep is not { } vote) return;
        sleep = null;
        if (vote.Lock != 0) SendToParticipants(vote, LobbyProtocol.ReadyLock("sleep", vote.Lock, release: true));
        SendToParticipants(vote, LobbyProtocol.ReadyAmounts("sleep", 0, sessions.Values.Count(s => s.Actor != null)));
    }

    private async Task CancelSleepAsync()
    {
        if (sleep == null) return;
        await engine.CancelReadyCheckAsync(new(sleep.Check.Id));
        ClearSleep();
    }
}
