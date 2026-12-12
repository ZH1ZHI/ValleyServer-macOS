using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task ApplyMealAsync(PeerSession session, OnlinePlayer actor, FarmerDelta delta, ItemHint meal)
    {
        if (meal is not { Id: "turnip" or "bean", Quantity: 1 } || session.Private is not { } state ||
            session.Drag != null || session.Chest != null || delta.Acknowledged < session.BagSent) return;
        var bag = state.Backpack;
        if (bag.ActiveSlot is not int slot || slot >= LobbyProtocol.SlotCount(bag) ||
            delta.Slot.HasValue && delta.Slot != slot || bag.Slots[slot] is not { } held || !meal.Matches(held)) return;

        // A predicted loss can arrive with the animation or just before it.
        // Match precisely one unit in this slot. Never turn it into a discard.
        if (session.Discard is { } loss && (loss.Spawn != null || loss.Version != bag.Version ||
            loss.Epoch != actor.MovementEpoch || loss.Slot != slot || loss.Item != meal || delta.Items != null)) return;
        if (delta.Items is { } items &&
            (!BackpackDraft.MatchesLoss(state, items, meal, out int source) || source != slot)) return;
        session.Discard = null;
        await engine.ConsumeHeldFoodAsync(session.Id, actor.MovementEpoch, slot, meal.Id, meal.Quality,
            bag.Version, state.Vitals.Version);
    }

    private async Task<bool> ApplyLayoutAsync(NetConnection connection, PeerSession session,
        PrivatePlayerState state, InventoryDelta input, uint acknowledged)
    {
        CancelSale(session);
        var draft = session.Drag ??= new(state);
        if (acknowledged < session.BagSent || draft.Version != state.Backpack.Version) return false;
        if (!draft.Apply(input))
        {
            session.Drag = null;
            return draft.TryWithdrawal(out int slot, out var item) && item != null &&
                (session.Actor?.LocationId == "CommunityCenter"
                    ? await NoteWithdrawalAsync(session, slot, item)
                    : await StageDiscardAsync(session, item, slot));
        }
        if (draft.Holding) return true;
        session.Drag = null;
        if (!draft.TryFinish(session.Id, out var command)) return false;
        if (command == null) return true;
        if ((await engine.ExecuteAsync(command)).Kind == ResultKind.Rejected) return false;
        var after = await engine.GetPrivatePlayerStateAsync(session.Id, state.PlayerId);
        return after != null && SyncPrivate(connection, session, after, false);
    }

    private bool SyncPrivate(NetConnection target, PeerSession session, PrivatePlayerState state, bool refresh,
        long? predictedBagVersion = null)
    {
        if (state.PlayerId != session.Actor?.PlayerId) return false;
        var old = session.Private;
        if (!refresh && old == state) return true;
        bool changedBag = old == null || old.Backpack.Slots != state.Backpack.Slots;
        if (session.Drag != null && (changedBag || old?.Backpack.Version != state.Backpack.Version)) refresh = true;
        var clock = session.Farmer;
        var version = new NetVersion(clock.Received ?? 0, clock.Sent + 1);
        // JunimoNoteMenu retains a reference to the original inventory. Replacing
        // it on an exact predicted withdrawal leaves subsequent clicks editing
        // an orphaned list. Always send failures and unrelated inventory edits.
        bool predicted = !refresh && changedBag && predictedBagVersion == state.Backpack.Version;
        var fields = LobbyProtocol.PlayerChanges(refresh ? null : old, state, version, predicted);
        var commitResidents = session.ResidentBonds.Plan(fields, state, version, refresh);
        var commitRecipes = session.Recipes.Plan(fields, state, version, refresh);
        if (!fields.Empty && !clock.Send(_ => Send(target, LobbyProtocol.PrivateUpdate(state.PlayerId, version, fields))))
            return false;
        commitResidents?.Invoke();
        commitRecipes?.Invoke();
        bool changedBin = old?.PersonalShipping == null ? state.PersonalShipping != null :
            state.PersonalShipping == null || !old.PersonalShipping.Pending.SequenceEqual(state.PersonalShipping.Pending);
        if (changedBag && !predicted || refresh || changedBin)
        {
            session.Sale = null;
            if (session.Discard is { Spawn: null }) session.Discard = null;
            session.BagSent = clock.Sent;
            session.Drag = null;
        }
        if (old != null && (old.Gold != state.Gold || old.WalletMode != state.WalletMode))
        {
            if (!session.Team.Send(tick =>
                Send(target, LobbyProtocol.MoneyUpdate(old, state, new(tick, session.Team.Received ?? 0), session.PersonalWallet))))
                return false;
            if (old.WalletMode != state.WalletMode && state.WalletMode == WalletMode.Separate)
                session.PersonalWallet = new(session.Team.Sent, session.Team.Received ?? 0);
        }
        var look = PublicLoadout.From(state);
        if (session.Look is { } previous && previous != look)
        {
            foreach (var (peer, viewer) in sessions)
            {
                if (viewer.Peers.TryGetValue(state.PlayerId, out var other))
                    other.Send(tick => Send(peer, LobbyProtocol.PeerItems(state.PlayerId, tick, previous, look)));
            }
        }
        session.Look = look;
        session.Private = state;
        return true;
    }
}
