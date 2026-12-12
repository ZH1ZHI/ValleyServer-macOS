using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // The engine keeps the immutable settlement draft across storage failures.
    // While waiting, continue serving disconnects and discovery but suspend new
    // game input. A retry addresses the original transition, never a new day.
    private sealed class SettlementWrite(long day, SleepVote? vote, Task<CommandResult> first)
    {
        public long Day { get; } = day;
        public SleepVote? Vote { get; } = vote;
        public Task<CommandResult>? Pending { get; set; } = first;
        public Guid Transition { get; set; }
        public long RetryAt { get; set; }
        public int Failures { get; set; }
    }

    private SettlementWrite? settlement;

    private async Task TickAsync(TimeSpan elapsed)
    {
        long now = Environment.TickCount64;
        if (settlement is { } write)
        {
            await PollSettlementAsync(write, now);
            if (settlement != null) return;
        }
        else
        {
            await CheckOvernightTimeoutsAsync();
            checkpoints?.Poll(now);
            if (overnight == null && sessions.Values.Any(s => s.Actor != null))
            {
                // Stop at the boundary before asking the engine to save.
                var result = await engine.ExecuteAsync(new AdvanceSimulation(elapsed));
                if (result.Kind == ResultKind.Rejected)
                    throw new InvalidOperationException($"Clock failed: {result.Error}");
                if (result.Kind == ResultKind.Applied &&
                    await engine.GetSleepRosterAsync() is { Phase: WorldPhase.TransitionPending } roster)
                {
                    settlement = new(roster.DayId, null, engine.BeginDayTransitionAsync(new(roster.DayId)));
                    return;
                }
            }
        }
        await ExpireGiftsAsync();
        foreach (var (connection, session) in sessions.ToArray())
            if (session.Actor is { } actor) await ReplicateAsync(connection, session, actor);
    }

    private async Task PollSettlementAsync(SettlementWrite write, long now)
    {
        if (write.Pending == null)
        {
            if (now >= write.RetryAt)
                write.Pending = engine.RetryDayTransitionAsync(new(write.Transition));
            return;
        }
        if (!write.Pending.IsCompleted) return;
        var result = await write.Pending;
        if (result.Error == ErrorCode.StorageFailed && (await engine.InspectAsync()).Transition is
            { Stage: DayStage.Saving, Failure: not null } failed && failed.DayId == write.Day)
        {
            write.Pending = null;
            write.Transition = failed.TransitionId;
            int seconds = Math.Min(30, 1 << Math.Min(write.Failures++, 5));
            write.RetryAt = now + seconds * 1000L;
            Console.Error.WriteLine($"Day {write.Day} save failed. Retrying in {seconds}s. {failed.Failure}");
            return;
        }

        settlement = null;
        var roster = await engine.GetSleepRosterAsync();
        if (roster.Phase == WorldPhase.Running && roster.DayId == write.Day + 1)
        {
            if (write.Vote != null) SendToParticipants(write.Vote, LobbyProtocol.ReadyFinish("sleep"));
            if (write.Failures > 0) Console.WriteLine($"Day {write.Day} saved after {write.Failures} retries.");
            await StartOvernightAsync(fromSleep: write.Vote != null);
        }
        else if (roster.Phase == WorldPhase.Running && write.Vote != null)
        {
            // The last vote can be invalidated by a simultaneous roster change.
            sleep = write.Vote;
            await CancelSleepAsync();
        }
        else throw new InvalidOperationException($"Day {write.Day} transition failed: {result.Error} {result.Detail}");
    }
}
