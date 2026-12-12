using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum DevelopmentPath { Undecided, Community, Membership }
public enum BundleKind { Supplies, Harvest }
public sealed record ProjectContribution(Guid CostId, long PlayerId, ItemStack Item, int? DisplaySlot = null);
public sealed record CommunityState(long Version, DevelopmentPath Path, ImmutableArray<ProjectContribution> Bundles,
    ImmutableSortedDictionary<BundleKind, RewardReceipt> BundleRewards, ImmutableArray<ProjectContribution> Exhibits,
    RewardReceipt? MuseumReward = null, Guid? Island = null, bool Ferry = false)
{
    public static CommunityState Empty { get; } = new(0, DevelopmentPath.Undecided, [],
        ImmutableSortedDictionary<BundleKind, RewardReceipt>.Empty, []);
    public string? IslandId => Island is Guid id ? $"island-{id:N}" : null;
    internal LocationDefinition IslandRoom() => new(IslandId!, 24, 24, false, Island);
    internal static readonly ImmutableArray<ItemDefinition> Samples =
        [new("field-guide", "Field guide", 99), new("sealed-note", "Sealed note", 99)];

    public static ImmutableArray<ItemStack> Materials(BundleKind kind) => kind switch
    {
        BundleKind.Supplies => [new("wood", 5), new("stone", 3)],
        BundleKind.Harvest => [new("turnip", 1), new("bean", 1)],
        _ => []
    };
    internal static BundleKind BundleFor(string item) => item is "wood" or "stone" ? BundleKind.Supplies : BundleKind.Harvest;
    internal bool Complete(BundleKind kind) => Materials(kind).All(m => Bundles.Any(c => c.Item.DefinitionId == m.DefinitionId));
    internal static ItemStack Prize(BundleKind kind) => new(kind == BundleKind.Supplies ? "bait" : "berry", 2);
    internal static readonly ItemStack MuseumPrize = new("field-guide", 1);

    internal static void Validate(WorldSnapshot w, Dictionary<string, LocationDefinition> locations, RewardAudit audit)
    {
        var state = w.Community;
        if (state == null || state.Version < 0 || state.Version > w.Revision || !Enum.IsDefined(state.Path)
            || state.Bundles.IsDefault || state.BundleRewards == null || state.Exhibits.IsDefault
            || state.Version == 0 && (state.Path != DevelopmentPath.Undecided || state.Exhibits.Length != 0)
            || w.SchemaVersion < 50 && state.Version != 0 || (state.Path == DevelopmentPath.Community) != !state.Bundles.IsEmpty
            || state.Path == DevelopmentPath.Undecided && state.Island != null || state.Ferry && state.Island == null
            || state.IslandId is { } island && (state.Island == Guid.Empty || locations.GetValueOrDefault(island) != state.IslandRoom()))
            throw new InvalidDataException("Invalid community state.");
        var items = new HashSet<string>();
        var slots = new HashSet<int>();
        foreach (var c in state.Bundles.Concat(state.Exhibits))
        {
            if (c == null || c.Item is not { Instance: null, DefinitionId: not null } item || !items.Add(item.DefinitionId))
                throw new InvalidDataException("Invalid or duplicate contribution.");
            if (c.DisplaySlot is int slot)
            {
                if (slot is < 0 or > 7 || !slots.Add(slot) || item.DefinitionId is not ("ore" or "relic") || item.Quantity != 1
                    || !state.Exhibits.Contains(c)) throw new InvalidDataException("Invalid exhibit.");
                audit.Cost(c.CostId, c.PlayerId, item, "museum:donate");
            }
            else
            {
                var kind = BundleFor(item.DefinitionId);
                if (!state.Bundles.Contains(c) || !Materials(kind).Any(m => m.DefinitionId == item.DefinitionId && m.Quantity == item.Quantity))
                    throw new InvalidDataException("Invalid bundle item.");
                audit.Cost(c.CostId, c.PlayerId, item, $"bundle:{kind}");
            }
        }
        if (state.Path == DevelopmentPath.Community && state.Island.HasValue != (state.Bundles.Length == 4))
            throw new InvalidDataException("Invalid restoration status.");
        foreach (var (kind, receipt) in state.BundleRewards)
        {
            if (!Enum.IsDefined(kind) || !state.Complete(kind) || receipt == null) throw new InvalidDataException("Unearned bundle reward.");
            audit.Add(receipt, Prize(kind), $"bundle:reward:{kind}");
        }
        if (state.MuseumReward is { } reward)
        {
            if (state.Exhibits.Length != 2) throw new InvalidDataException("Unearned museum reward.");
            audit.Add(reward, MuseumPrize, "museum:reward");
        }
    }
}

