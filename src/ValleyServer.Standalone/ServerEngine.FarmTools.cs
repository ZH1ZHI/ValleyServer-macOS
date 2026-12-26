using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// Missing version means till, an existing version means water or remove.
// Near actions use up to four coordinates per axis. An iridium sweep can cover 3 by 6.
public readonly record struct FarmToolEdit(Position Target, long? SoilVersion, bool Remove = false)
{
    public const int MaxTargets = 16;
    public const int MaxChargedTargets = 18;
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

    // A charged tool can skip already wet or occupied tiles. The entire
    // submitted group must fit ONE footprint facing away from the player.
    private static int RequiredSweep(OnlinePlayer actor, ImmutableArray<FarmToolEdit> edits)
    {
        if (actor.Facing is < 0 or > 3) return 0;
        (int dx, int dy) = actor.Facing switch { 0 => (0, -1), 1 => (1, 0), 2 => (0, 1), _ => (-1, 0) };
        var (x, y) = actor.StandingTile();
        double depth = 0, offset = 0;
        foreach (var edit in edits)
        {
            double tx = edit.Target.X - x, ty = edit.Target.Y - y;
            double forward = tx * dx + ty * dy;
            if (!edit.Target.IsFinite || forward < 1) return 0;
            depth = Math.Max(depth, forward);
            offset = Math.Max(offset, Math.Abs(tx * dy - ty * dx));
        }
        // The terrain delta carries changed tiles, not charge time. Use
        // the lowest grade which can account for all of them at once.
        if (offset == 0 && depth <= 5) return depth <= 3 ? 1 : 2;
        if (offset <= 1 && depth <= 6) return depth <= 3 ? 3 : 4;
        return 0;
    }

    private ImmutableArray<SoilTile> ApplyFarmTools(Guid sessionId, long epoch, ImmutableArray<FarmToolEdit> edits, int visibleSlots)
    {
        if (edits.IsDefaultOrEmpty || edits.Length > FarmToolEdit.MaxChargedTargets || visibleSlots <= 0 ||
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

        // Ordinary adjacent actions retain the original fallback for a toolbar
        // change in flight. Additional reach requires the matching selected tool.
        int sweep = 0;
        if (edits.Length > FarmToolEdit.MaxTargets || edits.Any(e => !CanReachPosition(actor, e.Target)))
        {
            sweep = RequiredSweep(actor, edits);
            if (first.Remove || bag.ActiveSlot != slot || sweep == 0 ||
                sweep > bag.Slots[slot]!.Instance!.UpgradeLevel) return [];
        }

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
        var extra = new List<(TargetedToolCommand Command, SoilTile Tile)>();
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
            if (!player.Access.Allows(Required(command))) return [];
            if (sweep > 0 && plans.Count > 0)
            {
                // Pay once per charged swing. Each additional soil edit still
                // needs independent bounds, occupancy, moisture and version checks.
                if (CheckTargetTile(actor, command.Target) is not (ErrorCode.None or ErrorCode.OutOfReach) ||
                    PlanSoil(command, actor, tool, out var tile, sweep: true) != ErrorCode.None || tile == null) return [];
                extra.Add((command, tile));
                continue;
            }
            if (PlanToolUse(command, actor, bag, tool, player, revision, out var plan, sweep) != ErrorCode.None ||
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
        foreach (var (command, tile) in extra)
            CommitSoil(actor.PlayerId, bag.Slots[slot]!.Instance!.Id, tile, command);
        return plans.Select(plan => plan.Soil!).Concat(extra.Select(e => e.Tile)).ToImmutableArray();
    }
}
