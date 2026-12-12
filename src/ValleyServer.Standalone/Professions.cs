using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record ProfessionDefinition(string Id, SkillKind Skill, int RequiredLevel, string? ParentId);
public sealed record ProfessionState(string? Basic, string? Advanced, long Version)
{
    public static ProfessionState Initial { get; } = new(null, null, 0);
    internal static ImmutableSortedDictionary<SkillKind, ProfessionState> InitialStates { get; } =
        Enum.GetValues<SkillKind>().ToImmutableSortedDictionary(skill => skill, _ => Initial);
}

public static class Professions
{
    // Synthetic branches. Both the command handler and snapshot validator use this catalog.
    public static ImmutableArray<ProfessionDefinition> All { get; } =
    [
        .. Branch(SkillKind.Farming, "grower", "horticulturist", "seed-keeper"),
        .. Branch(SkillKind.Farming, "herder", "dairy-farmer", "shepherd"),
        .. Branch(SkillKind.Fishing, "angler", "river-guide", "deep-sea-angler"),
        .. Branch(SkillKind.Fishing, "trapper", "net-maker", "shellfish-farmer"),
        .. Branch(SkillKind.Foraging, "gatherer", "herbalist", "mushroom-picker"),
        .. Branch(SkillKind.Foraging, "forester", "arborist", "resin-tapper"),
        .. Branch(SkillKind.Mining, "miner", "prospector", "smelter"),
        .. Branch(SkillKind.Mining, "geologist", "gem-cutter", "surveyor"),
        .. Branch(SkillKind.Combat, "guardian", "sentinel", "protector"),
        .. Branch(SkillKind.Combat, "scout", "tracker", "ranger")
    ];

    private static ProfessionDefinition[] Branch(SkillKind skill, string basic, string first, string second) =>
        [new(basic, skill, 5, null), new(first, skill, 10, basic), new(second, skill, 10, basic)];

    internal static ProfessionDefinition? Find(SkillKind skill, string id) =>
        All.FirstOrDefault(p => p.Skill == skill && p.Id == id);

    internal static bool Valid(PlayerRecord player, int schema)
    {
        var states = player.Professions;
        if (states is null) return false;
        if (schema < 17) return states.IsEmpty || states.SequenceEqual(ProfessionState.InitialStates);
        if (states.Count != player.Skills.Count) return false;
        foreach (var (skill, state) in states)
        {
            if (state is null || !player.Skills.TryGetValue(skill, out var progress) || state.Version < 0) return false;
            if (state == ProfessionState.Initial) continue;
            if (progress.Level < 5 || state.Version == 0) return false;
            if (state.Basic is null)
            {
                if (state.Advanced is not null || state.Version < 2) return false;
                continue;
            }
            if (Find(skill, state.Basic) is not { ParentId: null } basic || progress.Level < basic.RequiredLevel) return false;
            if (state.Advanced is not null && (state.Version < 2 || Find(skill, state.Advanced) is not { } advanced
                || advanced.ParentId != basic.Id || progress.Level < advanced.RequiredLevel)) return false;
        }
        return true;
    }
}

public sealed record ChooseProfession(Guid SessionId, SkillKind Skill, string ProfessionId, long ExpectedVersion) : AwakePlayerCommand(SessionId);
public sealed record ResetProfession(Guid SessionId, SkillKind Skill, long ExpectedVersion) : AwakePlayerCommand(SessionId);
public sealed record ProfessionChosen(long PlayerId, SkillKind Skill, string ProfessionId,
    ProfessionState Before, ProfessionState After) : ServerEvent;
public sealed record ProfessionChanged(long PlayerId, SkillKind Skill, ProfessionState Before, ProfessionState After) : ServerEvent;
