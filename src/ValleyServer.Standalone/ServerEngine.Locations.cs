using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly HashSet<string> _manualLocations = new(StringComparer.Ordinal);

    private bool IsActive(string id) =>
        _locations[id].AlwaysActive || _manualLocations.Contains(id) || _members[id].Count != 0;

    private ImmutableArray<string> ActiveLocations() =>
        _locations.Keys.Where(IsActive).Order(StringComparer.Ordinal).ToImmutableArray();

    private void PublishActivityChange(string id, bool wasActive, string reason, Guid? except = null)
    {
        bool active = IsActive(id);
        if (active == wasActive) return;
        ServerEvent change = active ? new LocationActivated(_locations[id], reason)
            : new LocationDeactivated(_locations[id], reason);
        Broadcast(Emit(change), except);
    }

    public Task<CommandResult> CreateLocationAsync(CreateLocation command) => InvokeAsync(() =>
    {
        if (_phase != WorldPhase.Running) return Reject(_phase == WorldPhase.Stopping ? ErrorCode.ServerStopping : ErrorCode.InvalidPhase);
        string id = command.LocationId;
        if (!LocationDefinition.ValidDynamicId(id) || command.Width < 1 || command.Height < 1
            || (command.Region is { } region && !Enum.IsDefined(region)))
            return Reject(ErrorCode.InvalidPayload);
        if (_buildings.Keys.Any(key => BuildingState.RoomKey(key) == id)) return Reject(ErrorCode.LocationBusy);
        if (_locations.ContainsKey(id)) return Reject(ErrorCode.LocationBusy);
        if (_revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var location = new LocationDefinition(id, command.Width, command.Height, false, Guid.NewGuid(), Region: command.Region);
        _locations.Add(id, location);
        _members.Add(id, []);
        _revision++;
        Broadcast(Emit(new LocationCreated(location)));
        return Applied();
    });

    private ErrorCode CheckLocation(string id, Guid? instanceId)
    {
        if (_phase == WorldPhase.Stopping) return ErrorCode.ServerStopping;
        if (_phase != WorldPhase.Running) return ErrorCode.InvalidPhase;
        if (string.IsNullOrWhiteSpace(id) || !_locations.TryGetValue(id, out var location)) return ErrorCode.InvalidLocation;
        if (IsLevel(id)) return ErrorCode.LocationBusy;
        return location.InstanceId == instanceId ? ErrorCode.None : ErrorCode.StaleEntity;
    }

    public Task<CommandResult> ActivateLocationAsync(ActivateLocation command) =>
        InvokeAsync(() => SetLocationActivity(command.LocationId, command.InstanceId, true));

    public Task<CommandResult> DeactivateLocationAsync(DeactivateLocation command) =>
        InvokeAsync(() => SetLocationActivity(command.LocationId, command.InstanceId, false));

    private CommandResult SetLocationActivity(string id, Guid? instanceId, bool active)
    {
        var error = CheckLocation(id, instanceId);
        if (error != ErrorCode.None) return Reject(error);
        bool wasActive = IsActive(id);
        if (active == wasActive) return NoChange();
        if (!active && (_locations[id].AlwaysActive || _members[id].Count != 0)) return Reject(ErrorCode.LocationBusy);
        if (active) _manualLocations.Add(id);
        else _manualLocations.Remove(id);
        PublishActivityChange(id, wasActive, "host");
        return Applied();
    }

    public Task<CommandResult> RetireLocationAsync(RetireLocation command) => InvokeAsync(() =>
    {
        string id = command.LocationId;
        var error = CheckLocation(id, command.InstanceId);
        if (error != ErrorCode.None) return Reject(error);
        var location = _locations[id];
        if (location.BuildingId.HasValue || LocationInUse(id)) return Reject(ErrorCode.LocationBusy);
        if (_revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        _revision++;
        RemoveLocation(location);
        return Applied();
    });

    private bool LocationInUse(string id)
    {
        // For online players the current position supersedes their last saved resume point.
        return IsActive(id) || id == _community.IslandId || (id == "Town" && (_levels.Count > 0 || _community.Island != null || !_festivals.IsEmpty)) || _players.Values.Any(p => p.HomeLocationId == id
                || (!_online.ContainsKey(p.Id) && p.ResumeLocationId == id))
            || _npcs.Values.Any(n => n.Uses(id))
            || _chests.Values.Any(c => c.LocationId == id)
            || _resources.Values.Any(n => n.LocationId == id)
            || _trees.Values.Any(t => t.LocationId == id)
            || _soil.Values.Any(t => t.LocationId == id)
            || _objects.Values.Any(o => o.LocationId == id)
            || _drops.Values.Any(d => d.LocationId == id);
    }

    private void RemoveLocation(LocationDefinition location)
    {
        _locations.Remove(location.Id);
        _members.Remove(location.Id);
        Broadcast(Emit(new LocationRemoved(location)));
    }
}
