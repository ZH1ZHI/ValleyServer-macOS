using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;

namespace ValleyServer.Standalone;

public sealed record MineVein(int Bit, Position Tile, ItemStack Reward, int Experience);
public sealed record VeinBroken(long PlayerId, string LocationId, Position Tile, string DropId) : ServerEvent;

public sealed partial record MineSite
{
    internal const string VeinSource = "mine:vein";
    internal string VeinKey => "mine.rock." + LocationId;
    private static readonly FrozenDictionary<string, MineSite> VeinKeys = Floors.ToFrozenDictionary(s => s.VeinKey, StringComparer.Ordinal);
    internal static MineSite? ForVeinKey(string? key) => key == null ? null : VeinKeys.GetValueOrDefault(key);

    // Preserve the original mineral pickups and keep the small landings
    // unobstructed. A cleared room and a depleted vein have independent clocks.
    public ImmutableArray<MineVein> Veins
    {
        get
        {
            if (Floor <= 2 || RestFloor || Layout is 3 or 32) return [];
            var (ore, xp) = Floor switch
            {
                <= 40 => ("ore", 5), <= 80 => ("cc-380", 12),
                119 => ("cc-386", 50), _ => ("cc-384", 18)
            };
            return
            [
                new(1, new(Entrance.X + 1, Entrance.Y + 3), new(ore, 1 + Floor % 3), xp),
                new(2, new(Entrance.X - (Layout == 33 ? 0 : 1), Entrance.Y + 3), new("cc-382", 1), 3)
            ];
        }
    }

    // One day and a two-bit mask per room. Never materialize every unvisited
    // vein in the save or in the joining player's baseline.
    internal int Depleted(long day, WorldFlagState? flag)
    {
        if (flag == null) return 0;
        var text = flag.Value.AsSpan();
        int i = text.IndexOf('/');
        if (Veins.IsEmpty || flag.Source != VeinSource || i <= 0 || i != text.Length - 2 ||
            !long.TryParse(text[..i], NumberStyles.None, CultureInfo.InvariantCulture, out long saved) ||
            saved <= 0 || saved > day || text[^1] is < '1' or > '3')
            throw new InvalidDataException("Invalid mine deposit history.");
        return saved == day ? text[^1] - '0' : 0;
    }
}

public sealed partial class ServerEngine
{
    private IEnumerable<MapForage> VisibleVeins(string location)
    {
        if (MineSite.At(location) is not { } site || !_itemDefinitions.ContainsKey("pickaxe")) yield break;
        long day = _calendar.DayId;
        int used = site.Depleted(day, _teamFlags.GetValueOrDefault(site.VeinKey));
        foreach (var vein in site.Veins)
        {
            var reward = vein.Reward;
            if ((used & vein.Bit) != 0 || !_locations[location].Contains(vein.Tile) ||
                _resources.ContainsKey((location, vein.Tile)) || _occupancy.Contains((location, vein.Tile)) ||
                !_itemDefinitions.TryGetValue(reward.DefinitionId, out var ore) ||
                !InventoryModel.SupportsResource(ore, reward.Quantity)) continue;
            yield return new(new(location, vein.Tile, ResourceNodeKind.Rock, day, day), reward) { Vein = vein };
        }
    }

    public Task<CommandResult> IssuePickaxeAsync(Guid sessionId, long epoch, int visibleSlots) =>
        IssueStarterTool(sessionId, epoch, visibleSlots, "pickaxe", "mine:starter-tool");

    public Task<CommandResult> IssueSwordAsync(Guid sessionId, long epoch, int visibleSlots) =>
        IssueStarterTool(sessionId, epoch, visibleSlots, "rusty-sword", "mine:starter-sword");

    public Task<CommandResult> IssueAxeAsync(Guid sessionId, long epoch, int visibleSlots) =>
        IssueStarterTool(sessionId, epoch, visibleSlots, "axe", "farm:axe");

    public Task<CommandResult> IssueScytheAsync(Guid sessionId, long epoch, int visibleSlots) =>
        IssueStarterTool(sessionId, epoch, visibleSlots, "scythe", "farm:scythe");

