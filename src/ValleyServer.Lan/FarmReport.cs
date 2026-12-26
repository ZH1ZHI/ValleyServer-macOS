using System.Security.Cryptography;
using System.Text.Json;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Read one committed generation, without running the lobby, opening a socket,
// advancing the clock or creating a new farm. The report includes no player
// names, addresses, chat, free-form metadata, save paths or credentials.
internal static class FarmReport
{
    private static readonly Dictionary<string, int> Objects =
        StandardBundles.ObjectIds.Select(id => (Key: StandardBundles.ItemId(id), Value: id))
            .Concat(Workshop.Flavors.Values.Where(p => p.Number is 344 or 348).Select(p => (Key: p.ItemId, Value: p.Number)))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    internal static async Task<string> ReadAsync(string directory)
    {
        var load = await new FileSnapshotStore(directory).LoadWithMetadataAsync();
        if (load.Recovered) throw new InvalidDataException("Latest save unavailable. A previous generation is not current evidence.");
        var world = load.World ?? throw new InvalidDataException("No committed farm in the selected directory.");
        return Describe(world);
    }

    internal static string Describe(WorldSnapshot world)
    {
        var state = world.Restoration;
        bool Open(string route) => world.TeamFlags.GetValueOrDefault(route)?.Value == TravelProgress.Enabled;
        var items = world.Entities!.Inventories.ToDictionary(b => b.Id);
        var materials = StandardBundles.All.Where(b => b.Price == 0).ToArray();
        var vault = StandardBundles.All.Where(b => b.Price != 0 && state.Completed(b.Id)).ToArray();
        var flows = world.ItemFlows!;
        static string? Hash(Type type)
        {
            string file = type.Assembly.Location;
            if (string.IsNullOrEmpty(file)) return null;
            using var stream = File.OpenRead(file);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        return JsonSerializer.Serialize(new
        {
            Format = 1,
            // The inspecting binary may differ from the one that wrote this generation.
            Reader = new { Protocol = LobbyProtocol.Version, LanSha256 = Hash(typeof(FarmReport)),
                EngineSha256 = Hash(typeof(WorldSnapshot)) },
            world.WorldId, world.Revision, world.Calendar,
            SceneTest = Open(TravelProgress.Practice),
            Wallet = new { Mode = world.Wallet.Mode.ToString(), world.Wallet.Version, world.Wallet.Gold },
            Players = world.Players.OrderBy(p => p.Id).Select(p => new
            {
                p.Id,
                Location = ClientMap.Supported.ContainsKey(p.ResumeLocationId) ? p.ResumeLocationId : "Other",
                p.ResumePosition.X, p.ResumePosition.Y,
                ScrollDay = state.ScrollDay(p.Id), CanRead = state.CanRead(p.Id),
                Sailed = state.BoatPassengers.Contains(p.Id),
                Materials = items[InventoryModel.BackpackId(p.Id)].Slots.Select((item, slot) => (item, slot))
                    .Where(s => s.item != null && Objects.ContainsKey(s.item.DefinitionId))
                    .Select(s => new { Slot = s.slot, Object = Objects[s.item!.DefinitionId],
                        s.item.Quantity, Quality = s.item.Quality.ToString() })
            }),
            Center = new
            {
                Introduced = Open(TravelProgress.Center), state.RestoredRooms,
                Required = materials.Sum(b => b.Needed),
                Contributed = materials.Sum(b => state.Slots.TryGetValue(b.Id, out var slots) ? slots.Length : 0),
                Withdrawals = flows.Count(f => f.Kind == ItemFlowKind.Consume &&
                    f.RuleReference.StartsWith("offering:", StringComparison.Ordinal)),
                Bundles = materials.Select(b => new
                {
                    b.Id, b.Room, b.Needed,
                    Slots = state.Slots.TryGetValue(b.Id, out var slots) ? slots.Order().ToArray() : Array.Empty<int>()
                }),
                PaidBundles = vault.Select(b => b.Id), PaidGold = vault.Sum(b => b.Price),
                BusOpen = Open(TravelProgress.Bus)
            },
            Boat = new
            {
                state.BoatInvitation, state.Repairs, state.FerryReady, FerryOpen = Open(TravelProgress.Ferry),
                state.BoatPassengers,
                Withdrawals = new[] { 337, 709, 787 }.Select(number => new
                {
                    Object = number, Required = StandardBundles.BoatCost(number),
                    Quantity = flows.Where(f => f.Kind == ItemFlowKind.Consume && f.RuleReference == $"boat:{number}"
                        && f.Item.DefinitionId == StandardBundles.ItemId(number)).Sum(f => (long)f.Item.Quantity)
                })
            },
            ItemFlows = flows.Count
        }, new JsonSerializerOptions { WriteIndented = true });
    }
}
