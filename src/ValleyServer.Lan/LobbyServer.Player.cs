using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task ApplyPrivateInputAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        FarmerDelta delta)
    {
        if (delta.OpenedLetter != null)
        {
            session.CorrectPlayer = true;
            await OpenMailboxAsync(connection, session, actor, delta);
            return;
        }
        if (delta.Smith != null)
        {
            await ApplySmithAsync(session, actor, delta);
            return;
        }
        if (await ApplyFishingAsync(session, actor, delta)) return;
        if (delta.Resident is { } resident)
            await ApplyResidentAsync(session, actor, delta, resident);
        else if (delta.Craft != null)
        {
            await ApplyCraftAsync(session, actor, delta, delta.Craft);
        }
        else if (delta.PersonalBinChanged)
        {
            if (session.Private is { PersonalShipping: { } bin } owner && delta.Shipment is { } request &&
                delta.Acknowledged >= session.BagSent)
                await TryShipAsync(session, actor, owner, bin, request, delta.Items);
        }
        else if (delta.Meal != null)
        {
            await ApplyMealAsync(session, actor, delta, delta.Meal);
        }
        else if (delta.Items != null && session.Private is { } currentBag &&
            !await ApplyBuildItemsAsync(session, actor, delta) &&
            !await ApplyShopItemsAsync(connection, session, actor, delta) &&
            !await ApplyLayoutAsync(connection, session, currentBag, delta.Items, delta.Acknowledged))
        {
            session.Drag = null;
            session.CorrectPlayer = true;
            return;
        }
        if (delta.CheckState) session.CorrectPlayer = true;
        if (delta.Slot is int selected && session.Private is { } state)
        {
            var bag = state.Backpack;
            if (selected >= LobbyProtocol.SlotCount(bag) || selected >= bag.Slots.Length)
                session.CorrectPlayer = true;
            else
            {
                int? slot = selected >= 0 && LobbyProtocol.Mapped(bag.Slots[selected]) ? selected : null;
                var selectedResult = await engine.ExecuteAsync(new SelectActiveItem(session.Id, slot, bag.Version));
                if (selectedResult.Kind == ResultKind.Rejected) session.CorrectPlayer = true;
            }
        }
        if (delta.RefillSlot is int can && delta.Acknowledged >= session.BagSent &&
            session.Drag == null && session.Discard == null && session.Chest == null &&
            session.Private?.Backpack is { } pack && pack.ActiveSlot == can &&
            (delta.Slot == null || delta.Slot == can) && can < pack.Slots.Length &&
            pack.Slots[can] is { DefinitionId: "watering-can", Instance: { UpgradeLevel: var tier } } &&
            delta.RefillCapacity == SmithUpgrade.CanCapacity(tier) &&
            actor.LocationId is "Farm" or "Greenhouse" && session.Destinations[actor.LocationId].WaterSource is { } water)
        {
            // RefillTool validates the server position, selected tool and bag version.
            // An old farm may still have a six-use can. The engine decides how much it holds.
            await engine.ExecuteAsync(new RefillTool(session.Id, water, pack.Version, actor.PowerVersion, actor.MovementEpoch));
        }
    }

    private async Task ApplyMealAsync(PeerSession session, OnlinePlayer actor, FarmerDelta delta, ItemHint meal)
    {
        if (meal is not { Id: "turnip" or "bean" or "berry", Quantity: 1 } || session.Private is not { } state ||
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
        if (!refresh && !session.CorrectPosition && old == state) return true;
        bool changedBag = old == null || old.Backpack.Slots != state.Backpack.Slots;
        if (changedBag && session.Smith != null) refresh = true;
        if (session.Drag != null && (changedBag || old?.Backpack.Version != state.Backpack.Version)) refresh = true;
        var clock = session.Farmer;
        var version = new NetVersion(clock.Received ?? 0, clock.Sent + 1);
        // JunimoNoteMenu retains a reference to the original inventory. Replacing
        // it on an exact predicted withdrawal leaves subsequent clicks editing
        // an orphaned list. Always send failures and unrelated inventory edits.
        bool predicted = !refresh && changedBag && predictedBagVersion == state.Backpack.Version;
        var fields = LobbyProtocol.PlayerChanges(old, state, version, refresh, predicted);
        if (session.CorrectPosition) LobbyProtocol.AddPosition(fields, session.Actor);
        var commitResidents = session.ResidentBonds.Plan(fields, state, version, refresh);
        var commitRecipes = session.Recipes.Plan(fields, state, version, refresh);
        var commitFish = session.Fish.Plan(fields, state, version, refresh, session.Cast != null);
        if (!fields.Empty && !clock.Send(_ => Send(target, LobbyProtocol.PrivateUpdate(state.PlayerId, version, fields))))
            return false;
        session.CorrectPosition = false;
        commitResidents?.Invoke();
        commitRecipes?.Invoke();
        commitFish?.Invoke();
        bool changedBin = old?.PersonalShipping == null ? state.PersonalShipping != null :
            state.PersonalShipping == null || !old.PersonalShipping.Pending.SequenceEqual(state.PersonalShipping.Pending);
        if (changedBag && !predicted || refresh || changedBin)
        {
            session.Sale = null;
            session.Smith = null;
            session.Livestock = null;
            if (session.Discard is { Spawn: null }) session.Discard = null;
            session.BagSent = clock.Sent;
            session.Drag = null;
        }
        var shared = new NetChanges(NetSchema.Team);
        if (old != null)
            LobbyProtocol.JournalChanges(shared, old, state, new(session.Team.Sent + 1, session.Team.Received ?? 0));
        var commitStock = session.Sale?.Stock != null ? null : session.Stock.Plan(shared, state,
            new(session.Team.Sent + 1, session.Team.Received ?? 0));
        if (old != null && (!shared.Empty || old.Gold != state.Gold || old.WalletMode != state.WalletMode))
        {
            if (!session.Team.Send(tick =>
                Send(target, LobbyProtocol.MoneyUpdate(old, state, new(tick, session.Team.Received ?? 0), session.PersonalWallet, shared))))
                return false;
            commitStock?.Invoke();
            if (old.WalletMode != state.WalletMode && state.WalletMode == WalletMode.Separate)
                session.PersonalWallet = new(session.Team.Sent, session.Team.Received ?? 0);
        }
        if (old != null)
        {
            // A manual wood submission already replies with a claim command.
            foreach (var task in state.Journal)
            {
                if (task.Stage != QuestStage.Completed || task.Kind == ObjectiveKind.Delivery || old.Journal.Contains(task))
                    continue;
                string board = task.Team ? "!order" : "!quest";
                string key = TaskTypes.Single(t => t.Kind == task.Kind).Key;
                Send(target, LobbyProtocol.Notice(state.PlayerId, $"Ready / 可领取 · {board} claim {key}"));
            }
        }
        var look = PublicLoadout.From(state);
        if (session.Look is { } previous && previous != look)
        {
            foreach (var (peer, viewer) in sessions)
            {
                if (viewer.Actor?.LocationId == session.Actor.LocationId &&
                    viewer.Peers.TryGetValue(state.PlayerId, out var other) && other.Look != look)
                    other.Send(tick => Send(peer, LobbyProtocol.PeerItems(state.PlayerId, tick, other.Look, look)), look);
            }
        }
        session.Look = look;
        session.Private = state;
        return true;
    }
}