    private Task<CommandResult> IssueStarterTool(Guid sessionId, long epoch, int visibleSlots, string item,
        string source) => InvokeAsync(() =>
    {
        var error = CheckActor(sessionId, epoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        bool available = item is "scythe" or "axe" ? actor.LocationId == "Farm" :
            actor.LocationId == "Mine" || MineSite.At(actor.LocationId) != null ||
            item == "pickaxe" && actor.LocationId == "Blacksmith";
        if (!available) return Reject(ErrorCode.InvalidLocation);
        if (!_itemDefinitions.TryGetValue(item, out var definition) || !definition.IsInstance || definition.Equipment != null)
            return Reject(ErrorCode.InvalidTool);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (_players[actor.PlayerId].Upgrade?.Tool.DefinitionId == item || bag.Slots.Any(s => s?.DefinitionId == item) ||
            _itemFlows.Any(f => f.RuleReference == source && f.Change.InventoryId == bag.Id)) return NoChange();
        var tool = new ItemStack(item, 1);
        int slot = FindReceiveSlot(bag, tool, visibleSlots);
        return slot < 0 ? Reject(ErrorCode.InventoryFull) :
            ApplyItemFlow(ItemFlowKind.Grant, Guid.NewGuid(), bag.Id, slot, tool, bag.Version, source);
    });

    public Task<CommandResult> BreakVeinAsync(Guid sessionId, long epoch, MineSite site, Position tile, long day) =>
        InvokeAsync(() =>
    {
        var error = CheckMineSite(sessionId, epoch, site, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (_calendar.DayId != day) return Reject(ErrorCode.StaleEntity);
        if (site.Veins.FirstOrDefault(v => v.Tile == tile) is not { } vein) return Reject(ErrorCode.InvalidResource);
        if (!CanReachPosition(actor, tile)) return Reject(ErrorCode.OutOfReach);
        var player = _players[actor.PlayerId];
        var bag = _inventories[InventoryModel.BackpackId(player.Id)];
        if (bag.ActiveSlot is not int slot ||
            bag.Slots[slot] is not { DefinitionId: "pickaxe", Instance.Durability: > 0 })
            return Reject(ErrorCode.InvalidTool);
        var flag = _teamFlags.GetValueOrDefault(site.VeinKey);
        int mask = site.Depleted(day, flag);
        if ((mask & vein.Bit) != 0) return Reject(ErrorCode.StaleEntity);
        if (!VisibleVeins(site.LocationId).Any(x => x.Vein == vein)) return Reject(ErrorCode.InvalidResource);
        var before = player.Vitals!;
        const decimal cost = 2;
        if (before.Stamina < cost) return Reject(ErrorCode.InsufficientStamina);
        if (before.Version == long.MaxValue || _drops.Count >= _options.MaxWorldDrops) return Reject(ErrorCode.CapacityExceeded);
        var usage = PlanStat(player, PlayerStat.ToolsUsed, 1, MineSite.VeinSource);
        if (usage == null) return Reject(ErrorCode.CapacityExceeded);
        var drop = new WorldDropState(Guid.NewGuid().ToString("N"), site.LocationId, vein.Tile, vein.Reward,
            player.Id, ExpiresAtStep: _calendar.Step + DropTime.LifetimeSteps);

        // Commit depletion, cost, XP and the shared drop as one engine turn.
        var result = UpdateFlag(FlagTarget.Team, site.VeinKey, MineSite.Encode(day, mask | vein.Bit),
            flag?.Version ?? 0, MineSite.VeinSource, clear: false);
        if (result.Kind != ResultKind.Applied) return result;
        var after = before with { Stamina = before.Stamina - cost, Version = before.Version + 1 };
        _players[player.Id] = player with { Vitals = after, Activity = usage.State };
        _drops.Add(drop.Id, drop);
        PublishStamina(player.Id, before, after, -cost, MineSite.VeinSource);
        PublishActivity(usage);
        AwardSkill(player.Id, SkillKind.Mining, vein.Experience, MineSite.VeinSource);
        Broadcast(Emit(new VeinBroken(player.Id, site.LocationId, tile, drop.Id)));
        Broadcast(Emit(new WorldDropSpawned(drop)));
        return result;
    });
}
