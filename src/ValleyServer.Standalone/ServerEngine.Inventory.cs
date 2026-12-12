using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly Dictionary<string, ItemDefinition> _itemDefinitions;
    private readonly Dictionary<string, InventoryState> _inventories;
    private readonly Dictionary<string, ChestState> _chests;

    private bool CanReach(OnlinePlayer player, ChestState chest) => player.LocationId == chest.LocationId
        && CanReachPosition(player, chest.Position);

    private CommandResult OpenContainer(OpenChest command) =>
        AcquireLock(command.SessionId, new(ResourceKind.Chest, command.ChestId));

    private CommandResult CloseContainer(CloseChest command) =>
        ReleaseLock(command.SessionId, new(ResourceKind.Chest, command.ChestId), command.LeaseId);

    private bool CanAccessInventory(OnlinePlayer player, string inventoryId, Guid? leaseId) =>
        inventoryId == InventoryModel.BackpackId(player.PlayerId)
        || ChestLocks.Any(l => l.SessionId == player.SessionId && l.LeaseId == leaseId
            && _chests[l.Resource.Id].InventoryId == inventoryId && CanReach(player, _chests[l.Resource.Id]));

    private CommandResult Transfer(TransferItems command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (command.Quantity <= 0 || string.IsNullOrWhiteSpace(command.SourceInventoryId)
            || string.IsNullOrWhiteSpace(command.TargetInventoryId)) return Reject(ErrorCode.InvalidPayload);
        if (!CanAccessInventory(player, command.SourceInventoryId, command.ChestLeaseId)
            || !CanAccessInventory(player, command.TargetInventoryId, command.ChestLeaseId)) return Reject(ErrorCode.AccessDenied);
        var source = _inventories[command.SourceInventoryId];
        var target = _inventories[command.TargetInventoryId];
        if (source.Version != command.ExpectedSourceVersion || target.Version != command.ExpectedTargetVersion)
            return Reject(ErrorCode.StaleInventory);
        if (command.SourceSlot < 0 || command.SourceSlot >= source.Slots.Length
            || command.TargetSlot < 0 || command.TargetSlot >= target.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        var stack = source.Slots[command.SourceSlot];
        var destination = target.Slots[command.TargetSlot];
        if (stack is null || command.Quantity > stack.Quantity) return Reject(ErrorCode.InsufficientItems);
        if (source.Id == target.Id && command.SourceSlot == command.TargetSlot) return NoChange();
        if (destination is not null && (destination.DefinitionId != stack.DefinitionId || destination.Quality != stack.Quality))
            return Reject(ErrorCode.IncompatibleStack);
        int existingCount = destination?.Quantity ?? 0;
        if (command.Quantity > _itemDefinitions[stack.DefinitionId].MaxStack - existingCount) return Reject(ErrorCode.InventoryFull);
        if (source.Version == long.MaxValue || target.Version == long.MaxValue || _revision == long.MaxValue)
            return Reject(ErrorCode.InvalidPhase, "Version range exhausted.");
        ItemStack? remainder = command.Quantity == stack.Quantity ? null : stack with { Quantity = stack.Quantity - command.Quantity };
        var received = stack with { Quantity = existingCount + command.Quantity };
        InventoryState updatedSource, updatedTarget;
        ImmutableArray<InventoryVersion> versions;
        if (source.Id == target.Id)
        {
            updatedSource = source with { Version = source.Version + 1,
                ActiveSlot = source.ActiveSlot == command.SourceSlot && remainder is null ? command.TargetSlot : source.ActiveSlot,
                Slots = source.Slots.SetItem(command.SourceSlot, remainder).SetItem(command.TargetSlot, received) };
            updatedTarget = updatedSource;
            versions = [new(source.Id, source.Version, updatedSource.Version)];
        }
        else
        {
            updatedSource = source.ReplaceSlot(command.SourceSlot, remainder);
            updatedTarget = target with { Version = target.Version + 1, Slots = target.Slots.SetItem(command.TargetSlot, received) };
            versions = [new(source.Id, source.Version, updatedSource.Version), new(target.Id, target.Version, updatedTarget.Version)];
        }
        // All validation and immutable replacements complete before either inventory is committed.
        _inventories[source.Id] = updatedSource;
        _inventories[target.Id] = updatedTarget;
        _revision++;
        Broadcast(Emit(new ItemsTransferred(player.PlayerId, stack.DefinitionId, stack.Quality, command.Quantity,
            [new(source.Id, command.SourceSlot, stack, remainder), new(target.Id, command.TargetSlot, destination, received)], versions)));
        PublishSelection(player.PlayerId, source, updatedSource);
        PublishFridge(source, updatedSource, "transfer");
        if (target.Id != source.Id) PublishFridge(target, updatedTarget, "transfer");
        return Applied();
    }

    private WorldEntities CaptureEntities() => new(_itemDefinitions.Values.OrderBy(d => d.Id, StringComparer.Ordinal).ToImmutableArray(),
        _inventories.Values.OrderBy(i => i.Id, StringComparer.Ordinal).ToImmutableArray(),
        _chests.Values.OrderBy(c => c.Id, StringComparer.Ordinal).ToImmutableArray(),
        _drops.Values.OrderBy(d => d.Id, StringComparer.Ordinal).ToImmutableArray(),
        _objects.Values.OrderBy(o => o.Id, StringComparer.Ordinal).ToImmutableArray()) {
            Npcs = _npcs.Values.OrderBy(n => n.Id).ToImmutableArray(),
            Animals = _animals.Values.OrderBy(a => a.Id).ToImmutableArray(),
            Buildings = _buildings.Values.OrderBy(b => b.Id).ToImmutableArray(),
            Resources = CaptureResources(), Trees = CaptureTrees(), Soil = CaptureSoil(),
            LastSoilRemovalRevision = _lastSoilRemovalRevision
        };
}
