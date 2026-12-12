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
        return TransferMany(player, source, target, [new(command.SourceSlot, command.TargetSlot, command.Quantity)]);
    }

    private CommandResult EditChest(ChestInventoryAction command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.ChestId) || !_chests.TryGetValue(command.ChestId, out var chest) ||
            !CanReach(actor, chest) || !ChestLocks.Any(l => l.Resource.Id == command.ChestId &&
                l.SessionId == command.SessionId && l.LeaseId == command.LeaseId)) return Reject(ErrorCode.AccessDenied);
        var inventory = _inventories[chest.InventoryId];
        if (inventory.Version != command.ExpectedInventoryVersion) return Reject(ErrorCode.StaleInventory);
        if (command is ReorderChest layout) return ReorderSlots(actor, inventory, layout.Moves);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (command is DepositChestStacks deposit)
        {
            if (bag.Version != deposit.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
            return TransferMany(actor, bag, inventory, deposit.Moves);
        }
        if (command is not WithdrawChestStacks take || take.Stacks.IsDefaultOrEmpty ||
            take.Stacks.Length > inventory.Slots.Length || take.VisibleBackpackSlots <= 0) return Reject(ErrorCode.InvalidPayload);
        if (bag.Version != take.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        var slots = new HashSet<int>();
        var moves = ImmutableArray.CreateBuilder<StackMove>();
        var draft = bag.Slots.ToBuilder();
        int visible = Math.Min(take.VisibleBackpackSlots, draft.Count);
        foreach (var request in take.Stacks)
        {
            if ((uint)request.Slot >= (uint)inventory.Slots.Length) return Reject(ErrorCode.InvalidSlot);
            if (!slots.Add(request.Slot) || request.Quantity <= 0) return Reject(ErrorCode.InvalidPayload);
            if (inventory.Slots[request.Slot] is not { } stack || request.Quantity > stack.Quantity)
                return Reject(ErrorCode.InsufficientItems);
            int remaining = request.Quantity;
            // Fill existing stacks before reserving empty spaces, including
            // space already used by an earlier withdrawal in this same edit.
            for (int pass = 0; pass < 2 && remaining > 0; pass++)
            for (int i = 0; i < visible && remaining > 0; i++)
            {
                var existing = draft[i];
                if (pass == 0 && (existing == null || existing.DefinitionId != stack.DefinitionId ||
                    existing.Quality != stack.Quality || existing.Instance != null) || pass == 1 && existing != null) continue;
                int count = existing?.Quantity ?? 0;
                int n = Math.Min(remaining, _itemDefinitions[stack.DefinitionId].MaxStack - count);
                if (n <= 0) continue;
                moves.Add(new(request.Slot, i, n));
                draft[i] = stack with { Quantity = count + n };
                remaining -= n;
            }
            if (remaining != 0) return Reject(ErrorCode.InventoryFull);
        }
        return TransferMany(actor, inventory, bag, moves.ToImmutable());
    }

    // The entire batch is prepared on immutable copies. The original versions
    // stay current on failure, including a failure at the last destination.
    private CommandResult TransferMany(OnlinePlayer player, InventoryState source, InventoryState target,
        ImmutableArray<StackMove> moves)
    {
        if (moves.IsDefaultOrEmpty || moves.Length > 2 * (source.Slots.Length + target.Slots.Length) ||
            source.Id == target.Id && moves.Length != 1) return Reject(ErrorCode.InvalidPayload);
        var initialSource = source;
        var initialTarget = target;
        var events = new List<ItemsTransferred>(moves.Length);
        foreach (var move in moves)
        {
            if (move.Quantity <= 0) return Reject(ErrorCode.InvalidPayload);
            if (move.From < 0 || move.From >= source.Slots.Length
                || move.To < 0 || move.To >= target.Slots.Length) return Reject(ErrorCode.InvalidSlot);
            var stack = source.Slots[move.From];
            var destination = target.Slots[move.To];
            if (stack is null || move.Quantity > stack.Quantity) return Reject(ErrorCode.InsufficientItems);
            if (source.Id == target.Id && move.From == move.To) return NoChange();
            if (destination is not null && (destination.DefinitionId != stack.DefinitionId || destination.Quality != stack.Quality))
                return Reject(ErrorCode.IncompatibleStack);
            int existingCount = destination?.Quantity ?? 0;
            if (move.Quantity > _itemDefinitions[stack.DefinitionId].MaxStack - existingCount) return Reject(ErrorCode.InventoryFull);
            if (source.Version == long.MaxValue || target.Version == long.MaxValue || _revision == long.MaxValue)
                return Reject(ErrorCode.InvalidPhase, "Version range exhausted.");
            ItemStack? remainder = move.Quantity == stack.Quantity ? null : stack with { Quantity = stack.Quantity - move.Quantity };
            var received = stack with { Quantity = existingCount + move.Quantity };
            InventoryState updatedSource, updatedTarget;
            ImmutableArray<InventoryVersion> versions;
            if (source.Id == target.Id)
            {
                updatedSource = source with { Version = source.Version + 1,
                    ActiveSlot = source.ActiveSlot == move.From && remainder is null ? move.To : source.ActiveSlot,
                    Slots = source.Slots.SetItem(move.From, remainder).SetItem(move.To, received) };
                updatedTarget = updatedSource;
                versions = [new(source.Id, source.Version, updatedSource.Version)];
            }
            else
            {
                updatedSource = source.ReplaceSlot(move.From, remainder);
                updatedTarget = target with { Version = target.Version + 1, Slots = target.Slots.SetItem(move.To, received) };
                versions = [new(source.Id, source.Version, updatedSource.Version), new(target.Id, target.Version, updatedTarget.Version)];
            }
            events.Add(new(player.PlayerId, stack.DefinitionId, stack.Quality, move.Quantity,
                [new(source.Id, move.From, stack, remainder), new(target.Id, move.To, destination, received)], versions));
            source = updatedSource;
            target = updatedTarget;
        }
        _inventories[source.Id] = source;
        _inventories[target.Id] = target;
        _revision++;
        foreach (var transfer in events) Broadcast(Emit(transfer));
        PublishSelection(player.PlayerId, initialSource, source);
        PublishFridge(initialSource, source, "transfer");
        if (target.Id != source.Id) PublishFridge(initialTarget, target, "transfer");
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
