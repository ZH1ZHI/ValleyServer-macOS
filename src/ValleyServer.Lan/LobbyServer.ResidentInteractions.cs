using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task ApplyResidentAsync(PeerSession session, OnlinePlayer actor, FarmerDelta delta, ResidentDelta edit)
    {
        // Reconcile the predicted friendship entry and the inventory even if
        // a stale/out-of-range attempt was refused.
        CancelSale(session);
        session.CorrectPlayer = true;
        if (!session.ResidentBonds.Accept(edit) || session.Private is not { } state ||
            session.Chest != null || session.Drag != null || session.Discard != null ||
            delta.Acknowledged < session.BagSent) return;
        int? slot = null;
        var bag = state.Backpack;
        if (edit.GiftDay is long day)
        {
            if (day != state.DayId || bag.ActiveSlot is not int held || held >= LobbyProtocol.SlotCount(bag) ||
                delta.Slot.HasValue && delta.Slot != held || bag.Slots[held] is not { Instance: null } gift ||
                delta.Items is not { } items || !BackpackDraft.MatchesLoss(state, items,
                    ItemHint.From(gift)! with { Quantity = 1 }, out int source) || source != held) return;
            slot = held;
        }
        else if (delta.Items != null) return;
        await engine.ExecuteAsync(new InteractWithResident(session.Id, edit.Name, actor.MovementEpoch, state.DayId,
            slot, bag.Version));
    }
}