public abstract record CommunityCommand(Guid SessionId, long ExpectedVersion, long ExpectedBackpackVersion, long ExpectedMovementEpoch)
    : TownCommand(SessionId, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record ContributeBundle(Guid SessionId, long ExpectedVersion, long ExpectedBackpackVersion, long ExpectedMovementEpoch,
    BundleKind Bundle, int SourceSlot) : CommunityCommand(SessionId, ExpectedVersion, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record ClaimBundleReward(Guid SessionId, long ExpectedVersion, long ExpectedBackpackVersion, long ExpectedMovementEpoch,
    BundleKind Bundle, int TargetSlot) : CommunityCommand(SessionId, ExpectedVersion, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record BuyJojaMembership(Guid SessionId, long ExpectedVersion, long ExpectedBackpackVersion, long ExpectedMovementEpoch,
    long ExpectedWalletVersion) : CommunityCommand(SessionId, ExpectedVersion, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record PurchaseCommunityUpgrade(Guid SessionId, long ExpectedVersion, long ExpectedBackpackVersion, long ExpectedMovementEpoch,
    long ExpectedWalletVersion) : CommunityCommand(SessionId, ExpectedVersion, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record DonateMuseumItem(Guid SessionId, long ExpectedVersion, long ExpectedBackpackVersion, long ExpectedMovementEpoch,
    int SourceSlot, int DisplaySlot) : CommunityCommand(SessionId, ExpectedVersion, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record RearrangeMuseum(Guid SessionId, long ExpectedVersion, long ExpectedBackpackVersion, long ExpectedMovementEpoch,
    int From, int To) : CommunityCommand(SessionId, ExpectedVersion, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record ClaimMuseumReward(Guid SessionId, long ExpectedVersion, long ExpectedBackpackVersion, long ExpectedMovementEpoch,
    int TargetSlot) : CommunityCommand(SessionId, ExpectedVersion, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record UpdateRoute(bool Enabled, long ExpectedVersion);

public sealed record BundleContributionAdded(BundleKind Bundle, ProjectContribution Contribution, long Version) : ServerEvent;
public sealed record BundleCompleted(BundleKind Bundle, long Version) : ServerEvent;
public sealed record BundleRewardClaimed(BundleKind Bundle, RewardReceipt Reward, long Version) : ServerEvent;
public sealed record CommunityRoomCompleted(string Room, long Version) : ServerEvent;
public sealed record CommunityCenterRestored(long Version) : ServerEvent;
public sealed record JojaMembershipPurchased(long PlayerId, long Paid, long Version) : ServerEvent;
public sealed record CommunityUpgradePurchased(long PlayerId, long Paid, long Version) : ServerEvent;
public sealed record WorldAreaUnlocked(string Area, LocationDefinition Location, long Version) : ServerEvent;
public sealed record WorldRouteChanged(string Route, bool Enabled, long Version) : ServerEvent;
public sealed record MuseumItemDonated(ProjectContribution Contribution, long Version) : ServerEvent;
public sealed record MuseumLayoutChanged(ImmutableArray<ProjectContribution> Exhibits, long Version) : ServerEvent;
public sealed record MuseumRewardClaimed(RewardReceipt Reward, long Version) : ServerEvent;
