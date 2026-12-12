using System.Globalization;
using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // Vanilla predicts a NetIntDelta when the shop puts an item on the cursor.
    // Undo that prediction for the sender only. Never forward a client wallet
    // edit. The actual debit is broadcast by SyncPrivate after an atomic grant.
    private bool ApplyShopMoney(NetConnection connection, PeerSession session, OnlinePlayer actor, ReadOnlySpan<byte> frame)
    {
        if (actor.LocationId != "SeedShop" || session.Private is not { } state) return false;
        var r = NetReader.Frame(frame, 13, actor.PlayerId, out _);
        var fields = r.Root(NetSchema.Team, out var clock);
        if (clock.Client == 0) return false;
        int amount;
        if (state.WalletMode == WalletMode.Shared)
        {
            if (!fields.Has(0) || !fields.Only(0)) return false;
            amount = r.Int32();
        }
        else
        {
            if (!fields.Has(17) || !fields.Only(17) || !NetDictionary.Single(ref r, out var op) ||
                op != NetEdit.Update || r.Int64() != actor.PlayerId || r.Version() != session.PersonalWallet) return false;
            var entry = r.Block();
            if (entry.Boolean()) return false;
            var value = entry.Block();
            amount = value.Int32();
            if (!entry.End || !value.End) return false;
        }
        if (!r.End || amount == 0 || amount == int.MinValue) return false;
        if (!session.Team.Accept(clock.Client, clock.Host)) return true;
        var local = state with { Gold = Math.Max(0, amount) };
        var undo = state with { Gold = Math.Max(0, -amount) };
        session.Team.Send(tick => Send(connection,
            LobbyProtocol.MoneyUpdate(local, undo, new(tick, clock.Client), session.PersonalWallet)));
        return true;
    }

    // A single extra stack or increase in one visible slot at the counter is
    // a purchase request. The engine decides the price, stock and affordability.
    private async Task<bool> ApplyShopItemsAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        FarmerDelta delta)
    {
        if (actor.LocationId != "SeedShop" || !CanExchange(session) || session.Private is not { } state ||
            delta.Acknowledged < session.BagSent || delta.Items is not { Cursor: null } items ||
            items.Size != LobbyProtocol.SlotCount(state.Backpack) || items.Worn.Count != 0 ||
            items.Replaced.Count + items.Counts.Count != 1) return false;
        var bag = state.Backpack;
        int slot = items.Replaced.Count == 1 ? items.Replaced.Keys.Single() : items.Counts.Keys.Single();
        if (slot < 0 || slot >= items.Size || slot >= bag.Slots.Length) return false;
        var previous = bag.Slots[slot];
        ItemHint? requested = items.Replaced.GetValueOrDefault(slot);
        if (items.Counts.TryGetValue(slot, out int count) && previous != null)
            requested = ItemHint.From(previous)! with { Quantity = count };
        if (requested is not { Id: "turnip-seed" or "bean-seed", Quality: ItemQuality.Normal } ||
            previous != null && !requested.Matches(previous)) return false;
        int quantity = requested.Quantity - (previous?.Quantity ?? 0);
        if (quantity <= 0) return false;
        await PurchaseSeedsAsync(connection, session, actor, state, requested.Id, quantity, slot);
        return true;
    }

    // Non-slash commands reach the server through the unmodified game chat.
    private async Task<bool> ApplyShopChatAsync(NetConnection connection, PeerSession session, OnlinePlayer actor, ChatInput chat)
    {
        if (chat.Recipient != 0 || !chat.Text.StartsWith("!buy", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = chat.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!parts[0].Equals("!buy", StringComparison.OrdinalIgnoreCase)) return false;
        string? id = parts.Length == 3 ? parts[1] switch { "472" => "turnip-seed", "473" => "bean-seed", _ => null } : null;
        if (id == null || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int qty) || qty < 1)
            return Reply("Use !buy 472 1 (20g) or !buy 473 1 (60g).");
        if (actor.LocationId != "SeedShop" || session.Private is not { } state || !CanExchange(session))
            return Reply("Visit the general store counter between 09:00 and 17:00.");
        var bag = state.Backpack;
        int slots = Math.Min(LobbyProtocol.SlotCount(bag), bag.Slots.Length);
        int slot = -1;
        for (int i = 0; i < slots; i++)
        {
            if (bag.Slots[i] == null && slot < 0) slot = i;
            if (bag.Slots[i] is { Quality: ItemQuality.Normal } stack && stack.DefinitionId == id)
            {
                slot = i;
                break;
            }
        }
        if (slot < 0) return Reply("No space in backpack.");
        var result = await PurchaseSeedsAsync(connection, session, actor, state, id, qty, slot);
        return Reply(result.Kind == ResultKind.Applied ? $"Purchased {qty} x {parts[1]}." : $"Purchase declined: {result.Error}.");

        bool Reply(string message)
        {
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, message));
            return true;
        }
    }

    private async Task<CommandResult> PurchaseSeedsAsync(NetConnection connection, PeerSession session,
        OnlinePlayer actor, PrivatePlayerState state, string item, int quantity, int slot)
    {
        var world = (await engine.InspectAsync()).World;
        var result = await engine.ExecuteAsync(new BuyItem(session.Id, item, quantity, slot, state.Backpack.Version,
            actor.MovementEpoch, world.Calendar.DayId, world.Shop.Version, world.Wallet.Version));
        var current = await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId);
        if (current != null) SyncPrivate(connection, session, current, result.Kind != ResultKind.Applied);
        return result;
    }
}
