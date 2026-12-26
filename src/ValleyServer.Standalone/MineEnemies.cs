namespace ValleyServer.Standalone;

// Independent host balance. Each shared room has one stationary encounter.
// The public client still predicts a single HP hit from the starter hoe.
public sealed record MineEnemy(string Name, int Health, int Damage, int Experience, ItemStack Drop);

public sealed partial record MineSite
{
    private static readonly MineEnemy Tutorial = new("Green Slime", MaxHealth, ContactDamage, 5, new("ore", 1));
    private static readonly MineEnemy[] Upper =
    [
        new("Green Slime", 2, 1, 5, new("cc-766", 2)),
        new("Bat", 2, 2, 5, new("cc-767", 2)),
        new("Rock Crab", 3, 2, 6, new("ore", 2)),
        new("Bug", 1, 1, 3, new("cc-684", 1))
    ];
    private static readonly MineEnemy[] Frozen =
    [
        new("Dust Spirit", 3, 2, 6, new("cc-382", 2)),
        new("Frost Bat", 3, 3, 7, new("cc-767", 2)),
        new("Ghost", 4, 4, 8, new("cc-768", 1)),
        new("Skeleton", 4, 4, 8, new("cc-881", 2))
    ];
    private static readonly MineEnemy[] Lava =
    [
        new("Lava Bat", 4, 4, 10, new("cc-767", 3)),
        new("Shadow Brute", 6, 6, 15, new("cc-769", 1)),
        new("Metal Head", 5, 5, 12, new("cc-384", 1)),
        new("Lava Crab", 5, 5, 12, new("cc-384", 2))
    ];

    public MineEnemy? Enemy => RestFloor ? null : Floor switch
    {
        <= 2 => Tutorial,
        <= 40 => Upper[(Floor - 1) % Upper.Length],
        <= 80 => Frozen[(Floor - 1) % Frozen.Length],
        _ => Lava[(Floor - 1) % Lava.Length]
    };

    public ItemStack Reward(long day)
    {
        var enemy = Enemy ?? throw new InvalidOperationException("No encounter on a rest floor.");
        // A daily roll, independent of the killing player or retries.
        if (enemy.Name == "Dust Spirit" && (day % 37 + Floor * 13) % 37 == 0) return new("seed-433", 1);
        return enemy.Drop;
    }
}
