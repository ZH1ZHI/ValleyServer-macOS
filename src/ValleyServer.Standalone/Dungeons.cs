using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Buffers.Binary;

namespace ValleyServer.Standalone;

public enum DungeonDifficulty { Standard, Challenge }
public sealed record DungeonRules(long Version = 0, DungeonDifficulty Difficulty = DungeonDifficulty.Standard, bool Bridge = false);
public sealed record MineProgress(int Deepest, long Version, ImmutableSortedDictionary<int, Guid> Rewards)
{
    // The original two shared floors used Deepest. Preserve their on-disk
    // representation and keep further LAN progress out of the six-room
    // generated dungeon's bridge, reward and entry checks.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int ShaftDepth { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int ConnectedDepth => ShaftDepth == 0 ? Math.Min(2, Deepest) : ShaftDepth;

    public static MineProgress Empty { get; } = new(0, 0, ImmutableSortedDictionary<int, Guid>.Empty);

    internal static void Validate(WorldSnapshot w)
    {
        if (w.Dungeon == null || !Enum.IsDefined(w.Dungeon.Difficulty) || w.Dungeon.Version < 0
            || w.Dungeon.Version > w.Revision || w.Dungeon.Version == 0 && w.Dungeon != new DungeonRules()
            || w.SchemaVersion < 44 && w.Dungeon.Version != 0)
            throw new InvalidDataException("Invalid dungeon settings.");
        var pending = new Dictionary<Guid, (long Id, int Floor)>();
        foreach (var p in w.Players)
        {
            var m = p.Mine;
            if (m == null || m.Rewards == null || m.Deepest is < 0 or > DungeonLevel.LastFloor
                || (m.Deepest > 3 && !w.Dungeon.Bridge) || m.Version > w.Revision
                || (m.Deepest == 0 && m.ShaftDepth == 0 ? m.Version != 0 : m.Version < 1)
                || m.ShaftDepth != 0 && (m.ShaftDepth is < 3 or > MineSite.LastFloor || w.SchemaVersion < 44 ||
                    !w.Locations.Any(l => l.Id == MineSite.Floors[m.ShaftDepth - 1].LocationId))
                || m.Version < m.Rewards.Count || (w.SchemaVersion < 44 && m.Deepest != 0))
                throw new InvalidDataException("Invalid mine progress.");
            foreach (var (floor, id) in m.Rewards)
                if (floor < 1 || floor > m.Deepest || !pending.TryAdd(id, (p.Id, floor)))
                    throw new InvalidDataException("Invalid mine reward.");
        }
        if (pending.Count == 0) return;
        if (w.ItemFlows == null) throw new InvalidDataException("Missing mine rewards.");
        foreach (var flow in w.ItemFlows)
            if (pending.Remove(flow.OperationId, out var key) && (flow.Kind != ItemFlowKind.Grant
                || flow.Change.InventoryId != InventoryModel.BackpackId(key.Id) || flow.Item != DungeonLevel.Reward(key.Floor)
                || flow.RuleReference != DungeonLevel.Source(key.Floor)))
                throw new InvalidDataException("Mine reward mismatch.");
        if (pending.Count != 0) throw new InvalidDataException("Unrecorded mine reward.");
    }
}

public sealed record DungeonLevel(Guid Id, int Number, long DayId, uint Seed, LocationDefinition Room,
    DungeonDifficulty Difficulty, long Version = 0, int SwitchMask = 0, bool Ladder = false)
{
    public ImmutableSortedDictionary<Guid, MonsterState> Monsters { get; init; } = ImmutableSortedDictionary<Guid, MonsterState>.Empty;
    public ImmutableSortedDictionary<Guid, StarOrb> Orbs { get; init; } = ImmutableSortedDictionary<Guid, StarOrb>.Empty;
    public const int LastFloor = 6;
    public static readonly Position Entrance = new(4, 4);
    public static readonly Position Landing = new(3, 2);
    public static readonly Position Exit = new(7, 2);
    public bool GateOpen => SwitchMask == 3;
    public static Position Switch(int index) => new(index == 0 ? 2 : 4, 3);
    internal static ItemStack Reward(int floor) => new("ore", floor);
    internal static string Source(int floor) => FormattableString.Invariant($"mine:reward:{floor}");

    internal static DungeonLevel Generate(Guid world, long day, int floor, DungeonDifficulty difficulty)
    {
        var id = Guid.NewGuid();
        Span<byte> input = stackalloc byte[32];
        world.TryWriteBytes(input);
        BinaryPrimitives.WriteInt64LittleEndian(input[16..], day);
        BinaryPrimitives.WriteInt32LittleEndian(input[24..], floor);
        BinaryPrimitives.WriteInt32LittleEndian(input[28..], (int)difficulty);
        uint seed = BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(input));
        return new(id, floor, day, seed, new($"cave-{id:N}", 10, 8, false, id), difficulty);
    }
}

