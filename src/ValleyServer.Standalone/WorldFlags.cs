using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum FlagScope { Personal = 1, Team = 2 }
public readonly record struct FlagTarget(FlagScope Scope, long? PlayerId = null)
{
    public static FlagTarget Team => new(FlagScope.Team);
    public static FlagTarget Personal(long playerId) => new(FlagScope.Personal, playerId);
}

// A cleared flag has no value, but keeps its version across saves and recreation.
public sealed record WorldFlagState([property: JsonRequired] string? Value, long Version, string Source)
{
    public bool IsSet => Value is not null;

    internal static bool ValidKey(string? key) => ItemFlowModel.ValidReference(key) && !key!.Any(char.IsWhiteSpace);

    internal static bool ValidMap(ImmutableDictionary<string, WorldFlagState>? flags, WorldSnapshot world)
    {
        if (world.SchemaVersion < 19) return flags is null || flags.IsEmpty;
        return flags is not null && flags.All(pair => ValidKey(pair.Key) && pair.Value is { } flag
            && flag.Version > 0 && flag.Version <= world.Revision && ItemFlowModel.ValidReference(flag.Source)
            && (flag.IsSet ? ItemFlowModel.ValidReference(flag.Value) : flag.Version >= 2));
    }
}

// Only host rules may write progress. These records do not implement ServerCommand.
public sealed record SetWorldFlag(FlagTarget Target, string Key, string Value, long ExpectedVersion, string Source);
public sealed record ClearWorldFlag(FlagTarget Target, string Key, long ExpectedVersion, string Source);
public enum FlagChange { Set, Changed, Cleared }
public sealed record WorldFlagChanged(FlagTarget Target, string Key, FlagChange Change,
    WorldFlagState? Before, WorldFlagState After) : ServerEvent;
