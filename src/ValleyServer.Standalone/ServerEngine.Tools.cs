namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private ErrorCode CheckTool(Guid sessionId, long bagVersion, long powerVersion, out OnlinePlayer player,
        out InventoryState bag, out ItemStack tool)
    {
        bag = null!;
        tool = null!;
        if (!TryPlayer(sessionId, out player)) return ErrorCode.InvalidSession;
        if (_phase != WorldPhase.Running) return ErrorCode.InvalidPhase;
        bag = _inventories[InventoryModel.BackpackId(player.PlayerId)];
        if (bag.Version != bagVersion) return ErrorCode.StaleInventory;
        if (player.PowerVersion != powerVersion) return ErrorCode.StaleEntity;
        if (bag.ActiveSlot is not int slot || bag.Slots[slot] is not { Instance: { } instance } held)
            return ErrorCode.InvalidTool;
        var definition = _itemDefinitions[held.DefinitionId];
        if ((definition.Id != "tool" && definition.WaterCapacity is null)
            || definition.Equipment.HasValue || definition.Food is not null) return ErrorCode.InvalidTool;
        if (instance.Durability == 0 && !IsReusableFarmTool(held)) return ErrorCode.ToolBroken;
        if (player.Power is { } power && (power.InstanceId != instance.Id || power.Slot != slot)) return ErrorCode.StaleEntity;
        tool = held;
        return ErrorCode.None;
    }

    private CommandResult BeginCharge(BeginToolCharge command)
    {
        var error = CheckTool(command.SessionId, command.ExpectedBackpackVersion, command.ExpectedPowerVersion,
            out var player, out var bag, out var tool);
        if (error != ErrorCode.None) return Reject(error);
        if (player.Power is not null) return NoChange();
        var instance = tool.Instance!;
        if (instance.Charge == 0) return Reject(ErrorCode.InsufficientToolCharge);
        SetPower(player, new(instance.Id, bag.ActiveSlot!.Value, Math.Min(3, instance.UpgradeLevel + 1), TimeSpan.Zero),
            ToolPowerReason.Started);
        return Applied();
    }

    private CommandResult CancelCharge(CancelToolCharge command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (player.PowerVersion != command.ExpectedPowerVersion) return Reject(ErrorCode.StaleEntity);
        if (player.Power is null) return NoChange();
        SetPower(player, null, ToolPowerReason.Cancelled);
        return Applied();
    }

    private OnlinePlayer SetPower(OnlinePlayer player, ToolPower? power, ToolPowerReason reason)
    {
        var updated = player with { Power = power, PowerVersion = player.PowerVersion + 1 };
        _online[player.PlayerId] = updated;
        Broadcast(Emit(new ToolPowerChanged(player.PlayerId, player.SessionId, updated.PowerVersion, player.Power, power, reason)));
        return updated;
    }

    private void InterruptCharge(long playerId, ToolPowerReason reason)
    {
        if (_online.TryGetValue(playerId, out var player) && player.Power is not null) SetPower(player, null, reason);
    }

    private bool AdvanceCharges(TimeSpan elapsed)
    {
        bool changed = false;
        foreach (var player in _online.Values.Where(p => p.Power is not null).OrderBy(p => p.PlayerId).ToArray())
        {
            var power = player.Power!;
            if (power.Level == power.MaxLevel) continue;
            var remaining = ToolPower.Interval * power.MaxLevel - power.Elapsed;
            var next = power with { Elapsed = power.Elapsed + (elapsed < remaining ? elapsed : remaining) };
            var current = player;
            for (int level = power.Level + 1; level <= next.Level; level++)
            {
                current = SetPower(current, power with { Elapsed = ToolPower.Interval * level }, ToolPowerReason.Increased);
                changed = true;
            }
            _online[player.PlayerId] = current with { Power = next };
        }
        return changed;
    }

    private CommandResult Refill(RefillTool command)
    {
        var error = CheckTool(command.SessionId, command.ExpectedBackpackVersion, command.ExpectedPowerVersion,
            out var online, out var bag, out var tool);
        if (error != ErrorCode.None) return Reject(error);
        if (online.MovementEpoch != command.ExpectedMovementEpoch) return Reject(ErrorCode.StaleUpdate);
        if (_itemDefinitions[tool.DefinitionId].WaterCapacity is not int capacity) return Reject(ErrorCode.InvalidTool);
        if (online.Power is not null) return Reject(ErrorCode.InvalidPhase);
        var targetError = CheckTargetTile(online, command.Source);
        if (targetError != ErrorCode.None) return Reject(targetError);
        if (_locations[online.LocationId].WaterSource != command.Source) return Reject(ErrorCode.InvalidWaterSource);
        if (tool.Instance!.Charge == capacity) return NoChange();
        if (bag.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);

        var filled = tool with { Instance = tool.Instance with { Charge = capacity } };
        var updated = bag.ReplaceSlot(bag.ActiveSlot!.Value, filled);
        _inventories[bag.Id] = updated;
        _revision++;
        PublishToolChange(online, bag, updated, command.Source, ToolChargeReason.Refilled);
        return Applied();
    }

    private void PublishToolChange(OnlinePlayer online, InventoryState bag, InventoryState updated,
        Position target, ToolChargeReason reason)
    {
        int slot = bag.ActiveSlot!.Value;
        var before = bag.Slots[slot]!;
        var after = updated.Slots[slot]!;
        var version = new InventoryVersion(bag.Id, bag.Version, updated.Version);
        Broadcast(Emit(new ItemAttributesChanged(new(bag.Id, slot, before, after), version)));
        if (before.Instance!.Charge is int previous && after.Instance!.Charge is int current && previous != current)
            Broadcast(Emit(new ToolChargeChanged(online.PlayerId, before.Instance.Id, previous, current,
                _itemDefinitions[before.DefinitionId].WaterCapacity!.Value, reason, online.LocationId, target, version)));
    }

    private CommandResult ResolveTool(TargetedToolCommand command)
    {
        var error = CheckTool(command.SessionId, command.ExpectedBackpackVersion, command.ExpectedPowerVersion,
            out var online, out var bag, out var tool);
        if (error != ErrorCode.None) return Reject(error);
        if (online.MovementEpoch != command.ExpectedMovementEpoch) return Reject(ErrorCode.StaleUpdate);
        var player = _players[online.PlayerId];
        var before = player.Vitals!;
        if (before.Version != command.ExpectedVitalsVersion) return Reject(ErrorCode.StaleEntity);
        var targetError = CheckTargetTile(online, command.Target);
        if (targetError != ErrorCode.None) return Reject(targetError);
        int level = online.Power?.Level ?? 0;
        TreeHit? hit = null;
        SoilTile? soil = null;
        ResourceNode? node = null;
        var actionError = command switch
        {
            ChopTree chop => PlanChop(chop, online, tool, level, out hit),
            CutGrass or BreakResourceNode or DigArtifactSpot => PlanResource(command, online, tool, out node),
            _ => PlanSoil(command, online, tool, out soil)
        };
        if (actionError != ErrorCode.None) return Reject(actionError);
        var instance = tool.Instance!;
        int waterCost = 1 + level;
        if (instance.Charge < waterCost) return Reject(ErrorCode.InsufficientToolCharge);
        decimal cost = 2 + level;
        if (before.Stamina < cost) return Reject(ErrorCode.InsufficientStamina);
        if (_revision == long.MaxValue || bag.Version == long.MaxValue || before.Version == long.MaxValue)
            return Reject(ErrorCode.InvalidPhase);

        string source = $"tool:{instance.Id:N}";
        var change = PlanStat(player, PlayerStat.ToolsUsed, 1, source);
        if (change is null) return Reject(ErrorCode.CapacityExceeded);
        int slot = bag.ActiveSlot!.Value;
        var worn = tool with { Instance = instance with
            { Durability = IsReusableFarmTool(tool) ? 100 : instance.Durability - 1, Charge = instance.Charge - waterCost } };
        var updated = bag.ReplaceSlot(slot, worn);
        var after = before with { Stamina = before.Stamina - cost, Version = before.Version + 1 };
        _inventories[bag.Id] = updated;
        _players[player.Id] = player with { Vitals = after, Activity = change.State };
        _revision++;
        InterruptCharge(player.Id, ToolPowerReason.Used);
        PublishToolChange(online, bag, updated, command.Target, ToolChargeReason.Used);
        PublishStamina(player.Id, before, after, -cost, source);
        Broadcast(Emit(new ToolUseResolved(player.Id, instance.Id, online.LocationId, command.Target, level, cost,
            worn.Instance.Durability)));
        if (node is not null) CommitResource(player.Id, instance.Id, node);
        if (hit is not null) CommitChop(player.Id, instance.Id, hit);
        if (soil is not null) CommitSoil(player.Id, instance.Id, soil, command);
        PublishActivity(change);
        PresentToolUse(online, command.Target, instance, level);
        return Applied();
    }
}
