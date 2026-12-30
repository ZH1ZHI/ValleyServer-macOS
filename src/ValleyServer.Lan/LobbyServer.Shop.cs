using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // The packet loop awaits each retail save. Do not charge a different
    // customer's pending menu interaction for time spent blocked on storage.
    private readonly Stopwatch tradeClock = Stopwatch.StartNew();

    // Store debits can precede inventory updates by the time the item spends
    // on the cursor. Other predictions should arrive together in either order.
    private sealed record SalePair(long Epoch, long BagVersion, long Started, int? Prediction, RetailOrder? Order,
        ShopStockDelta? Stock = null, bool Combined = false)
    {
        public bool Expired(OnlinePlayer player, PrivatePlayerState? state, long now) => player.MovementEpoch != Epoch ||
            state?.Backpack.Version != BagVersion || now - Started >
                (Stock?.SmithRow != null ? 5000 : Prediction < 0 ? 30_000 : 500);
    }

    // Vanilla predicts a NetIntDelta when the shop puts an item on the cursor.
    // Undo that prediction for the sender only. Never forward a client wallet
    // edit. The actual debit is broadcast by SyncPrivate after an atomic grant.
    private bool ApplyShopMoney(NetConnection connection, PeerSession session, OnlinePlayer actor, ReadOnlySpan<byte> frame,
        out RetailOrder? sale, out PassengerRoute? fare)
    {
        sale = null;
        fare = null;
        var route = FareAt(actor.LocationId);
        if (route == null && actor.LocationId != "CommunityCenter" && !RetailCatalog.IsShop(actor.LocationId) ||
            session.Private is not { } state) return false;
        var r = NetReader.Frame(frame, 13, actor.PlayerId, out _);
        var fields = r.Root(NetSchema.Team, out var clock);
        if (clock.Client == 0) return false;
        // Vanilla 1.6.15 can report both a cash delta and matching earnings.
        // Field 1 follows the shared wallet (0) and precedes a personal one (17).
        int amount;
        bool stockOnly = fields.Has(35) && fields.Only(35);
        int? earnings = null;
        if (stockOnly) amount = 0;
        else if (state.WalletMode == WalletMode.Shared)
        {
            if (!fields.Has(0) || !fields.Only(0, 1, 35)) return false;
            amount = r.Int32();
            if (fields.Has(1)) earnings = r.Int32();
        }
        else
        {
            if (!fields.Has(17) || !fields.Only(1, 17, 35)) return false;
            if (fields.Has(1)) earnings = r.Int32();
            if (!LobbyProtocol.ReadPersonalDebit(ref r, actor.PlayerId, session.PersonalWallet, out amount)) return false;
        }
        ShopStockDelta? stock = null;
        if (fields.Has(35) && (amount > 0 ||
            (stock = ShopStockDelta.Read(ref r, clock, actor.LocationId, actor.PlayerId)) == null)) return false;
        if (!r.End || !stockOnly && amount == 0 || amount == int.MinValue ||
            earnings.HasValue && (amount <= 0 || earnings != amount)) return false;
        if (!session.Team.Accept(clock.Client, clock.Host)) return true;
        if (!stockOnly)
        {
            var local = state with { Gold = Math.Max(0, amount) };
            var undo = state with { Gold = Math.Max(0, -amount) };
            session.Team.Send(tick => Send(connection,
                LobbyProtocol.MoneyUpdate(local, undo, new(tick, clock.Client), session.PersonalWallet)));
        }
        if (stock != null && !session.Stock.Observe(stock))
        {
            CancelSale(session);
            session.CorrectPlayer = true;
            return true;
        }
        if (route != null)
        {
            session.Fare = null;
            if (amount == -route.Fare && CanExchange(session) &&
                (route == PassengerRoute.Ferry ? state.Restoration.FerryReady : state.Restoration.BusReady))
                fare = route;
            return true;
        }
        if (actor.LocationId == "CommunityCenter")
        {
            if (session.Note.Room == 4 && CanExchange(session) && amount < 0)
                session.Note.VaultDebit = (-amount, tradeClock.ElapsedMilliseconds);
            return true;
        }
        if (CanExchange(session)) sale = MatchSale(session, actor, state, stockOnly ? null : amount, null, stock);
        else CancelSale(session);
        return true;
    }

    private static void CancelSale(PeerSession session)
    {
        if (session.Sale?.Order != null || session.Sale?.Stock != null || session.Smith != null) session.CorrectPlayer = true;
        session.Sale = null;
        session.Smith = null;
        session.Livestock = null;
    }

    private RetailOrder? MatchSale(PeerSession session, OnlinePlayer actor, PrivatePlayerState state,
        int? prediction, RetailOrder? order, ShopStockDelta? stock = null)
    {
        long now = tradeClock.ElapsedMilliseconds;
        var pair = session.Sale ?? new(actor.MovementEpoch, state.Backpack.Version, now, null, null);
        // Repeated clicks can add units to the same stack on the cursor. Sum
        // debits only. Opposite signs or two item requests are ambiguous.
        bool accumulate = pair.Prediction is < 0 && prediction is < 0 &&
            (long)pair.Prediction + prediction > int.MinValue;
        if (order != null && (session.Smith != null || pair.Stock?.SmithRow != null) ||
            pair.Order != null && stock?.SmithRow != null ||
            pair.Expired(actor, state, now) || pair.Prediction.HasValue && prediction.HasValue && !accumulate ||
            pair.Order != null && order != null ||
            stock != null && pair.Stock != null && stock.Key != pair.Stock.Key)
        {
            CancelSale(session);
            if (order != null) session.CorrectPlayer = true;
            return null;
        }
        pair = pair with
        {
            Combined = pair.Combined || accumulate,
            Prediction = accumulate ? pair.Prediction + prediction : pair.Prediction ?? prediction,
            Order = pair.Order ?? order,
            Stock = stock ?? pair.Stock
        };
        if (pair.Prediction is not int amount || pair.Order is not { } request ||
            (actor.LocationId == "Forest" || request.ItemId is "milk-pail" or "shears") && pair.Stock == null)
        {
            session.Sale = pair;
            return null;
        }
        session.Sale = null;
        // Both tools cost the same. Pair by the buyer's exact stock key,
        // never by price alone, even if the backpack arrived first.
        if (pair.Stock?.Tool is string tool && (request.ItemId != tool || request.Selling || request.Quantity != 1))
        {
            session.CorrectPlayer = true;
            return null;
        }
        // The engine also checks the actual inventory, day, hours, stock and funds.
        int price = RetailCatalog.UnitPrice(actor.LocationId, request.ItemId, request.Selling, request.Quality,
            session.Farm.DayId, session.WorldId);
        if (price > 0 && (long)price * request.Quantity == (request.Selling ? amount : -amount))
            return request with { Cart = pair.Stock?.Cart };
        session.CorrectPlayer = true;
        return null;
    }

    private async Task<bool> ApplyShopItemsAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        FarmerDelta delta)
    {
        if (!RetailCatalog.IsShop(actor.LocationId) || !CanExchange(session) || session.Private is not { } state ||
            delta.Acknowledged < session.BagSent || delta.Items is not { Cursor: null } items ||
            items.Size != LobbyProtocol.SlotCount(state.Backpack) || items.Worn.Count != 0 ||
            items.RefillSlot.HasValue) return false;

        var bag = state.Backpack;
        ItemHint? product = null;
        bool selling = false;
        int quantity = 0;
        var slots = ImmutableArray.CreateBuilder<RetailSlot>();
        foreach (int slot in items.Replaced.Keys.Concat(items.Counts.Keys))
        {
            if (slot < 0 || slot >= items.Size || slot >= bag.Slots.Length) return false;
            var before = bag.Slots[slot];
            if (before?.Instance != null) return false;
            ItemHint? after = items.Replaced.GetValueOrDefault(slot);
            if (items.Counts.TryGetValue(slot, out int count))
            {
                if (before == null) return false;
                after = ItemHint.From(before)! with { Quantity = count };
            }
            if (after != null && before != null && !after.Matches(before)) return false;
            int change = (after?.Quantity ?? 0) - (before?.Quantity ?? 0);
            if (change == 0) continue;
            var item = (after ?? ItemHint.From(before))! with { Quantity = 1 };
            if (product != null && (item != product || selling != (change < 0))) return false;
            selling = change < 0;
            product = item;
            int units = Math.Abs(change);
            if (units > int.MaxValue - quantity) return false;
            quantity += units;
            slots.Add(new(slot, units));
        }
        if (product == null) return false;
        if (actor.LocationId == "Forest" && (selling || !TravelingCart.ByItem.ContainsKey(product.Id) ||
            Math.Abs(actor.Position.X - TravelingCart.Counter.X) > 1.5 ||
            Math.Abs(actor.Position.Y - TravelingCart.Counter.Y) > 1.5)) return false;
        var request = new RetailOrder(session.Id, product.Id, selling, quantity, product.Quality, slots.ToImmutable(),
            bag.Version, actor.MovementEpoch);
        if (MatchSale(session, actor, state, null, request) is { } trade)
            await SendRetailOrderAsync(connection, session, actor, trade);
        return true;
    }

    private async Task<bool> ApplyShopChatAsync(NetConnection connection, PeerSession session, OnlinePlayer actor, ChatInput chat)
    {
        if (chat.Recipient != 0 || !chat.Text.StartsWith('!')) return false;
        var parts = chat.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool selling = parts[0].Equals("!sell", StringComparison.OrdinalIgnoreCase);
        if (!selling && !parts[0].Equals("!buy", StringComparison.OrdinalIgnoreCase)) return false;
        string? id = parts.Length is 3 or 4 ? parts[1] switch
        {
            "388" => "wood", "390" => "stone", "178" => "cc-178", "297" => "grass-starter",
            "pail" or "milk-pail" => "milk-pail", "shears" => "shears",
            "472" => "turnip-seed", "473" => "bean-seed", "368" => "fertilizer",
            "369" => "quality-fertilizer", "370" => "retaining-soil",
            "24" => "turnip", "188" => "bean", "378" => "ore", "685" => "bait",
            var code when SpecialCrop.Seeds.ContainsKey("seed-" + code) => "seed-" + code,
            var tree when Orchard.Seeds.ContainsKey("sapling-" + tree) => "sapling-" + tree,
            var fruit when Orchard.Products.ContainsKey("cc-" + fruit) => "cc-" + fruit,
            var code when code.Length == 3 && int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                => MarketCrop.All.FirstOrDefault(c => c.SeedNumber == number)?.SeedId
                    ?? MarketCrop.All.FirstOrDefault(c => c.ProductNumber == number)?.ProductId,
            _ => null
        } : null;
        if (id == null || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int qty) || qty < 1)
            return Reply("Use !buy 472 1 or !sell 24 1 at a counter. Optional final word is an order ID.");
        if (!RetailCatalog.IsShop(actor.LocationId) || session.Private is not { } state || !CanExchange(session) ||
            session.Sale != null) return Reply("Visit the appropriate shop counter with an empty cursor.");
        var order = new RetailOrder(session.Id, id, selling, qty, ItemQuality.Normal, [], state.Backpack.Version,
            actor.MovementEpoch, parts.Length == 4 ? parts[3] : null);
        var result = await SendRetailOrderAsync(connection, session, actor, order);
        if (result is null or { Kind: ResultKind.Rejected }) return true;
        if (result.Kind == ResultKind.NoChange) return Reply($"Already processed order {order.RequestId}.");
        return Reply($"{(selling ? "Sold" : "Purchased")} {qty} x {parts[1]}.");

        bool Reply(string message)
        {
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, message));
            return true;
        }
    }

    // A null result means the in-memory settlement is pending storage. Do not
    // report success or tell the player that the order can be placed again.
    private async Task<CommandResult?> SendRetailOrderAsync(NetConnection connection, PeerSession session,
        OnlinePlayer actor, RetailOrder request)
    {
        var result = await engine.ExecuteAsync(request);
        bool pending = false;
        if (result.Kind != ResultKind.Rejected)
        {
            // The packet loop awaits this barrier before any authoritative bag
            // or wallet update. The engine commits one snapshot for the lot.
            tradeClock.Stop();
            try { await engine.CheckpointAsync("retail receipt"); }
            // FileSnapshotStore also reads the manifest and validates the
            // previous generations before publishing a new one.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                or System.Text.Json.JsonException or AggregateException)
            {
                pending = true;
                Console.Error.WriteLine($"Retail checkpoint pending. {e.Message}");
                checkpoints?.Request("retail retry");
                string warning = request.RequestId is { } id ? $"Order {id} pending save. Retry with the same ID."
                    : "Trade pending save. Check your wallet and bag before another order.";
                Send(connection, LobbyProtocol.Notice(actor.PlayerId, warning));
            }
            finally { tradeClock.Start(); }
        }
        var current = await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId);
        if (current != null) SyncPrivate(connection, session, current, result.Kind != ResultKind.Applied);
        if (result.Kind == ResultKind.Rejected)
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, $"Trade declined: {result.Error}."));
        return pending ? null : result;
    }
}
