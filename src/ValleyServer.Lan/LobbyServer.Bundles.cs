using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // Room ownership is per connection. It never grants a donation by itself.
    private sealed class NoteSession
    {
        public ReplicaClock Clock { get; init; } = new();
        public int? Room;
        public long Epoch;
        public CenterOffering? Offer;
        public (int Price, long Time)? VaultDebit;
        public long OfferedAt;
        public (long Version, int Slot, ItemHint Item)? Loss;
    }

    private bool HandleNoteLock(NetConnection connection, PeerSession session, OnlinePlayer actor, CenterLock action)
    {
        var note = session.Note;
        if (!note.Clock.Accept(action.Clock.Client, action.Clock.Host)) return true;
        if (!action.Acquire)
        {
            if (action.Room == note.Room) ReleaseNote(session);
            return true;
        }
        var tile = StandardBundles.Note(action.Room);
        var current = sessions.Values.FirstOrDefault(s => s.Note.Room == action.Room);
        if (current != null || note.Room != null || session.Private == null ||
            !session.Private.Restoration.RoomUnlocked(action.Room) ||
            Math.Abs(tile.X - actor.Position.X) > 1.5 || Math.Abs(tile.Y - actor.Position.Y) > 1.5)
        {
            return note.Clock.Send(tick => Send(connection, LobbyProtocol.CenterOwner(
                new(tick, action.Clock.Client), action.Room, current?.Actor?.PlayerId ?? LobbyProtocol.HostId)));
        }
        note.Room = action.Room;
        note.Epoch = actor.MovementEpoch;
        if (action.Room == 1) session.NoteEpoch = actor.MovementEpoch;
        PublishOwner(action.Room, actor.PlayerId);
        return true;
    }

    private bool SendOwner(NetConnection connection, PeerSession viewer, int room, long owner)
    {
        var clock = viewer.Note.Clock;
        return clock.Send(tick => Send(connection, LobbyProtocol.CenterOwner(new(tick, clock.Received ?? 0), room, owner)));
    }

    // The full center has empty mutexes. Only replay live leases to this
    // viewer, after the typed root is installed on their own map clock.
    private bool ReplayNoteOwners(NetConnection connection, PeerSession viewer)
    {
        foreach (var holder in sessions.Values)
            if (holder.Note.Room is int room && holder.Actor is { LocationId: "CommunityCenter" } actor &&
                !SendOwner(connection, viewer, room, actor.PlayerId)) return false;
        return true;
    }

    private void PublishOwner(int room, long owner)
    {
        foreach (var (connection, viewer) in sessions)
            if (viewer.Actor?.LocationId == "CommunityCenter" &&
                viewer.Outdoors.TryGetValue("CommunityCenter", out var map) && viewer.Note.Clock == map.Clock)
                SendOwner(connection, viewer, room, owner);
    }

    private void ReleaseNote(PeerSession session)
    {
        var note = session.Note;
        if (note.Room is not int room) return;
        session.NoteEpoch = null;
        if (note.Loss != null || note.Offer != null) session.CorrectPlayer = true;
        note.Room = null;
        note.VaultDebit = null;
        note.Loss = null;
        note.Offer = null;
        PublishOwner(room, -1);
    }

    // A menu click edits inventory and NetWorldState on independent roots. Pair
    // the actual inventory withdrawal with the slot hint in either arrival order.
    private async Task<bool> NoteWithdrawalAsync(PeerSession session, int slot, ItemHint item)
    {
        var note = session.Note;
        if (session.Private == null || note.Room is null or 4 || note.Loss != null) return false;
        note.Loss = (session.Private.Backpack.Version, slot, item);
        if (note.Offer != null) await CommitOfferingAsync(session);
        return true;
    }

    private async Task OfferAsync(PeerSession session, CenterOffering offer)
    {
        var note = session.Note;
        if (!session.World.Accept(offer.Clock.Client, offer.Clock.Host) ||
            note.Room != offer.Bundle.Room || note.Epoch != session.Actor?.MovementEpoch) return;
        note.Offer = offer;
        note.OfferedAt = tradeClock.ElapsedMilliseconds;
        if (offer.Bundle.Price > 0) await CommitVaultAsync(session);
        else if (note.Loss != null) await CommitOfferingAsync(session);
    }

    // A Vault click predicts a team debit as well as marking one bundle.
    // Only pair edits from this note in the same short window. The catalog and
    // the server's current wallet supply the price and actual funds.
    private async Task CommitVaultAsync(PeerSession session)
    {
        var note = session.Note;
        if (note.Room != 4 || note.Offer is not { Bundle.Price: > 0 } offer || note.VaultDebit is not { } debit ||
            session.Actor is not { LocationId: "CommunityCenter" } actor) return;
        note.Offer = null;
        note.VaultDebit = null;
        var world = (await engine.InspectAsync()).World;
        bool applied = offer.Bits == 1 && Math.Abs(note.OfferedAt - debit.Time) <= 1000 && CanExchange(session) &&
            note.Epoch == actor.MovementEpoch && debit.Price == offer.Bundle.Price &&
            (await engine.DepositGoldAsync(session.Id, actor.MovementEpoch, offer.Bundle.Id,
                world.Wallet.Version, world.Restoration.Version)).Kind == ResultKind.Applied;
        await PublishOfferingAsync(session, offer.Bundle, applied);
    }

    private async Task CommitOfferingAsync(PeerSession session)
    {
        var note = session.Note;
        if (note.Offer is not { } offer || note.Loss is not { } loss ||
            session.Actor is not { LocationId: "CommunityCenter" } actor) return;
        note.Loss = null;
        note.Offer = null;
        var bundle = offer.Bundle;
        var state = (await engine.InspectAsync()).World.Restoration;
        var given = state.Slots.GetValueOrDefault(bundle.Id, []);
        // Completing a bundle can set every unused bit. Only consider indices
        // corresponding to the real withdrawn item. Never award multiple slots.
        int index = -1;
        for (int i = 0; i < bundle.Items.Length; i++)
        {
            var need = bundle.Items[i];
            if ((offer.Bits & (1UL << i)) == 0 || given.Contains(i) ||
                StandardBundles.ItemId(need.ObjectId) != loss.Item.Id || loss.Item.Quantity < need.Count) continue;
            index = i;
            break;
        }
        bool applied = index >= 0 && (await engine.DonateAsync(session.Id, actor.MovementEpoch, bundle.Id, index,
            loss.Slot, loss.Version, state.Version)).Kind == ResultKind.Applied;
        long? predicted = applied && loss.Item.Quantity == bundle.Items[index].Count ? loss.Version + 1 : null;
        await PublishOfferingAsync(session, bundle, applied, predicted);
    }

    private async Task PublishOfferingAsync(PeerSession session, StandardBundle bundle, bool applied,
        long? predictedBagVersion = null)
    {
        if (predictedBagVersion == null) session.CorrectPlayer = true;
        var state = (await engine.InspectAsync()).World.Restoration;
        if (applied) checkpoints?.Request("center offering");
        foreach (var (connection, viewer) in sessions)
        {
            if (viewer.Actor == null || !applied && viewer != session) continue;
            // Refresh the owner's server-side projection before a second click
            // in this same packet drain can reuse the previous bag version.
            if (viewer == session && predictedBagVersion != null)
            {
                var next = await engine.GetPrivatePlayerStateAsync(session.Id, viewer.Actor.PlayerId);
                if (next == null || !SyncPrivate(connection, session, next, session.CorrectPlayer, predictedBagVersion))
                    session.CorrectPlayer = true;
            }
            var clock = viewer.World;
            clock.Send(tick => Send(connection, LobbyProtocol.BundleProgress(
                new(tick, clock.Received ?? 0), bundle, state)));
            if (applied && state.RoomComplete(bundle.Room) && viewer.Actor.LocationId == "CommunityCenter")
            {
                var roomClock = viewer.Note.Clock;
                roomClock.Send(tick => Send(connection, LobbyProtocol.CenterRoom(
                    new(tick, roomClock.Received ?? 0), bundle.Room)));
            }
        }
        // The last offering can fold the release into a restoration cutscene.
        // There is nothing left to donate in this room.
        if (applied && state.RoomComplete(bundle.Room)) ReleaseNote(session);
    }
}
