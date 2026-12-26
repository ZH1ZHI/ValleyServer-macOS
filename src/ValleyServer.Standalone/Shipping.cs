using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public sealed record ShippingEntry(Guid Id, long DayId, long PlayerId, ItemStack Item, int UnitPrice)
{
    public long Value => (long)UnitPrice * Item.Quantity;
}

public sealed record PassoutLoss(long PlayerId, Guid IncidentId, long WalletOwner, long Amount);
public sealed record FarmClose(WalletMode Mode, ImmutableArray<ShippingEntry> Shipments, ImmutableArray<PassoutLoss> Losses)
{
    public long Revenue => Shipments.Sum(e => e.Value);
}

public sealed record ShippingState([property: JsonRequired] long Version, ImmutableArray<ShippingEntry> Pending)
{
    public static ShippingState Empty { get; } = new(0, []);
    public long PendingRevenue => Pending.Sum(e => e.Value);

    internal ShippingState ForOwner(long playerId) => Pending.All(e => e.PlayerId == playerId)
        ? this : this with { Pending = Pending.Where(e => e.PlayerId == playerId).ToImmutableArray() };

    // The ledger records the host quote, including the quality of the actual
    // stack. An offering ID alone does not make a product saleable.
    public static int Quote(ItemStack item)
    {
        int price = item.DefinitionId switch
        {
            "wood" => 2, "stone" => 3, "fiber" => 4, "ore" => 15, "relic" => 60,
            "turnip" => 35, "bean" => 20, "apple" => 40, "wild-herb" => 12,
            "river-fish" => 25, "lake-fish" => 32, "roe" => 20,
            "egg" => 12, "milk" => 18,
            "pickled-turnip" => 90, "apple-juice" => 140,
            "cc-16" => 50, "cc-18" => 30, "cc-20" => 60, "cc-22" => 40,
            "cc-396" or "cc-398" => 80, "cc-402" => 50,
            "cc-404" => 40, "cc-406" => 80, "cc-408" => 90, "cc-410" => 20,
            "cc-412" => 70, "cc-414" => 150, "cc-416" => 100, "cc-418" => 60,
            "cc-80" => 25, "cc-86" => 50, "cc-84" => 75, "cc-82" or "cc-536" => 100, "cc-62" => 180,
            "cc-709" => 15, "cc-257" => 150, "cc-420" => 75, "cc-78" => 25,
            "cc-92" => 2, "cc-330" => 20, "cc-881" => 12, "cc-851" => 400, "cc-852" => 500,
            "cc-88" => 100, "cc-90" => 75,
            var id when Workshop.Flavors.TryGetValue(id, out var good) => good.Price,
            var id when Workshop.Products.TryGetValue(id, out var processed) => processed.Price,
            var id when Ranch.Products.TryGetValue(id, out var produce) => produce.Price,
            var id when SpecialCrop.Products.TryGetValue(id, out var special) => special.Price,
            var id when Orchard.Products.TryGetValue(id, out var fruit) => fruit.SalePrice,
            var id when MarketCrop.Products.TryGetValue(id, out var product) => product.SalePrice,
            var id when FishSpecies.ByItem.TryGetValue(id, out var fish) => fish.Price,
            var id when TravelingCart.ByItem.TryGetValue(id, out var product) => product.BasePrice,
            _ => 0
        };
        return item.Quality switch
        {
            ItemQuality.Normal => price, ItemQuality.Silver => price * 5 / 4,
            ItemQuality.Gold => price * 3 / 2, ItemQuality.Iridium => price * 2,
            _ => 0
        };
    }

