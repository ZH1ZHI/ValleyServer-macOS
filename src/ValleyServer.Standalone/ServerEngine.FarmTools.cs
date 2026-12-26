using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// Missing version means till, an existing version means water or remove.
// A player can reach at most four integer coordinates on either axis.
public readonly record struct FarmToolEdit(Position Target, long? SoilVersion, bool Remove = false)
{
    public const int MaxTargets = 16;
}

public sealed partial class ServerEngine
{
    private bool IsReusableFarmTool(ItemStack item) =>
        _options.ReusableFarmTools && item.DefinitionId is "tool" or "watering-can";

    private bool CanUseHoe(ItemStack? item) =>
        item is { DefinitionId: "tool", Instance: { } instance } && (instance.Durability > 0 || IsReusableFarmTool(item));

    // Resolve slot, versions and tool costs in one engine turn. The wire supplies no inventory data.
    public Task<SoilTile?> ApplyFarmToolAsync(Guid sessionId, long epoch, Position target, long? expectedSoilVersion, bool remove = false) =>
        InvokeAsync(() => ApplyFarmTool(sessionId, epoch, target, expectedSoilVersion, remove));

    private SoilTile? ApplyFarmTool(Guid sessionId, long epoch, Position target, long? expectedSoilVersion, bool remove) =>
        ApplyFarmTools(sessionId, epoch, [new(target, expectedSoilVersion, remove)], int.MaxValue).FirstOrDefault();

    public Task<ImmutableArray<SoilTile>> ApplyFarmToolsAsync(Guid sessionId, long epoch,
        ImmutableArray<FarmToolEdit> edits, int visibleSlots) =>
        InvokeAsync(() => ApplyFarmTools(sessionId, epoch, edits, visibleSlots));

    private ImmutableArray<SoilTile> ApplyFarmTools(Guid sessionId, long epoch, ImmutableArray<FarmToolEdit> edits, int visibleSlots)
    {
        if (edits.IsDefaultOrEmpty || edits.Length > FarmToolEdit.MaxTargets || visibleSlots <= 0 ||
            !TryPlayer(sessionId, out var actor) || actor.LocationId is not ("Farm" or "Greenhouse") || actor.MovementEpoch != epoch ||
            actor.Power != null || _phase != WorldPhase.Running) return [];
        var first = edits[0];
        if (first.Remove && first.SoilVersion == null) return [];
        var player = _players[actor.PlayerId];
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        bool water = first is { SoilVersion: not null, Remove: false };
        string toolId = water ? "watering-can" : "tool";
        int count = Math.Min(visibleSlots, bag.Slots.Length);
        bool Usable(int slot) => slot < count && bag.Slots[slot] is { Instance: { } instance } item &&
            item.DefinitionId == toolId && (instance.Durability > 0 || IsReusableFarmTool(item)) &&
            (!water || instance.Charge > 0);
        // A matching active tool remains authoritative even if that can is dry.
        int slot = bag.ActiveSlot is int selected && bag.Slots[selected]?.DefinitionId == toolId
            ? selected : Enumerable.Range(0, count).FirstOrDefault(Usable, -1);
        if (slot < 0 || !Usable(slot)) return [];

        var selection = new SelectActiveItem(sessionId, slot, bag.Version);
        long revision = _revision;
        if (bag.ActiveSlot != slot)
        {
            if (bag.Version == long.MaxValue || revision == long.MaxValue) return [];
            bag = bag with { ActiveSlot = slot, Version = bag.Version + 1 };
            revision++;
        }

        // Distinct keys and a single action keep all terrain reads independent.
        // Bag, stamina and statistics instead advance in the provisional state.
        var targets = new HashSet<Position>();
        var plans = new List<ToolUsePlan>(edits.Length);
        foreach (var edit in edits)
        {
            if (!targets.Add(edit.Target) || edit.Remove != first.Remove ||
                edit.SoilVersion.HasValue != first.SoilVersion.HasValue ||
                CheckSelectedTool(actor, bag, out var tool) != ErrorCode.None) return [];
            long vitals = player.Vitals!.Version;
            TargetedToolCommand command = edit.SoilVersion is not long version
                ? new TillSoil(sessionId, edit.Target, bag.Version, vitals, actor.PowerVersion, epoch)
                : edit.Remove ? new RemoveSoil(sessionId, edit.Target, bag.Version, vitals, actor.PowerVersion, epoch, version)
                : new WaterSoil(sessionId, edit.Target, bag.Version, vitals, actor.PowerVersion, epoch, version);
            if (!player.Access.Allows(Required(command)) ||
                PlanToolUse(command, actor, bag, tool, player, revision, out var plan) != ErrorCode.None ||
                plan?.Soil == null) return [];
            plans.Add(plan);
            bag = plan.Updated;
            player = player with { Vitals = plan.After, Activity = plan.Change.State };
            revision++;
        }

        // The selection passes through the same awake/session restrictions as any
        // tool command. There is no interleaving engine turn between plan and commit.
        if (Dispatch(selection).Kind == ResultKind.Rejected) return [];
        foreach (var plan in plans) CommitToolUse(actor, plan);
        return plans.Select(plan => plan.Soil!).ToImmutableArray();
    }
}
