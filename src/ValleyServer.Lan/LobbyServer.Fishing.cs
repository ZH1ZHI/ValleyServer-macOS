using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private sealed record PendingCast(Guid Id, long Epoch, long Version, int Slot, Position Tile,
        bool Reeling = false, int? Species = null, int Size = 0);

    private async Task CancelCastAsync(PeerSession session)
    {
        if (session.Cast is not { } cast) return;
        session.Cast = null;
        await engine.ExecuteAsync(new CancelFishing(session.Id, cast.Id));
    }

    // The rod event describes a display prediction. Only a matching single
    // item change, for this same cast and bag, can settle it on the host.
    internal static bool PredictsCatch(InventoryState bag, InventoryDelta items, int species)
    {
        if (items.Size != LobbyProtocol.SlotCount(bag) || items.CursorChanged || items.Worn.Count != 0 ||
            items.RefillSlot != null || items.Replaced.Count + items.Counts.Count != 1 ||
            !FishSpecies.ByNumber.TryGetValue(species, out var fish)) return false;
        if (items.Replaced.Count == 1)
        {
            var (slot, next) = items.Replaced.Single();
            if ((uint)slot >= bag.Slots.Length || next == null || next.Id != fish.ItemId) return false;
            return bag.Slots[slot] is { } old
                ? next.Matches(old) && next.Quantity == old.Quantity + 1
                : next.Quantity == 1;
        }
        var (index, count) = items.Counts.Single();
        return (uint)index < bag.Slots.Length && bag.Slots[index] is { } stack &&
            stack.DefinitionId == fish.ItemId && count == stack.Quantity + 1;
    }

    private async Task<bool> ApplyFishingAsync(PeerSession session, OnlinePlayer actor, FarmerDelta delta)
    {
        var rod = delta.Rod;
        var pending = session.Cast;
        if (delta.FishRecord is { } record && (!session.Fish.Observe(record) ||
            record.Number != (rod?.Species ?? pending?.Species)) || pending != null && delta.InvalidItems)
        {
            await CancelCastAsync(session);
            session.CorrectPlayer = true;
            return true;
        }
        bool input = rod != null && (rod.Start || rod.Tile != null || rod.Reeling || rod.Species != null ||
            rod.Done || rod.PutAway);
        if (!input && pending == null) return false;

        var bag = session.Private?.Backpack;
        int slot = rod?.Slot ?? pending!.Slot;
        if (bag == null || !CanExchange(session) || delta.Acknowledged < session.BagSent ||
            bag.ActiveSlot != slot || (uint)slot >= bag.Slots.Length ||
            bag.Slots[slot] is not { DefinitionId: "fishing-rod", Instance: not null } ||
            pending != null && (slot != pending.Slot || bag.Version != pending.Version || actor.MovementEpoch != pending.Epoch) ||
            delta.Slot is int selected && selected != slot || delta.Tile is { } moved && moved != actor.Position ||
            delta.Craft != null || delta.Meal != null || delta.PersonalBinChanged || delta.Resident != null ||
            delta.RefillSlot != null || rod?.PutAway == true)
        {
            await CancelCastAsync(session);
            if (input && delta.Items != null) session.CorrectPlayer = true;
            return input && delta.Items != null;
        }

        if (rod?.Start == true)
        {
            await CancelCastAsync(session);
            pending = null;
        }
        if (rod?.Tile is { } tile && pending == null)
        {
            var id = await engine.CastRodAsync(session.Id, actor.MovementEpoch, slot, bag.Version, tile);
            if (id.HasValue) session.Cast = pending = new(id.Value, actor.MovementEpoch, bag.Version, slot, tile);
        }
        if (pending == null)
        {
            if (input && delta.Items != null) session.CorrectPlayer = true;
            return input;
        }
        if (rod?.Reeling == true) pending = pending with { Reeling = true };
        if (rod?.Tile is { } target && pending.Tile != target ||
            rod?.Species != null && (!pending.Reeling || pending.Species != null))
        {
            await CancelCastAsync(session);
            session.CorrectPlayer = true;
            return true;
        }
        if (rod?.Species is int number) pending = pending with { Species = number, Size = rod.Size };
        session.Cast = pending;
        if (delta.Items is { } items)
        {
            if (pending.Species is not int species)
            {
                await CancelCastAsync(session);
                return false;
            }
            if (PredictsCatch(bag, items, species) &&
                await engine.LandFishAsync(session.Id, pending.Epoch, pending.Id, species, LobbyProtocol.SlotCount(bag), pending.Size))
                session.Cast = null;
            else await CancelCastAsync(session);
            session.CorrectPlayer = true;
        }
        else if (rod?.Done == true && pending.Species == null) await CancelCastAsync(session);
        return true;
    }
}
