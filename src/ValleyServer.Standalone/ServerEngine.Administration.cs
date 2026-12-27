using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private static PlayerPermissions Required(AwakePlayerCommand command) => command switch
    {
        SendEmote => PlayerPermissions.Emote,
        SendSupplyParcel => PlayerPermissions.Chat | PlayerPermissions.Containers,
        OpenChest or CookMeal or ChestInventoryAction => PlayerPermissions.Containers,
        PlaceChest or HitChest or MoveChest or RemoveChest or ChangeChestAppearance => PlayerPermissions.Containers | PlayerPermissions.Construction,
        PlaceObject or RemoveObject or SetSignDisplay or StartBuildingConstruction or BuildingCommand or
            FixtureCommand or RenovateHouse or ChangeDecoration
            => PlayerPermissions.Construction,
        _ => PlayerPermissions.None
    };

    public Task<CommandResult> SetPlayerPermissionAsync(SetPlayerPermission c) =>
        InvokeAsync(() => SetAccess(c.PlayerId, c.ExpectedVersion, c.Permissions, null));
    public Task<CommandResult> SetPlayerBanAsync(SetPlayerBan c) =>
        InvokeAsync(() => SetAccess(c.PlayerId, c.ExpectedVersion, null, c.Banned));

    private CommandResult SetAccess(long id, long version, PlayerPermissions? permissions, bool? banned)
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_players.TryGetValue(id, out var owner)) return Reject(ErrorCode.RoleUnavailable);
        var before = owner.Access;
        if (version != before.Version) return Reject(ErrorCode.StaleEntity);
        if (permissions.HasValue && (permissions.Value & ~PlayerPermissions.All) != 0) return Reject(ErrorCode.InvalidPayload);
        var next = before with { Permissions = permissions ?? before.Permissions, Banned = banned ?? before.Banned };
        if (next == before) return NoChange();
        next = next with { Version = version + 1 };
        _players[id] = owner with { Access = next };
        if (next.Banned && _online.TryGetValue(id, out var evicted)) Leave(evicted.SessionId, "banned");
        else
        {
            _revision++;
            if (_online.TryGetValue(id, out var actor) && !next.Allows(PlayerPermissions.Containers))
                foreach (var l in ChestLocks.Where(l => l.PlayerId == actor.PlayerId).ToArray())
                    Unlock(l, "permission revoked");
        }
        if (next.Banned && _claims.TryGetValue(id, out var pending)) Leave(pending, "banned");
        Personal(id, banned.HasValue ? new PlayerBanChanged(id, before, next) : new PlayerPermissionChanged(id, before, next));
        // A change in read access replaces the previous set of visible shared inventories.
        if (before.Allows(PlayerPermissions.Containers) != next.Allows(PlayerPermissions.Containers)
            && _online.TryGetValue(id, out var online))
        {
            var session = _sessions[online.SessionId];
            if (session.Outbox.Count < _options.OutboundCapacity)
                SendBaseline(session, id, resync: true);
            else _overflowed.Add(session.Id);
        }
        return Applied();
    }

    private CommandResult Chat(SendChat c)
    {
        if (!TryPlayer(c.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (!_players[actor.PlayerId].Access.Allows(PlayerPermissions.Chat)) return Reject(ErrorCode.AccessDenied);
        var session = _sessions[c.SessionId];
        if (c.Sequence <= session.LastChat) return Reject(ErrorCode.StaleUpdate);
        if (c.Language is { } language && (language.Length != 2 || !language.All(char.IsAsciiLetterLower)) ||
            !Enum.IsDefined(c.Scope) || !ItemFlowModel.ValidReference(c.Text) || (c.Scope == ChatScope.Private) != c.Recipient.HasValue)
            return Reject(ErrorCode.InvalidPayload);
        if (c.Recipient is long target && !_online.ContainsKey(target)) return Reject(ErrorCode.RoleUnavailable);
        ImmutableArray<long> recipients = c.Scope switch
        {
            ChatScope.Team => _online.Keys.Order().ToImmutableArray(),
            ChatScope.Location => _members[actor.LocationId].Order().ToImmutableArray(),
            _ => new[] { actor.PlayerId, c.Recipient!.Value }.Distinct().Order().ToImmutableArray()
        };
        session.LastChat = c.Sequence;
        var message = new EventUpdate(Emit(new ChatMessageAccepted(actor.PlayerId, c.Sequence, c.Scope, c.Text, recipients) { Language = c.Language }));
        foreach (var id in recipients) Send(_sessions[_online[id].SessionId], message);
        return Applied();
    }

    private CommandResult Emote(SendEmote c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (!ValidCue(c.Cue)) return Reject(ErrorCode.InvalidPayload);
        var session = _sessions[c.SessionId];
        if (c.Sequence <= session.LastEmote) return Reject(ErrorCode.StaleUpdate);
        session.LastEmote = c.Sequence;
        PublishPresentation(new PlayerEmoteTriggered(new(actor.LocationId, actor.Position, _locations[actor.LocationId].InstanceId),
            actor.PlayerId, actor.MovementEpoch, c.Cue));
        return Applied();
    }

    private readonly Dictionary<Guid, ServerEvent> _notices = [];
    private readonly Queue<Guid> _noticeOrder = [];
    public Task<CommandResult> PublishAnnouncementAsync(PublishAnnouncement c) =>
        InvokeAsync(() => Notify(c.OperationId, null, c.Text));
    public Task<CommandResult> IssueNotificationAsync(IssueNotification c) =>
        InvokeAsync(() => Notify(c.OperationId, c.PlayerId, c.Text));

    private CommandResult Notify(Guid id, long? target, string text)
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (id == Guid.Empty || !ItemFlowModel.ValidReference(text)) return Reject(ErrorCode.InvalidPayload);
        ServerEvent fact = target.HasValue ? new PlayerNotificationIssued(id, target.Value, text) : new AnnouncementPublished(id, text);
        if (_notices.TryGetValue(id, out var old)) return old == fact ? NoChange() : Reject(ErrorCode.InvalidPayload);
        if (target.HasValue && !_online.ContainsKey(target.Value)) return Reject(ErrorCode.RoleUnavailable);
        if (_notices.Count == _options.PresentationHistoryCapacity) _notices.Remove(_noticeOrder.Dequeue());
        _noticeOrder.Enqueue(id);
        _notices.Add(id, fact);
        if (target.HasValue) Personal(target.Value, fact);
        else Broadcast(Emit(fact));
        return Applied();
    }
}
