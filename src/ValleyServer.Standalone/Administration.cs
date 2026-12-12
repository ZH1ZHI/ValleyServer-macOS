using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

[Flags]
public enum PlayerPermissions
{
    None = 0, Chat = 1, Emote = 2, Construction = 4, Containers = 8,
    All = Chat | Emote | Construction | Containers
}

public sealed record PlayerAccess([property: JsonRequired] long Version = 0,
    [property: JsonRequired] PlayerPermissions Permissions = PlayerPermissions.All, [property: JsonRequired] bool Banned = false)
{
    internal bool Allows(PlayerPermissions required) => !Banned && (Permissions & required) == required;
    internal bool Valid(WorldSnapshot w) => Version >= 0 && Version <= w.Revision && (Permissions & ~PlayerPermissions.All) == 0
        && (Version > 0 && w.SchemaVersion >= 56 || this == new PlayerAccess());
}

public enum ChatScope { Team, Location, Private }
public sealed record SetPlayerPermission(long PlayerId, PlayerPermissions Permissions, long ExpectedVersion);
public sealed record SetPlayerBan(long PlayerId, bool Banned, long ExpectedVersion);
public sealed record PublishAnnouncement(Guid OperationId, string Text);
public sealed record IssueNotification(Guid OperationId, long PlayerId, string Text);
public sealed record SendChat(Guid SessionId, long Sequence, ChatScope Scope, string Text, long? Recipient = null) : ServerCommand
{
    public string? Language { get; init; }
}
public sealed record SendEmote(Guid SessionId, long Sequence, long ExpectedMovementEpoch, string Cue) : AwakePlayerCommand(SessionId);

public sealed record PlayerPermissionChanged(long PlayerId, PlayerAccess Before, PlayerAccess After) : ServerEvent;
public sealed record PlayerBanChanged(long PlayerId, PlayerAccess Before, PlayerAccess After) : ServerEvent;
public sealed record ChatMessageAccepted(long PlayerId, long Sequence, ChatScope Scope, string Text,
    ImmutableArray<long> Recipients) : ServerEvent
{
    public string? Language { get; init; }
}
public sealed record PlayerEmoteTriggered(PresentationOrigin Origin, long PlayerId, long MovementEpoch, string Cue)
    : PresentationEvent(Origin);
public sealed record AnnouncementPublished(Guid OperationId, string Text) : ServerEvent;
public sealed record PlayerNotificationIssued(Guid OperationId, long PlayerId, string Text) : ServerEvent;
