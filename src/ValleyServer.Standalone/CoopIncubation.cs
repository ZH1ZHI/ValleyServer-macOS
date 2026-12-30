using System.Globalization;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

// The egg was charged when it was placed. A full coop keeps the same paid egg.
public sealed record IncubatingEgg(Guid ConsumptionId, long OwnerId, ItemStack Egg,
    [property: JsonRequired] long StartedStep)
{
    public static readonly Position Tile = new(2, 3);
    public const int DurationMinutes = 9000;

    public static bool HasMachine(BuildingState house) => house.Kind == BuildingKind.Coop && house.Level >= 2;

    public static AnimalKind? Species(string itemId) => itemId switch
    {
        "cc-176" or "cc-174" => AnimalKind.WhiteChicken,
        "cc-180" or "cc-182" => AnimalKind.BrownChicken,
        "cc-442" => AnimalKind.Duck,
        _ => null
    };

    // Calendar.Step counts the 120 playable steps. Incubation also spans 02:00–06:00.
    internal static long Step(Calendar date) => date.Step + (date.DayId - 1) * 24;

    public int MinutesLeft(Calendar date) =>
        (int)Math.Max(0, DurationMinutes - (Step(date) - StartedStep) * 10);

    internal static string Charge(Guid house, long step) => FormattableString.Invariant($"incubate:{house:N}:{step}");

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        var entities = world.Entities!;
        if (!entities.Buildings.Any(b => b.Incubator != null) && !entities.Animals.Any(a => a.HatchedFrom != null)) return;
        var charges = world.ItemFlows!.Where(f => f.Kind == ItemFlowKind.Consume &&
            f.RuleReference.StartsWith("incubate:", StringComparison.Ordinal)).ToDictionary(f => f.OperationId);

        // Each live hatchling or pending egg must claim a different, matching debit.
        (Guid House, long Started, ItemStack Egg, AnimalKind Species) Claim(Guid id, long? player)
        {
            if (!charges.Remove(id, out var flow) || player is not long owner || !world.WasPlayer(owner) ||
                flow.Change.InventoryId != InventoryModel.BackpackId(owner) ||
                flow.Item is not { Quantity: 1, Instance: null } || Species(flow.Item.DefinitionId) is not AnimalKind kind ||
                !AnimalState.Available(kind, definitions) ||
                flow.RuleReference.Split(':') is not [_, var location, var time] ||
                !Guid.TryParseExact(location, "N", out var house) || house == Guid.Empty ||
                !long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var step) ||
                step > Step(world.Calendar) || step % 144 >= 120 || flow.RuleReference != Charge(house, step))
                throw new InvalidDataException("Invalid incubator payment.");
            return (house, step, flow.Item, kind);
        }

        foreach (var b in entities.Buildings)
        {
            if (b.Incubator is not { } egg) continue;
            var paid = Claim(egg.ConsumptionId, egg.OwnerId);
            if (!HasMachine(b) || paid.House != b.Id || paid.Egg != egg.Egg || paid.Started != egg.StartedStep)
                throw new InvalidDataException("Egg does not match the incubator or payment.");
        }
        foreach (var a in entities.Animals)
        {
            if (a.HatchedFrom is not Guid id) continue;
            var paid = Claim(id, a.OwnerId);
            // The original coop may have been moved or demolished after a transfer.
            long due = paid.Started + DurationMinutes / 10;
            if (a.Kind != paid.Species || a.ParentId != null || due > Step(world.Calendar) ||
                due >= (a.BornDayId - 1) * 144 + 120)
                throw new InvalidDataException("Invalid hatchling or incubation time.");
        }
    }
}

public sealed record IncubationStarted(BuildingChange Change) : ServerEvent;

public sealed partial class ServerEngine
{
    private CommandResult Incubate(OnlinePlayer actor, BuildingState home, HatchAnimal request)
    {
        if (!IncubatingEgg.HasMachine(home)) return Reject(ErrorCode.InvalidObject);
        if (actor.LocationId != home.RoomId || !CanReachPosition(actor, IncubatingEgg.Tile))
            return Reject(ErrorCode.OutOfReach);
        if (home.Incubator != null) return Reject(ErrorCode.ResourceBusy);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != request.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        if (request.EggSlot < 0 || request.EggSlot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (bag.Slots[request.EggSlot] is not { Instance: null } stack ||
            IncubatingEgg.Species(stack.DefinitionId) is not AnimalKind kind ||
            !AnimalState.Available(kind, _itemDefinitions)) return Reject(ErrorCode.InvalidPayload);

        var step = IncubatingEgg.Step(_calendar);
        var payment = ConsumeResource(actor.PlayerId, request.EggSlot, bag.Version, stack.DefinitionId, 1,
            IncubatingEgg.Charge(home.Id, step), out var cost);
        if (payment.Kind != ResultKind.Applied) return payment;
        var next = home with
        {
            Version = home.Version + 1,
            Incubator = new(cost, actor.PlayerId, stack with { Quantity = 1 }, step)
        };
        _buildings[home.Id] = next;
        Broadcast(Emit(new IncubationStarted(new(home, next))));
        return Applied();
    }

    private void HatchOnEntry(Guid homeId)
    {
        var house = _buildings[homeId];
        if (house.Incubator is not { } job || job.MinutesLeft(_calendar) != 0 ||
            house.Project != null || _locks.ContainsKey(BuildingLock(homeId)) || BarnFull(house)) return;

        // The entering player can be a visitor. Ownership follows the original egg.
        var chick = new AnimalState(Guid.NewGuid(), IncubatingEgg.Species(job.Egg.DefinitionId)!.Value,
            homeId, _calendar.DayId, _calendar.DayId)
        {
            Stall = FreeStall(house), OwnerId = job.OwnerId, HatchedFrom = job.ConsumptionId
        };
        _buildings[homeId] = house with { Incubator = null, Version = house.Version + 1 };
        AddAnimal(chick, new AnimalHatched(job.OwnerId, chick, job.ConsumptionId));
    }
}
