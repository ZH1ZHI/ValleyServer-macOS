using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

// Unlike a processing batch, a hive or rod has no input to refund. The
// persistent cycle id is also the one-time receipt for collecting its output.
public sealed record OutdoorCycle(Guid Id, MachineKind Kind, long StartedDay, [property: JsonRequired] int Progress)
{
    internal static bool Supports(MachineKind kind) => kind is MachineKind.BeeHouse or MachineKind.LightningRod;
    internal static OutdoorCycle Start(MachineKind kind, long day) => new(Guid.NewGuid(), kind, day, 0);

    internal string ProductId => Kind == MachineKind.BeeHouse ? "cc-340" : "cc-787";
    [JsonIgnore] public bool Ready => Progress == (Kind == MachineKind.BeeHouse ? 4 : 1);
    [JsonIgnore] public ItemStack? Output => Ready ? new(ProductId, 1) : null;

    // Count the completed spring, summer and fall days even across a year boundary.
    private static long ActiveDays(long day) => (day - 1) / 112 * 84 + Math.Min((day - 1) % 112, 84);

    // The calendar already points to dawn here, but farm weather and strike
    // still describe the day being closed. Each storm supplies at most one
    // charge. A strike already spent on a crop cannot also supply a battery.
    internal static WorldSnapshot Advance(WorldSnapshot world, Guid _)
    {
        var objects = world.Entities!.Objects;
        if (objects.IsDefaultOrEmpty || !objects.Any(o => o.Machine?.Cycle is { Ready: false })) return world;
        bool storm = world.Events.Strike == null && world.Conditions.Regions[WeatherRegion.Farm].Today.Kind == WeatherKind.Storm;
        var target = storm ? objects.Where(o => o.Machine?.Cycle is { Kind: MachineKind.LightningRod, Ready: false })
            .OrderBy(o => o.Position.Y).ThenBy(o => o.Position.X).FirstOrDefault() : null;
        long today = world.Calendar.DayId;
        bool growing = ActiveDays(today) > ActiveDays(today - 1);
        if (!growing && target == null) return world;
        var next = objects.Select(obj =>
        {
            if (obj.Machine?.Cycle is not { Ready: false } cycle ||
                (cycle.Kind == MachineKind.BeeHouse ? !growing : obj != target)) return obj;
            return obj with
            {
                Version = checked(obj.Version + 1),
                Machine = obj.Machine with { Cycle = cycle with { Progress = cycle.Progress + 1 } }
            };
        });
        return world with { Entities = world.Entities with { Objects = next.ToImmutableArray() } };
    }

    internal bool Valid(MachineKind kind, long day, long version) =>
        Kind == kind && Id != Guid.Empty && StartedDay >= 1 && StartedDay <= day && Progress <= version &&
        (kind == MachineKind.BeeHouse
            ? Progress == Math.Min(4, ActiveDays(day) - ActiveDays(StartedDay))
            : Progress is 0 or 1 && Progress <= day - StartedDay);
}
