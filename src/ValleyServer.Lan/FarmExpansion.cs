using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Offline only. A new role must never be introduced into an active save or
// collide with the inventory/history of a previously retired character.
internal static class FarmExpansion
{
    internal sealed record Receipt(Guid WorldId, long Revision, int Previous, int Capacity, string Backup);

    public static async Task<Receipt> RunAsync(string directory, int target, Guid? expectedWorld = null)
    {
        string path = Path.GetFullPath(directory);
        if (!File.Exists(Path.Combine(path, "current.json")))
            throw new InvalidDataException("Select an existing standalone farm with current.json.");
        foreach (var file in new[] { "current.json", ".lan.lock" })
            if (new FileInfo(Path.Combine(path, file)).LinkTarget != null)
                throw new InvalidDataException("Expand a local save with no linked manifest or lock file.");
        using var lease = LanDataDirectory.Acquire(path);
        var store = new FileSnapshotStore(path);
        SnapshotLoad load;
        try { load = await store.LoadWithMetadataAsync(); }
        catch (AggregateException ex)
        {
            throw new InvalidDataException("Cannot expand a farm without a verified, unlinked generation.", ex);
        }
        if (load.Recovered || load.World is not { } source)
            throw new InvalidDataException("Restore a verified backup before expanding this farm.");
        if (expectedWorld.HasValue && expectedWorld != source.WorldId)
            throw new InvalidDataException("The selected world has changed. Reopen it before expanding.");
        var expanded = Plan(source, target);
        var backup = await store.BackupCurrentAsync(source.WorldId, source.Revision);
        try
        {
            await store.WriteAsync(Guid.NewGuid(), expanded);
            var result = await store.LoadWithMetadataAsync();
            if (result.Recovered || result.World?.WorldId != source.WorldId ||
                result.World.Revision != expanded.Revision || result.World.Players.Length != target)
                throw new InvalidDataException("Expanded snapshot could not be verified.");
        }
        catch (Exception ex)
        {
            throw new IOException($"Check the farm before retrying. Verified backup: {backup}. {ex.Message}", ex);
        }
        return new(source.WorldId, expanded.Revision, source.Players.Length, target, backup);
    }

    private static WorldSnapshot Plan(WorldSnapshot source, int target)
    {
        int count = source.Players.Length;
        if ((count, target) is not ((2, 4) or (4, 8)))
            throw new InvalidOperationException("Expand in steps from 2 to 4, then 4 to 8. Cannot shrink or skip a step.");
        if (source.Calendar.TimeOfDay == 2600 || source.SchemaVersion != InitialWorld.CurrentSchema)
            throw new InvalidOperationException("Start the farm once and save after the day transition before expanding.");
        if (!source.Locations.Any(l => l.Id == "Farm" && l.ShippingBin != null) ||
            source.Players.Where((p, i) => p.Id != i + 1 || p.HomeLocationId != "Cabin" ||
                p.BedPosition != LobbySnapshot.Bed(i, count)).Any())
            throw new InvalidDataException("Expected a standalone LAN farm with its standard cabin and roster.");

        var entities = source.Entities!;
        var players = source.Players.ToBuilder();
        var bags = entities.Inventories.ToBuilder();
        // Draw only new identities, their private tools and known recipes from
        // a fresh template. Never import a calendar, wallet, flags or location.
        var template = source.TeamFlags.GetValueOrDefault(TravelProgress.Practice)?.Value == TravelProgress.Enabled
            ? LobbySnapshot.PracticeWorld(source.Wallet.Mode, target)
            : LobbySnapshot.NewFarm(source.Wallet.Mode, target);
        var occupied = entities.Chests.Select(c => (c.LocationId, c.Position))
            .Concat(entities.Objects.Select(o => (o.LocationId, o.Position)))
            .Concat(entities.Trees.Select(t => (t.LocationId, t.Position)))
            .Concat(entities.Soil.Select(s => (s.LocationId, s.Position)))
            .Concat(entities.Resources.Select(r => (r.LocationId, r.Position))).ToHashSet();
        foreach (var tile in FarmScene.AisleTiles(target))
            if (occupied.Contains(("Cabin", tile)))
                throw new InvalidDataException($"Clear the cabin aisle at ({tile.X}, {tile.Y}) before expanding.");
        for (int index = 0; index < target; index++)
        {
            var member = template.Players[index];
            var bed = member.BedPosition!.Value;
            foreach (var tile in FarmScene.BedTiles(bed))
                if (occupied.Contains(("Cabin", tile)))
                    throw new InvalidDataException($"Clear the cabin at ({tile.X}, {tile.Y}) before expanding.");
            if (index < count)
            {
                players[index] = players[index] with { BedPosition = bed };
                continue;
            }
            string id = InventoryModel.BackpackId(member.Id);
            if (source.RetiredPlayers.Contains(member.Id) || bags.Any(b => b.Id == id) ||
                source.ItemFlows!.Any(f => f.Change.InventoryId == id))
                throw new InvalidDataException("The requested character ID already has a history.");
            var spawn = new Position(Math.Floor(member.ResumePosition.X), Math.Floor(member.ResumePosition.Y));
            if (occupied.Contains((member.ResumeLocationId, spawn)))
                throw new InvalidDataException($"Clear {member.ResumeLocationId} at ({spawn.X}, {spawn.Y}) before expanding.");
            players.Add(member);
            // Expanding the roster alone must not change an older farm's
            // capacity. A current starter with 40 charges would fail validation.
            var starter = template.Entities!.Inventories.Single(b => b.Id == id);
            var can = starter.Slots[3]!;
            var capacity = entities.ItemDefinitions.Single(item => item.Id == "watering-can").WaterCapacity;
            bags.Add(starter with { Slots = starter.Slots.SetItem(3, can with
            {
                Instance = can.Instance! with { Charge = capacity }
            }) });
        }
        var result = source with
        {
            Revision = checked(source.Revision + 1),
            Players = players.ToImmutable(),
            Entities = entities with { Inventories = bags.ToImmutable() }
        };
        InitialWorld.Validate(result);
        return result;
    }
}
