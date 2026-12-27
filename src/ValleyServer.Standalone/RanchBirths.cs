using System.Security.Cryptography;
using System.Text;

namespace ValleyServer.Standalone;

public static partial class Ranch
{
    public static bool CanBreed(AnimalState animal, BuildingState home) =>
        home.Kind == BuildingKind.LivestockBarn && home.Level >= 2 && animal.Adult &&
        Kinds.TryGetValue(animal.Kind, out var species) && species.Accepts(home);

    // Look at yesterday's animals, before today's food and care reset.
    // Each eligible barn gets one draw. Retries use the same roll, parent,
    // stall and child ID even after a save is reloaded in a different order.
    internal static IEnumerable<AnimalState> Births(WorldSnapshot world, Dictionary<Guid, BuildingState> houses)
    {
        var animals = world.Entities!.Animals;
        if (!animals.Any(a => a.AllowReproduction && a.Fed)) yield break;
        long day = world.Calendar.DayId;
        var networkIds = animals.Select(a => NetworkId(a.Id)).ToHashSet();
        networkIds.Add(0);
        foreach (var group in animals.GroupBy(a => a.HomeId).OrderBy(g => g.Key))
        {
            var home = houses[group.Key];
            if (home.Project != null || group.Count() >= home.Capacity ||
                DailyConditions.Draw(world.WorldId, day, $"birth/{home.Id:N}") % 100 >= 5) continue;
            var parent = group.Where(a => a.AllowReproduction && a.Fed && CanBreed(a, home))
                .OrderBy(a => DailyConditions.Draw(world.WorldId, day, $"parent/{a.Id:N}")).ThenBy(a => a.Id).FirstOrDefault();
            if (parent == null) continue;
            int stall = Enumerable.Range(0, home.Capacity).First(i => !group.Any(a => a.Stall == i));
            Guid id;
            int attempt = 0;
            do
            {
                string key = FormattableString.Invariant($"calf/v1/{world.WorldId:N}/{day}/{parent.Id:N}/{attempt++}");
                id = new Guid(SHA256.HashData(Encoding.ASCII.GetBytes(key)).AsSpan(0, 16));
            } while (!networkIds.Add(NetworkId(id)));
            yield return new(id, parent.Kind, home.Id, day, day)
                { ParentId = parent.Id, OwnerId = parent.OwnerId, Stall = stall };
        }
    }
}
