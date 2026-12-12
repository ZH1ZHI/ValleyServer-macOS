using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public static partial class StandardBundles
{
    public static int BoatCost(int objectId) => objectId switch { 709 => 200, 787 or 337 => 5, _ => 0 };
    public static Position BoatPart(int objectId) => objectId switch
    {
        787 => new(4, 9), 709 => new(6, 8), 337 => new(8, 10),
        _ => throw new ArgumentOutOfRangeException(nameof(objectId))
    };
}

public sealed partial record RestorationState
{
    [JsonIgnore] public bool BoatInvitation => RestoredRooms.Count == 6;
    public ImmutableSortedSet<int> Repairs { get; init; } = [];
    public bool FerryReady { get; init; }
}

public sealed partial class ServerEngine
{
    public Task<CommandResult> RepairBoatAsync(Guid session, long epoch, int objectId, long bagVersion,
        long expectedVersion) => InvokeAsync(() =>
    {
        var error = ProjectActor(session, epoch, "BoatTunnel", out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (!_restoration.BoatInvitation) return Reject(ErrorCode.MissingPrerequisite);
        if (_restoration.Version != expectedVersion || _restoration.Repairs.Contains(objectId))
            return Reject(ErrorCode.StaleEntity);
        int amount = StandardBundles.BoatCost(objectId);
        if (amount == 0) return Reject(ErrorCode.InvalidPayload);
        if (!CanReachPosition(actor, StandardBundles.BoatPart(objectId))) return Reject(ErrorCode.OutOfReach);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != bagVersion) return Reject(ErrorCode.StaleInventory);
        // Preflight the entire cost using only slots visible to the player.
        // The actor queue cannot interleave a checkpoint or a competing repair.
        string required = StandardBundles.ItemId(objectId);
        var plan = new List<(int Slot, ItemStack Item)>();
        for (int i = 0; i < Math.Min(bag.Slots.Length, 36) && amount > 0; i++)
        {
            if (bag.Slots[i] is not { Instance: null } item || item.DefinitionId != required) continue;
            int take = Math.Min(amount, item.Quantity);
            plan.Add((i, item with { Quantity = take }));
            amount -= take;
        }
        if (amount != 0) return Reject(ErrorCode.InsufficientItems);
        if (_revision > long.MaxValue - plan.Count || bagVersion > long.MaxValue - plan.Count)
            return Reject(ErrorCode.InvalidPhase);

        foreach (var debit in plan)
        {
            var result = ApplyItemFlow(ItemFlowKind.Consume, Guid.NewGuid(), bag.Id, debit.Slot, debit.Item,
                bagVersion++, $"boat:{objectId}");
            if (result.Kind != ResultKind.Applied)
                throw new InvalidOperationException("A prevalidated boat debit failed.");
        }
        _restoration = _restoration with
        {
            Version = _restoration.Version + 1,
            Repairs = _restoration.Repairs.Add(objectId)
        };
        return Applied();
    });
}
