using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum Milestone { Harvest, Catch, Expedition, Quest, Reader, Mastery, Treasure, Museum, Island, Keepsake, Family, Fair }

public sealed record DiscoveryState(ProjectContribution? Book = null, ProjectContribution? Note = null,
    RewardReceipt? Mastery = null, RewardReceipt? Treasure = null)
{
    public bool GuidePower => Book != null;
    public const int MasteryTarget = 100;
    internal static readonly ItemStack MasteryPrize = new("sealed-note", 1);
    internal static readonly ItemStack TreasurePrize = new("ore", 5);
    internal static readonly Position Cache = new(6, 6);
    internal static int MasteryPoints(int experience) => Math.Max(0, experience - SkillProgress.Thresholds[5]);

    internal static ImmutableSortedSet<Milestone> Earned(PlayerRecord player, CommunityState community, IslandState island, ImmutableArray<FestivalState> festivals)
    {
        var earned = ImmutableSortedSet.CreateBuilder<Milestone>();
        if (player.Activity.Counter(PlayerStat.ItemsHarvested).Value > 0) earned.Add(Milestone.Harvest);
        if (player.Activity.Counter(PlayerStat.FishCaught).Value > 0) earned.Add(Milestone.Catch);
        if (player.Mine.Deepest > 0) earned.Add(Milestone.Expedition);
        if (player.Quests.Any(q => q.Stage is QuestStage.Completed or QuestStage.Claimed)) earned.Add(Milestone.Quest);
        if (player.Discoveries.GuidePower) earned.Add(Milestone.Reader);
        if (player.Discoveries.Mastery != null) earned.Add(Milestone.Mastery);
        if (player.Discoveries.Treasure != null) earned.Add(Milestone.Treasure);
        if (community.Exhibits.Length == 2) earned.Add(Milestone.Museum);
        if (community.Island.HasValue) earned.Add(Milestone.Island);
        if (island.HasKeepsake) earned.Add(Milestone.Keepsake);
        if (!player.Children.IsEmpty) earned.Add(Milestone.Family);
        if (festivals.Any(f => f.Entries.GetValueOrDefault(player.Id)?.Reward != null)) earned.Add(Milestone.Fair);
        return earned.ToImmutable();
    }

    internal static WorldSnapshot Morning(WorldSnapshot w, Guid _) => w with
    {
        Players = w.Players.Select(p => p with { Achievements = Earned(p, w.Community, w.Island, w.Festivals) }).ToImmutableArray()
    };

    internal static void Validate(WorldSnapshot w, RewardAudit audit)
    {
        foreach (var p in w.Players)
        {
            var d = p.Discoveries;
            if (d == null || p.Mine == null || p.Achievements == null || w.SchemaVersion < 52 && (d != new DiscoveryState() || !p.Achievements.IsEmpty)
                || d.Mastery != null && p.MasteryExperience < MasteryTarget || d.Treasure != null && d.Note == null)
                throw new InvalidDataException("Invalid personal discovery.");
            void VerifyReading(ProjectContribution? cost, string item)
            {
                if (cost == null) return;
                if (cost.PlayerId != p.Id || cost.DisplaySlot.HasValue || cost.Item is not { Instance: null, Quantity: 1 }
                    || cost.Item.DefinitionId != item) throw new InvalidDataException("Invalid reading record.");
                audit.Cost(cost.CostId, p.Id, cost.Item, $"read:{item}");
            }
            VerifyReading(d.Book, "field-guide");
            VerifyReading(d.Note, "sealed-note");
            if (d.Mastery != null) audit.Add(d.Mastery, MasteryPrize, "mastery:reward", p.Id);
            if (d.Treasure != null) audit.Add(d.Treasure, TreasurePrize, "treasure:cache", p.Id);
            if (!p.Achievements.IsEmpty && !p.Achievements.IsSubsetOf(Earned(p, w.Community, w.Island, w.Festivals)))
                throw new InvalidDataException("Unearned achievement.");
        }
    }
}

public abstract record DiscoveryCommand(Guid SessionId, int Slot, long ExpectedBackpackVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public sealed record ReadBook(Guid SessionId, int Slot, long ExpectedBackpackVersion, long ExpectedMovementEpoch)
    : DiscoveryCommand(SessionId, Slot, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record ReadSecretNote(Guid SessionId, int Slot, long ExpectedBackpackVersion, long ExpectedMovementEpoch)
    : DiscoveryCommand(SessionId, Slot, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record ClaimMasteryReward(Guid SessionId, int Slot, long ExpectedBackpackVersion, long ExpectedMovementEpoch)
    : DiscoveryCommand(SessionId, Slot, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record ResolveTreasure(Guid SessionId, int Slot, long ExpectedBackpackVersion, long ExpectedMovementEpoch)
    : DiscoveryCommand(SessionId, Slot, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record EvaluateAchievement(long PlayerId, long ExpectedRevision);
public sealed record MasteryExperienceGained(long PlayerId, SkillKind Skill, int Amount, int Total) : ServerEvent;
public sealed record MasteryRewardClaimed(RewardReceipt Receipt, int Points) : ServerEvent;
public sealed record BookRead(ProjectContribution Cost) : ServerEvent;
public sealed record BookPowerUnlocked(long PlayerId, string Key) : ServerEvent;
public sealed record SecretNoteRead(ProjectContribution Cost, string Location, Position Target) : ServerEvent;
public sealed record TreasureResolved(RewardReceipt Receipt, string Location, Position Target) : ServerEvent;
public sealed record AchievementUnlocked(long PlayerId, Milestone Key) : ServerEvent;
public sealed record PerfectionProgressChanged(long PlayerId, int Earned, int Available) : ServerEvent;