    internal static string Source(long dayId) => FormattableString.Invariant($"shipping:{dayId}");
    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        var state = world.Shipping;
        var close = world.LastSettlement?.Economy;
        if (world.SchemaVersion < 33)
        {
            if (close != null || (state != null && (state.Version != 0 || !state.Pending.IsDefaultOrEmpty)))
                throw new InvalidDataException("Unexpected legacy shipping state.");
            return;
        }
        if (state == null || state.Pending.IsDefault || state.Version < state.Pending.Length || state.Version > world.Revision)
            throw new InvalidDataException("Invalid shipping state.");
        var owners = world.Players.ToDictionary(p => p.Id);
        var refs = new Dictionary<Guid, ShippingEntry>();
        void Inspect(ImmutableArray<ShippingEntry> entries, long day)
        {
            long remaining = WalletState.Limit;
            foreach (var entry in entries)
            {
                if (entry == null || !refs.TryAdd(entry.Id, entry) || (day == world.Calendar.DayId ? !owners.ContainsKey(entry.PlayerId) : !world.WasPlayer(entry.PlayerId))
                    || entry.DayId != day || entry.Item is not { Quantity: > 0, Instance: null } item
                    || string.IsNullOrWhiteSpace(item.DefinitionId) || !definitions.TryGetValue(item.DefinitionId, out var definition)
                    || !InventoryModel.SupportsResource(definition, item.Quantity) || entry.UnitPrice <= 0
                    || Quote(item) != entry.UnitPrice || entry.Value > remaining)
                    throw new InvalidDataException("Invalid shipping entry.");
                remaining -= entry.Value;
            }
        }
        Inspect(state.Pending, world.Calendar.DayId);
        if (state.PendingRevenue > WalletState.Limit - world.Wallet.Gold.Values.Sum())
            throw new InvalidDataException("Shipping would exceed wallet capacity.");
        foreach (var group in state.Pending.GroupBy(e => e.PlayerId))
            if (group.Sum(e => (long)e.Item.Quantity) > long.MaxValue - owners[group.Key].Activity.Counter(PlayerStat.ItemsShipped).Value)
                throw new InvalidDataException("Shipping would overflow player statistics.");
        if (close != null)
        {
            if (close.Shipments.IsDefault || close.Losses.IsDefault || !Enum.IsDefined(close.Mode))
                throw new InvalidDataException("Invalid closing report.");
            Inspect(close.Shipments, world.LastSettlement!.DayId);
            var incidents = new HashSet<Guid>();
            var players = new HashSet<long>();
            foreach (var loss in close.Losses)
                if (loss == null || loss.Amount is < 1 or > 100 || loss.IncidentId == Guid.Empty
                    || !incidents.Add(loss.IncidentId) || !world.WasPlayer(loss.PlayerId) || !players.Add(loss.PlayerId)
                    || loss.WalletOwner != (close.Mode == WalletMode.Shared ? 0 : loss.PlayerId))
                    throw new InvalidDataException("Invalid rescue charge.");
        }
        if (refs.Count == 0) return;
        if (world.ItemFlows!.Any(f => f.ClosedOperationId is Guid id && refs.ContainsKey(id)))
            throw new InvalidDataException("Withdrawn shipment still listed.");
        foreach (var flow in world.ItemFlows!)
        {
            if (!refs.Remove(flow.OperationId, out var entry)) continue;
            if (flow.Kind != ItemFlowKind.Consume || flow.RuleReference != Source(entry.DayId) || flow.Item != entry.Item
                || flow.Change.InventoryId != InventoryModel.BackpackId(entry.PlayerId))
                throw new InvalidDataException("Shipping deposit mismatch.");
        }
        if (refs.Count > 0) throw new InvalidDataException("Missing shipping deposit.");
    }
}

public abstract record ShippingCommand(Guid SessionId, long ExpectedBackpackVersion, long ExpectedShippingVersion,
    long ExpectedMovementEpoch, long ExpectedDayId) : AwakePlayerCommand(SessionId);
public sealed record DepositShippingItem(Guid SessionId, int SourceSlot, int Quantity, long ExpectedBackpackVersion,
    long ExpectedShippingVersion, long ExpectedMovementEpoch, long ExpectedDayId)
    : ShippingCommand(SessionId, ExpectedBackpackVersion, ExpectedShippingVersion, ExpectedMovementEpoch, ExpectedDayId);
public sealed record WithdrawShippingItem(Guid SessionId, Guid EntryId, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedShippingVersion, long ExpectedMovementEpoch, long ExpectedDayId)
    : ShippingCommand(SessionId, ExpectedBackpackVersion, ExpectedShippingVersion, ExpectedMovementEpoch, ExpectedDayId);

public sealed record ShippingItemDeposited(ShippingEntry Entry, long Version) : ServerEvent;
public sealed record ShippingItemWithdrawn(ShippingEntry Entry, Guid RefundId, long Version) : ServerEvent;
public sealed record ShippingSettled(Guid TransitionId, long ClosingDayId, long Version, FarmClose Report) : ServerEvent;
public sealed record PlayerLossesApplied(PassoutLoss Loss, bool Overnight, LostItem? Item = null) : ServerEvent;
