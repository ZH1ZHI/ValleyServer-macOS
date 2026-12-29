using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record SmithUpgrade(int Tier, string Metal, string BarId, int Gold)
{
    public const int BarCount = 5;
    public const int BaseWater = 40;
    public static ImmutableArray<SmithUpgrade> Tiers { get; } =
    [
        new(1, "copper", "cc-334", 2000),
        new(2, "steel", "cc-335", 5000),
        new(3, "gold", "cc-336", 10000),
        new(4, "iridium", "cc-337", 25000)
    ];

    internal static bool Supports(ItemDefinition d) => d.IsInstance && d.Equipment == null && d.Food == null &&
        (d is { Id: "tool" or "axe" or "pickaxe", WaterCapacity: null } or
            { Id: "watering-can", WaterCapacity: BaseWater });

    public static SmithUpgrade? At(int tier) => tier is >= 1 and <= 4 ? Tiers[tier - 1] : null;
    public static int CanCapacity(int grade) => BaseWater + Math.Clamp(grade, 0, 4) * 15;

    internal static string MaterialKey(Guid order) => $"smith:{order:N}";

    // Pending tool identity is checked together with the same player's
    // debits. A model change cannot convert a demo order to a paid one.
    internal bool Paid(WorldSnapshot world, long owner, Guid order)
    {
        if (world.ItemFlows == null) return false;
        string key = MaterialKey(order);
        string bag = InventoryModel.BackpackId(owner);
        int remaining = BarCount;
        foreach (var entry in world.ItemFlows)
        {
            if (entry?.RuleReference != key) continue;
            if (entry.Kind != ItemFlowKind.Consume || entry.Change?.InventoryId != bag ||
                entry.Item is not { Instance: null, Quality: ItemQuality.Normal, Quantity: > 0 } stack ||
                stack.DefinitionId != BarId || stack.Quantity > remaining) return false;
            remaining -= stack.Quantity;
        }
        return remaining == 0;
    }
}
