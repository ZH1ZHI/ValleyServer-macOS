using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public sealed record PlayerVitals(int Health, int MaxHealth, decimal Stamina, decimal MaxStamina, long Version)
{
    public static PlayerVitals Initial { get; } = new(100, 100, 270m, 270m, 0);
    [JsonIgnore] public bool Exhausted => Stamina == 0;

    internal bool IsValid() => Version >= 0 && Health >= 0 && Health <= MaxHealth && MaxHealth > 0
        && Stamina >= 0 && Stamina <= MaxStamina && MaxStamina > 0 && MaxStamina <= int.MaxValue
        && decimal.Round(Stamina, 2) == Stamina && decimal.Round(MaxStamina, 2) == MaxStamina;
}

// Host rules specify positive damage/healing amounts and a signed stamina delta.
public sealed record ApplyDamage(long PlayerId, int Amount, long ExpectedVersion, string Source);
public sealed record ApplyHealing(long PlayerId, int Amount, long ExpectedVersion, string Source);
public sealed record ChangeStamina(long PlayerId, decimal Delta, long ExpectedVersion, string Source);

public sealed record PlayerHealthChanged(long PlayerId, PlayerVitals Before, PlayerVitals After, string Source) : ServerEvent;
public sealed record PlayerDamaged(long PlayerId, int Requested, int Applied, string Source) : ServerEvent;
public sealed record PlayerHealed(long PlayerId, int Requested, int Applied, string Source) : ServerEvent;
public sealed record PlayerStaminaChanged(long PlayerId, PlayerVitals Before, PlayerVitals After,
    decimal RequestedDelta, string Source) : ServerEvent;
public sealed record PlayerExhaustionChanged(long PlayerId, bool Exhausted, string Source) : ServerEvent;
