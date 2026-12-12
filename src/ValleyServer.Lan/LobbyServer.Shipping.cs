using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private bool SyncShipping(NetConnection target, FarmSync farm, ShippingState next, long day, bool force = false)
    {
        farm.DayId = day;
        if (!force && farm.Shipping.Version == next.Version) return true;
        if (!farm.Clock.Send(tick => Send(target, LobbyProtocol.ShippingUpdate(next, new(tick, farm.Clock.Received ?? 0)))))
            return false;
        farm.Shipping = next;
        farm.ShippingSent = farm.Clock.Sent;
        return true;
    }

    private bool SyncSharedBin(NetConnection target, FarmSync farm, EntryMapSnapshot maps, bool force = false) =>
        SyncShipping(target, farm, maps.State.WalletMode == WalletMode.Shared ? maps.Shipping : ShippingState.Empty,
            maps.State.Calendar.DayId, force);

    private async Task<bool> ApplyShippingAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        NetVersion clock, ShippingDelta? input)
    {
        var farm = session.Farm;
        if (!farm.Clock.Accept(clock.Client, clock.Host)) return true;
        if (input != null && clock.Host >= farm.ShippingSent && session.Private is { WalletMode: WalletMode.Shared } state)
            await TryShipAsync(session, actor, state, farm.Shipping, input, null);

        // Successful and rejected predictions both need a fresh bin and cursor.
        session.Drag = null;
        if (session.Discard?.Spawn == null) session.Discard = null;
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        var current = await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId);
        return maps != null && current != null && SyncSharedBin(source, farm, maps, force: true)
            && SyncPrivate(source, session, current, refresh: true);
    }

    private async Task TryShipAsync(PeerSession session, OnlinePlayer actor, PrivatePlayerState state, ShippingState bin,
        ShippingDelta input, InventoryDelta? prediction)
    {
        if (actor.LocationId != "Farm" || session.Destinations["Farm"].ShippingBin == null ||
            session.Chest != null || session.Discard?.Spawn != null) return;
        var bag = state.Backpack;
        int visible = Math.Min(bag.Slots.Length, LobbyProtocol.SlotCount(bag));
        int? slot = null;
        if (input.Deposit is { } item)
        {
            if (input.Index != bin.Pending.Length) return;
            // A separate loss, a combined prediction or just the bin may arrive.
            // In all three cases the actual stack comes from the owner's bag.
            bool Fits(int index) => index >= 0 && index < visible &&
                bag.Slots[index] is { Instance: null } stack && item.Matches(stack) && stack.Quantity >= item.Quantity;
            if (session.Discard is { } first)
            {
                if (first.Slot == null || prediction != null || first.Item != item || first.Version != bag.Version ||
                    first.Epoch != actor.MovementEpoch || Environment.TickCount64 - first.Started > 350) return;
                slot = first.Slot;
            }
            else if (prediction != null)
            {
                if (!BackpackDraft.MatchesLoss(state, prediction, item, out int index)) return;
                slot = index;
            }
            else slot = bag.ActiveSlot is int held && Fits(held) ? held : Enumerable.Range(0, visible).FirstOrDefault(Fits, -1);
            if (!Fits(slot.Value)) return;
        }
        else if (session.Discard != null || input.Index != bin.Pending.Length - 1 ||
                 bin.Pending[input.Index].PlayerId != actor.PlayerId) return;

        await engine.EditShippingBinAsync(session.Id, actor.MovementEpoch, session.Farm.DayId,
            bag.Version, state.WalletMode, bin, visible, slot, input.Deposit?.Quantity ?? 0);
    }
}