public sealed record GenerateDungeonLevel(int Floor, long ExpectedDayId);
public sealed record RetireDungeonLevel(Guid LevelId, long ExpectedVersion);
public sealed record ChangeDungeonDifficulty(DungeonDifficulty Difficulty, long ExpectedVersion);
public sealed record EnterDungeonLevel(Guid SessionId, int Floor, long ExpectedDayId, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public abstract record DungeonCommand(Guid SessionId, Guid LevelId, long ExpectedLevelVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public sealed record ActivateDungeonSwitch(Guid SessionId, Guid LevelId, long ExpectedLevelVersion, long ExpectedMovementEpoch, int Index)
    : DungeonCommand(SessionId, LevelId, ExpectedLevelVersion, ExpectedMovementEpoch);
public sealed record UseLadder(Guid SessionId, Guid LevelId, long ExpectedLevelVersion, long ExpectedMovementEpoch)
    : DungeonCommand(SessionId, LevelId, ExpectedLevelVersion, ExpectedMovementEpoch);
public sealed record UseShaft(Guid SessionId, Guid LevelId, long ExpectedLevelVersion, long ExpectedMovementEpoch)
    : DungeonCommand(SessionId, LevelId, ExpectedLevelVersion, ExpectedMovementEpoch);
public sealed record RestoreVolcanoBridge(Guid SessionId, Guid LevelId, long ExpectedLevelVersion, long ExpectedMovementEpoch,
    int SourceSlot, long ExpectedBackpackVersion, long ExpectedRulesVersion)
    : DungeonCommand(SessionId, LevelId, ExpectedLevelVersion, ExpectedMovementEpoch);
public sealed record ClaimDungeonReward(Guid SessionId, Guid LevelId, long ExpectedLevelVersion, long ExpectedMovementEpoch,
    int TargetSlot, long ExpectedBackpackVersion, long ExpectedProgressVersion)
    : DungeonCommand(SessionId, LevelId, ExpectedLevelVersion, ExpectedMovementEpoch);

public sealed record DungeonLevelGenerated(DungeonLevel Level) : ServerEvent;
public sealed record DungeonLevelEntered(long PlayerId, Guid LevelId, int Floor, long Epoch) : ServerEvent;
public sealed record DungeonLevelRetired(Guid LevelId, int Floor, string Reason) : ServerEvent;
public sealed record LadderRevealed(Guid LevelId, Position Position, long Version) : ServerEvent;
public sealed record ShaftUsed(long PlayerId, Guid From, Guid To, int HealthLost) : ServerEvent;
public sealed record MineProgressChanged(long PlayerId, MineProgress Before, MineProgress After) : ServerEvent;
public sealed record DungeonRewardClaimed(long PlayerId, Guid LevelId, int Floor, Guid GrantId) : ServerEvent;
public sealed record DungeonSwitchChanged(long PlayerId, Guid LevelId, int Index, int Mask, long Version) : ServerEvent;
public sealed record DungeonGateOpened(Guid LevelId, long Version) : ServerEvent;
public sealed record VolcanoBridgeChanged(long PlayerId, DungeonRules Rules, Guid CostId) : ServerEvent;
public sealed record DungeonDifficultyChanged(DungeonRules Before, DungeonRules After) : ServerEvent;
