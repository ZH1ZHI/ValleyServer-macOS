using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record FoodBuff(string Id, int Strength, int DurationSteps);
public sealed record FoodEffect(int Health, decimal Stamina, FoodBuff? Buff = null)
{
    internal static ImmutableArray<ItemDefinition> Samples { get; } =
    [
        new("berry", "Sample berry", 99, Food: new(5, 12.5m)),
        new("stew", "Sample stew", 99, Food: new(20, 50, new("focus", 2, 3)))
    ];

    internal bool IsValid() => Health >= 0 && Stamina >= 0 && decimal.Round(Stamina, 2) == Stamina
        && (Health > 0 || Stamina > 0 || Buff is not null)
        && (Buff is null || (ItemFlowModel.ValidReference(Buff.Id) && Buff.Strength > 0 && Buff.DurationSteps > 0));
}

public sealed record ConsumeFood(Guid SessionId, int SourceSlot, long ExpectedBackpackVersion,
    long ExpectedVitalsVersion, long ExpectedBuffVersion) : AwakePlayerCommand(SessionId);

// Summary of one committed meal. Inventory, vitals and buff events carry the individual changes.
public sealed record FoodConsumed(long PlayerId, Guid FlowId, ItemStack Food, int HealthRestored,
    decimal StaminaRestored, PlayerBuff? ChangedBuff) : ServerEvent;
