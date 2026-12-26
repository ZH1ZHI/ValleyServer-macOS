using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommandResult UseMachine(MachineCommand command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        if (string.IsNullOrWhiteSpace(command.ObjectId) || !_objects.TryGetValue(command.ObjectId, out var obj)
            || obj.Machine is not { } machine) return Reject(ErrorCode.InvalidObject);
        if (obj.Version != command.ExpectedObjectVersion) return Reject(ErrorCode.StaleEntity);
        if (actor.LocationId != obj.LocationId || !CanReachPosition(actor, obj.Position)) return Reject(ErrorCode.OutOfReach);
        if (_locks.TryGetValue(new(ResourceKind.Object, obj.Id), out var lease) && lease.SessionId != actor.SessionId)
            return Reject(ErrorCode.ResourceBusy);
        if (command is SetMachineEnabled power)
        {
            if (machine.Enabled == power.Enabled) return NoChange();
            if (machine.Batch != null) return Reject(ErrorCode.ResourceBusy);
            var toggled = obj with { Machine = machine with { Enabled = power.Enabled }, Version = obj.Version + 1 };
            _objects[obj.Id] = toggled;
            _revision++;
            Broadcast(Emit(new MachineStateChanged(actor.PlayerId, new(obj, toggled))));
            return Applied();
        }
        if (!machine.Enabled) return Reject(ErrorCode.InvalidPhase);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        var id = Guid.NewGuid();
        if (command is InsertMachineInput insert)
        {
            if (machine.Batch != null) return Reject(ErrorCode.ResourceBusy);
            if (bag.Version != insert.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
            if (insert.SourceSlot < 0 || insert.SourceSlot >= Math.Min(insert.VisibleSlots, bag.Slots.Length)) return Reject(ErrorCode.InvalidSlot);
            if (bag.Slots[insert.SourceSlot] is not { } stack) return Reject(ErrorCode.InsufficientItems);
            var kind = _itemDefinitions[obj.ReturnItem.DefinitionId].Machine!.Value;
            var recipe = MachineRecipe.Find(kind, stack.DefinitionId, _itemDefinitions);
            if (recipe == null) return Reject(ErrorCode.InvalidRecipe);
            var input = stack with { Quantity = recipe.InputCount };
            var batch = new ProcessingBatch(id, actor.PlayerId, recipe.Id, input, recipe.Result(input, id),
                _calendar.Step, recipe.Finish(_calendar.Step), 0);
            // Validate input and fuel against the same immutable backpack. The
            // fuel receipt is bound to one run, even after its output is collected.
            var materials = new List<ItemFlowPlan>();
            if (recipe.NeedsFuel)
            {
                var error = PlanMaterials(actor.PlayerId, bag.Version, insert.VisibleSlots, $"fuel:{id:N}",
                    [new("cc-382", 1)], out materials);
                if (error != ErrorCode.None) return Reject(error);
                bag = materials.Single().After;
            }
            var consumed = PlanItemFlow(ItemFlowKind.Consume, id, bag.Id, insert.SourceSlot, input, bag.Version,
                $"machine:{obj.Id}", bag, _revision + materials.Count, out var plan);
            if (plan == null) return consumed;
            if (recipe.Rule != null)
                plan = plan with { Flow = plan.Flow with { Processing = new(recipe.Id, materials.SingleOrDefault()?.Flow.OperationId) } };
            foreach (var fuel in materials) CommitItemFlow(fuel);
            CommitItemFlow(plan);
            var running = obj with { Machine = machine with { Batch = batch }, Version = obj.Version + 1 };
            _objects[obj.Id] = running;
            Broadcast(Emit(new MachineInputAccepted(actor.PlayerId, obj.Id, id, input)));
            Broadcast(Emit(new MachineProcessingStarted(new(obj, running))));
            return consumed;
        }

        if (machine.Batch is not { } current) return Reject(ErrorCode.StaleEntity);
        int slot;
        long expected;
        switch (command)
        {
            case CancelProcessing cancel:
                if (current.Id != cancel.BatchId) return Reject(ErrorCode.StaleEntity);
                if (current.PlayerId != actor.PlayerId) return Reject(ErrorCode.AccessDenied);
                if (current.Ready || MachineRecipe.ById[current.RecipeId].Rule != null) return Reject(ErrorCode.InvalidPhase);
                slot = cancel.TargetSlot;
                expected = cancel.ExpectedBackpackVersion;
                break;
            case CollectMachineOutput collect:
                if (current.Id != collect.BatchId) return Reject(ErrorCode.StaleEntity);
                if (!current.Ready) return Reject(ErrorCode.InvalidPhase);
                slot = collect.TargetSlot;
                expected = collect.ExpectedBackpackVersion;
                break;
            default: return Reject(ErrorCode.InvalidPayload);
        }
        string source = current.Ready ? $"output:{current.Id:N}" : $"refund:{current.Id:N}";
        var granted = ApplyItemFlow(ItemFlowKind.Grant, id, bag.Id, slot,
            current.Ready ? current.Output : current.Input, expected, source, current.Id);
        if (granted.Kind != ResultKind.Applied) return granted;
        var idle = obj with { Machine = machine with { Batch = null }, Version = obj.Version + 1 };
        _objects[obj.Id] = idle;
        Broadcast(Emit(current.Ready ? new MachineOutputCollected(actor.PlayerId, new(obj, idle), id)
            : new MachineProcessingCancelled(actor.PlayerId, new(obj, idle), id)));
        return granted;
    }

    // Each clock step (or host jump to 26:00) owns one revision, including all due batches.
    private void AdvanceMachines()
    {
        var changes = ImmutableArray.CreateBuilder<MachineChange>();
        var ready = ImmutableArray.CreateBuilder<WorldObjectState>();
        foreach (var obj in _objects.Values.Where(o => o.Machine?.Batch is { Ready: false }).OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            var batch = obj.Machine!.Batch!;
            int steps = (int)(Math.Min(_calendar.Step, batch.FinishStep) - batch.StartedStep);
            if (steps == batch.CompletedSteps) continue;
            var advanced = batch with { CompletedSteps = steps };
            var next = obj with { Version = obj.Version + 1, Machine = obj.Machine with { Batch = advanced } };
            changes.Add(new(obj, next));
            if (advanced.Ready) ready.Add(next);
        }
        if (changes.Count == 0) return;
        foreach (var change in changes) _objects[change.After.Id] = change.After;
        Broadcast(Emit(new MachineProgressChanged(changes.ToImmutable())));
        if (ready.Count > 0) Broadcast(Emit(new MachineOutputReady(ready.ToImmutable())));
    }
}
