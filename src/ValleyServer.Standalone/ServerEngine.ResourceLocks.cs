using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly Dictionary<ResourceKey, ResourceLock> _locks = [];
    private IEnumerable<ResourceLock> ChestLocks => _locks.Values.Where(l => l.Resource.Kind == ResourceKind.Chest);
    private ImmutableArray<ChestLease> ChestAccess() =>
        ChestLocks.Select(l => new ChestLease(l.Resource.Id, l.SessionId, l.LeaseId)).ToImmutableArray();

    private static bool ValidResource(ResourceKey key) => Enum.IsDefined(key.Kind)
        && !string.IsNullOrWhiteSpace(key.Id)
        && (key.Kind != ResourceKind.Rule || (key.Id.Length <= 128 && key.Id.Trim() == key.Id && !key.Id.Any(char.IsControl)));

    public Task<ResourceLockResult> AcquireResourceLockAsync(AcquireResourceLock request) => InvokeAsync(() =>
    {
        var result = AcquireLock(request.SessionId, request.Resource);
        return new ResourceLockResult(result, result.Kind == ResultKind.Rejected ? null : _locks[request.Resource]);
    });

    public Task<CommandResult> ReleaseResourceLockAsync(ReleaseResourceLock request) =>
        InvokeAsync(() => ReleaseLock(request.SessionId, request.Resource, request.LeaseId));

    private CommandResult AcquireLock(Guid sessionId, ResourceKey key)
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (!TryPlayer(sessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running || player.Sleep != SleepState.Awake || player.MountId.HasValue || player.Fishing != null || _players[player.PlayerId].Passout is not null) return Reject(ErrorCode.InvalidPhase);
        if (!ValidResource(key)) return Reject(ErrorCode.InvalidPayload);
        if (key.Kind == ResourceKind.Chest)
        {
            if (!_players[player.PlayerId].Access.Allows(PlayerPermissions.Containers)) return Reject(ErrorCode.AccessDenied);
            if (!_chests.TryGetValue(key.Id, out var chest)) return Reject(ErrorCode.InvalidContainer);
            if (!CanReach(player, chest)) return Reject(ErrorCode.OutOfReach);
        }
        if (key.Kind == ResourceKind.Object)
        {
            if (!_objects.TryGetValue(key.Id, out var obj)) return Reject(ErrorCode.InvalidObject);
            if (obj.LocationId != player.LocationId || !CanReachPosition(player, obj.Position)) return Reject(ErrorCode.OutOfReach);
        }
        if (key.Kind == ResourceKind.Building)
        {
            if (!Guid.TryParseExact(key.Id, "N", out var id) || key != BuildingLock(id) || !_buildings.TryGetValue(id, out var building))
                return Reject(ErrorCode.InvalidObject);
            if (!NearBuilding(player, building)) return Reject(ErrorCode.OutOfReach);
        }
        if (_locks.TryGetValue(key, out var existing))
        {
            if (existing.SessionId == sessionId) return NoChange();
            return Reject(key.Kind == ResourceKind.Chest ? ErrorCode.ContainerBusy : ErrorCode.ResourceBusy);
        }
        if (key.Kind == ResourceKind.Chest && InventoryLocked(_chests[key.Id].InventoryId)) return Reject(ErrorCode.ContainerBusy);
        if (key.Kind == ResourceKind.Chest && ChestLocks.Any(l => l.SessionId == sessionId))
            return Reject(ErrorCode.InvalidPhase, "Close the current chest first.");
        var session = _sessions[sessionId];
        int required = key.Kind == ResourceKind.Chest ? 2 : 1;
        if (session.Outbox.Count + required > _options.OutboundCapacity) return Reject(ErrorCode.CapacityExceeded);

        var lease = new ResourceLock(key, sessionId, player.PlayerId, Guid.NewGuid());
        _locks.Add(key, lease);
        var granted = Emit(new ResourceLockGranted(lease));
        // The existing chest baseline and chest events already carry the lease on the outbound stream.
        if (key.Kind == ResourceKind.Chest)
        {
            var chest = _chests[key.Id];
            Send(session, new ChestInventoryBaseline(chest, _inventories[chest.InventoryId], lease.LeaseId));
            Broadcast(Emit(new ChestOpened(player.PlayerId, chest.Id, sessionId, lease.LeaseId)));
        }
        else Broadcast(granted);
        return Applied();
    }

    private CommandResult ReleaseLock(Guid sessionId, ResourceKey key, Guid leaseId)
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (!TryPlayer(sessionId, out _)) return Reject(ErrorCode.InvalidSession);
        if (!ValidResource(key)) return Reject(ErrorCode.InvalidPayload);
        if (key.Kind == ResourceKind.Chest && !_chests.ContainsKey(key.Id)) return Reject(ErrorCode.InvalidContainer);
        if (key.Kind == ResourceKind.Object && !_objects.ContainsKey(key.Id)) return Reject(ErrorCode.InvalidObject);
        if (!_locks.TryGetValue(key, out var lease)) return NoChange();
        if (lease.SessionId != sessionId || lease.LeaseId != leaseId) return Reject(ErrorCode.AccessDenied);
        Unlock(lease, key.Kind == ResourceKind.Chest ? "closed" : "released");
        return Applied();
    }

    private void Unlock(ResourceLock lease, string reason)
    {
        _locks.Remove(lease.Resource);
        var released = Emit(new ResourceLockReleased(lease, reason));
        if (lease.Resource.Kind == ResourceKind.Chest)
            Broadcast(Emit(new ChestClosed(lease.PlayerId, lease.Resource.Id, lease.SessionId, lease.LeaseId, reason)));
        else Broadcast(released);
    }

    private void ReleaseLocks(OnlinePlayer player, string reason, bool onlyOutOfReach = false)
    {
        foreach (var lease in _locks.Values.Where(l => l.SessionId == player.SessionId).ToArray())
        {
            var key = lease.Resource;
            if (onlyOutOfReach)
            {
                if (key.Kind == ResourceKind.Rule) continue;
                if (key.Kind == ResourceKind.Building && NearBuilding(player, _buildings[Guid.Parse(key.Id)])) continue;
                if (key.Kind == ResourceKind.Chest && CanReach(player, _chests[key.Id])) continue;
                if (key.Kind == ResourceKind.Object && CanReachPosition(player, _objects[key.Id].Position)) continue;
            }
            Unlock(lease, reason);
        }
    }
}
