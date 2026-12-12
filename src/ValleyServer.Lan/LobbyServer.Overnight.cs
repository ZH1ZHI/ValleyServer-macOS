using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private OvernightRound? overnight;

    private long startedDay;

    private int NextLock() => lockSequence = lockSequence == int.MaxValue ? 1 : lockSequence + 1;

    private async Task StartOvernightAsync(bool fromSleep = false)
    {
        if (overnight != null) return;
        var view = await engine.InspectAsync();
        if (view.Phase != WorldPhase.Running || view.World.Calendar.DayId <= startedDay ||
            view.World.LastSettlement?.DayId != view.World.Calendar.DayId - 1) return;
        var active = new List<Guid>();
        foreach (var session in sessions.Values)
        {
            if (session.Actor == null) continue;
            var player = view.OnlinePlayers.SingleOrDefault(p => p.SessionId == session.Id);
            if (player == null) continue;
            // Passing out can move a player home without the menu release
            // or the ordinary warp that clears location-specific state.
            ReleaseNote(session);
            session.Note = new();
            session.Fare = null;
            session.ArrivalUntil = 0;
            session.RestoringUntil = 0;
            session.Contact = null;
            session.AwaitingMineLanding = false;
            session.MineDrops.Reset();
            session.Actor = player;
            session.WakeLocation = null;
            session.CorrectPosition = false;
            var bed = view.World.Players.Single(p => p.Id == player.PlayerId).BedPosition;
            // A 1.6.15 cabin shifts its occupant one tile left and half a tile
            // down. The position edit can be coalesced with unrelated progress.
            session.WakeDefault = player.LocationId == "Cabin" && bed is { X: >= 2 and <= 10, Y: >= 5 and <= 9 } tile
                ? new Position(tile.X - 1, tile.Y + 0.5) : null;
            // The engine has released all leases. Retain the last private chest
            // projection until reconciliation can clear it on the cached Cabin.
            session.CancelPendingItems();
            session.Conditions = view.World.Conditions;
            session.Date = view.World.Calendar;
            active.Add(session.Id);
        }
        if (active.Count == 0) return;
        ClearSleep();
        await ExpireGiftsAsync();
        startedDay = view.World.Calendar.DayId;
        intro = null;
        overnight = new(view.World.WorldId, view.World.Calendar, active)
        {
            Restoration = view.World.Restoration,
            CenterIntroduced = view.World.TeamFlags.GetValueOrDefault(TravelProgress.Center)?.Value == TravelProgress.Enabled
        };
        foreach (var (target, member) in Members(overnight))
        {
            if (!fromSleep)
            {
                var home = member.Actor!;
                member.World.Send(tick => Send(target, LobbyProtocol.WorldTime(tick, 2600)));
                Send(target, LobbyProtocol.Passout(home));
            }
            // The standalone settlement is already committed. Clear the client prediction
            // before its local day update and publish the wallet change once at wakeup.
            if (view.World.Wallet.Mode == WalletMode.Shared)
            {
                if (!SyncShipping(target, member.Farm, view.World.Shipping, view.World.Calendar.DayId)) continue;
            }
            else
            {
                member.Farm.DayId = view.World.Calendar.DayId;
                if (member.Private is { PersonalShipping.Pending.IsEmpty: false } old &&
                    !SyncPrivate(target, member, old with { PersonalShipping = ShippingState.Empty }, refresh: false)) continue;
            }
            Send(target, LobbyProtocol.StartNewDay());
            Send(target, LobbyProtocol.Barrier("start"));
        }
        Console.WriteLine($"Overnight sync day {overnight.Date.DayId} for {active.Count} players");
    }

    private IEnumerable<KeyValuePair<NetConnection, PeerSession>> Members(OvernightRound round) =>
        sessions.Where(entry => round.Includes(entry.Value.Id));

    private async Task OvernightInputAsync(PeerSession session, string name, ReadyInput? vote = null)
    {
        if (overnight is not { } round || !round.Arrive(session.Id, name, vote)) return;
        await ContinueOvernightAsync(round);
    }

    private async Task ContinueOvernightAsync(OvernightRound round)
    {
        if (round.Count == 0) { overnight = null; return; }
        if (round.Vote is string vote && round.Lock == 0)
        {
            foreach (var (target, _) in Members(round))
                Send(target, LobbyProtocol.ReadyAmounts(vote, round.Reached, round.Count));
            if (!round.All) return;
            round.RequestLock(NextLock());
            foreach (var (target, _) in Members(round)) Send(target, LobbyProtocol.ReadyLock(vote, round.Lock));
            return;
        }
        if (!round.All) return;
        var peers = Members(round).ToArray();
        foreach (var (target, viewer) in peers)
        {
            if (round.Barrier is string key)
            {
                if (key == "start")
                {
                    SendWeather(target, viewer, viewer.Actor!.LocationId, round.Date);
                    SendLuck(target, viewer);
                    viewer.Host.Send(tick => Send(target, LobbyProtocol.HostDay(tick, round.Date.DayId,
                        round.CenterIntroduced, round.Restoration)));
                }
                else Send(target, LobbyProtocol.Barrier(key));
                foreach (var (_, participant) in peers)
                {
                    long player = participant.Actor!.PlayerId;
                    if (viewer.Peers.ContainsKey(player)) Send(target, LobbyProtocol.Barrier(key, player));
                }
                switch (key)
                {
                    case "date":
                        Send(target, LobbyProtocol.DaySeed(round.Seed));
                        break;
                    case "dishOfTheDay":
                        Send(target, LobbyProtocol.NoWeddings());
                        Send(target, LobbyProtocol.NoAdditionalShipments());
                        break;
                    case "removeItemsFromWorld":
                        Send(target, LobbyProtocol.NoFarmEvent());
                        break;
                    case "checkcompletion":
                        Send(target, LobbyProtocol.DayFinished());
                        Send(target, LobbyProtocol.DaySaved());
                        break;
                }
            }
            else Send(target, LobbyProtocol.ReadyFinish(round.Vote!));
        }
        round.Advance();
        if (!round.Complete) return;
        overnight = null;
        // Clients step beside the bed during their local morning animation.
        // Apply only a bounded, confirmed landing once, before revealing peers.
        foreach (var (_, member) in peers)
        {
            var move = member.WakeLocation;
            member.WakeLocation = null;
            if ((move?.Tile ?? member.WakeDefault) is not { } tile) continue;
            member.WakeDefault = null;
            var actor = member.Actor!;
            int facing = move?.Facing ?? actor.Facing;
            long sequence = move?.Tick ?? member.Farmer.Received ?? 0;
            var result = await engine.ExecuteAsync(new ApplyPlayerMovement(member.Id, tile, facing, sequence, actor.MovementEpoch));
            if (result.Kind != ResultKind.Rejected)
                member.Actor = actor with { Position = tile, Facing = facing, LastMovementSequence = sequence };
        }
        foreach (var (target, member) in peers)
        {
            var actor = member.Actor!;
            if (!await ReconcileFarmAsync(target, member, actor)) continue;
            var state = await engine.GetPrivatePlayerStateAsync(member.Id, actor.PlayerId);
            if (state == null || !SyncPrivate(target, member, state, refresh: true)) continue;
            member.CorrectPlayer = false;
        }
        foreach (var (target, member) in peers) RestorePeers(target, member, force: false);
        Console.WriteLine($"Day {round.Date.DayId} resumed for {peers.Length} players");
    }

    private async Task CheckOvernightTimeoutsAsync()
    {
        long now = Environment.TickCount64;
        if (sleep is { Lock: > 0 } vote && now - vote.LockedAt > 15_000)
            await CancelSleepAsync();
        if (overnight is not { } round || now - round.LastProgress < 60_000) return;
        var missing = round.Missing.ToHashSet();
        foreach (var (target, member) in sessions.ToArray())
        {
            if (!missing.Contains(member.Id)) continue;
            target.Disconnect("New-day synchronization timed out. Rejoin to resume.");
            await CloseAsync(target);
        }
    }
}
