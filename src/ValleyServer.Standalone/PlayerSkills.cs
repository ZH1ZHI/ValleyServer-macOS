using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum SkillKind { Farming, Fishing, Foraging, Mining, Combat }

public sealed record SkillProgress(int Experience, int Level, long Version)
{
    // Cumulative thresholds for the standalone sample rules, indexed by level.
    public static ImmutableArray<int> Thresholds { get; } =
        [0, 100, 380, 770, 1300, 2150, 3300, 4800, 6900, 10000, 15000];
    public static SkillProgress Initial { get; } = new(0, 0, 0);

    internal static ImmutableSortedDictionary<SkillKind, SkillProgress> InitialSkills { get; } =
        Enum.GetValues<SkillKind>().ToImmutableSortedDictionary(skill => skill, _ => Initial);

    internal static int LevelFor(int experience)
    {
        int level = 0;
        while (level + 1 < Thresholds.Length && experience >= Thresholds[level + 1]) level++;
        return level;
    }

    internal bool IsValid() => Experience >= 0 && Experience <= Thresholds[^1] && Level == LevelFor(Experience)
        && (Experience == 0 ? Version == 0 : Version > 0 && Version <= Experience);
}

// Host rule input only. The expected version belongs to this player's specific skill.
public sealed record GrantSkillExperience(long PlayerId, SkillKind Skill, int Amount, long ExpectedVersion, string Source);
public sealed record SkillExperienceGained(long PlayerId, SkillKind Skill, int Requested, int Applied,
    SkillProgress Before, SkillProgress After, string Source) : ServerEvent;
public sealed record SkillLevelChanged(long PlayerId, SkillKind Skill, int Before, int After,
    long Version, string Source) : ServerEvent;
