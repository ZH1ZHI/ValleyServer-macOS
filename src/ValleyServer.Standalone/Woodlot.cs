using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record Woodlot(string Key, string TreeId, int Number, string Name, int Price, string Product, int Days)
{
    public string SeedId => "wild-" + Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public const int Mature = 5;
    public static readonly ImmutableArray<Woodlot> Species =
    [
        new("oak", "1", 309, "Acorn", 20, "cc-725", 7),
        new("maple", "2", 310, "Maple Seed", 5, "cc-724", 9),
        new("pine", "3", 311, "Pine Cone", 5, "cc-726", 5)
    ];

    public static readonly ImmutableDictionary<string, Woodlot> Seeds = Species.ToImmutableDictionary(x => x.SeedId);
    internal static IEnumerable<ItemDefinition> Definitions => Species.Select(x =>
        new ItemDefinition(x.SeedId, x.Name, 999, Tree: TreeKind.Wild)).Append(new("tapper", "Tapper", 99));

    // One roll per morning, stable across a save/reload and independent of
    // iteration order. The client has no distinct stage between 3 and 5.
    internal static TreeState Grow(TreeState tree, Calendar morning)
    {
        if (tree.IsMature || morning.Season == 3) return tree;
        int seed = unchecked((int)morning.DayId * 7919 + tree.Id.GetHashCode());
        if (new Random(seed).Next(5) != 0) return tree;
        return tree with { Stage = tree.Stage == 3 ? Mature : tree.Stage + 1 };
    }
}

public enum TapAction { Attach, Collect, Remove }

public sealed record UseTapper(Guid SessionId, Position Target, TapAction Action, long TreeVersion,
    long BagVersion, long MovementEpoch, int VisibleSlots) : AwakePlayerCommand(SessionId);

public sealed record TapperChanged(TreeChange Tree) : ServerEvent;

public sealed record TapperState(Guid Id, long Installed, long Started, Guid? LastHarvest)
{
    public int Remaining(string seed, long day) =>
        (int)Math.Max(0, Woodlot.Seeds[seed].Days - (day - Started));

    internal static string Put(Guid tree, long day) => FormattableString.Invariant($"tap:{tree:N}:{day}");
    internal static string Take(Guid id, long day) => FormattableString.Invariant($"resin:{id:N}:{day}");

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        var expected = new Dictionary<Guid, (TreeState Tree, ItemFlowKind Kind, string Item, string Rule)>();
        foreach (var tree in world.Entities!.Trees)
        {
            if (tree.Tap is not { } tap) continue;
            if (tree.Kind != TreeKind.Wild || !tree.IsMature || tap.Id == Guid.Empty ||
                tap.Installed < tree.PlantedDayId + 4 || tap.Started < tap.Installed || tap.Started > world.Calendar.DayId ||
                !definitions.TryGetValue("tapper", out var item) || !InventoryModel.SupportsResource(item, 1) ||
                !expected.TryAdd(tap.Id, (tree, ItemFlowKind.Consume, "tapper", Put(tree.Id, tap.Installed))))
                throw new InvalidDataException("Invalid tree attachment.");
            var species = Woodlot.Seeds[tree.SeedId];
            if (tap.LastHarvest is Guid grant
                ? tap.Started - tap.Installed < species.Days ||
                    !expected.TryAdd(grant, (tree, ItemFlowKind.Grant, species.Product, Take(tap.Id, tap.Started)))
                : tap.Started != tap.Installed)
                throw new InvalidDataException("Invalid tapper cycle.");
        }
        if (expected.Count == 0) return;
        foreach (var flow in world.ItemFlows!)
        {
            if (!expected.Remove(flow.OperationId, out var target)) continue;
            if (flow.Kind != target.Kind || flow.Item != new ItemStack(target.Item, 1) ||
                flow.RuleReference != target.Rule || flow.WorldRevision > target.Tree.Version)
                throw new InvalidDataException("Tapper transaction mismatch.");
        }
        if (expected.Count != 0) throw new InvalidDataException("Missing tapper transaction.");
    }
}

public sealed partial class ServerEngine
{
    private CommandResult Tap(UseTapper request)
    {
        if (!TryPlayer(request.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running || actor.Power != null) return Reject(ErrorCode.InvalidPhase);
        if (request.MovementEpoch != actor.MovementEpoch) return Reject(ErrorCode.StaleUpdate);
        if (!Enum.IsDefined(request.Action) || request.VisibleSlots < 1) return Reject(ErrorCode.InvalidPayload);
        var error = CheckTargetTile(actor, request.Target);
        if (error != ErrorCode.None) return Reject(error);
        var key = (actor.LocationId, request.Target);
        if (!_trees.TryGetValue(key, out var tree) || tree.Kind != TreeKind.Wild) return Reject(ErrorCode.InvalidTree);
        if (tree.Version != request.TreeVersion) return Reject(ErrorCode.StaleEntity);
        if (!tree.IsMature) return Reject(ErrorCode.TreeNotMature);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != request.BagVersion) return Reject(ErrorCode.StaleInventory);
        var operation = Guid.NewGuid();
        long day = _calendar.DayId;
        var tool = new ItemStack("tapper", 1);
        CommandResult result;
        TapperState? next;
        if (request.Action == TapAction.Attach)
        {
            if (tree.Tap != null) return Reject(ErrorCode.PositionBlocked);
            int slot = bag.Slots.Take(request.VisibleSlots).ToList().FindIndex(s =>
                s?.DefinitionId == "tapper" && s.Quality == ItemQuality.Normal);
            if (slot < 0) return Reject(ErrorCode.InsufficientItems);
            result = ApplyItemFlow(ItemFlowKind.Consume, operation, bag.Id, slot, tool, bag.Version, TapperState.Put(tree.Id, day));
            next = new(operation, day, day, null);
        }
        else
        {
            if (tree.Tap is not { } tap) return Reject(ErrorCode.InvalidTool);
            bool collect = request.Action == TapAction.Collect;
            bool ready = tap.Remaining(tree.SeedId, day) == 0;
            // A ripe product must be recovered before detaching the tapper.
            if (collect != ready) return Reject(ErrorCode.InvalidPhase);
            var product = collect ? new ItemStack(Woodlot.Seeds[tree.SeedId].Product, 1) : tool;
            int slot = FindReceiveSlot(bag, product, request.VisibleSlots);
            if (slot < 0) return Reject(ErrorCode.InventoryFull);
            result = ApplyItemFlow(ItemFlowKind.Grant, operation, bag.Id, slot, product, bag.Version,
                collect ? TapperState.Take(tap.Id, day) : $"untap:{tap.Id:N}");
            next = collect ? tap with { Started = day, LastHarvest = operation } : null;
        }
        if (result.Kind != ResultKind.Applied) return result;
        var changed = tree with { Tap = next, Version = _revision };
        _trees[key] = changed;
        Broadcast(Emit(new TapperChanged(new(tree, changed))));
        return result;
    }
}
