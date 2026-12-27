using System.Globalization;

namespace ValleyServer.Standalone;

// Stable, shared rooms. The separate generated dungeons have transient IDs.
public sealed partial record MineSite(string LocationId, int Floor, Position Target, Position Ladder,
    int Layout, int Width, int Height, Position Entrance, Position? Elevator)
{
    public const int MaxHealth = 2, ContactDamage = 1;
    public static int StrikePower(string? tool) => tool == "rusty-sword" ? 2 : 1;
    // One bounded entry per floor. A previous day's entry is deliberately inert.
    internal string Key => "mine.target." + LocationId;
    internal const string Source = "mine:encounter";
    internal static string Encode(long day, int hp) => FormattableString.Invariant($"{day}/{hp}");
    public int Health(WorldSnapshot world) => Health(world.Calendar.DayId, world.TeamFlags.GetValueOrDefault(Key));

    internal int Health(long day, WorldFlagState? flag)
    {
        if (flag == null) return StartingHealth;
        var value = flag.Value.AsSpan();
        int split = value.IndexOf('/');
        if (RestFloor || flag.Source != Source || split <= 0 || split != value.Length - 2 ||
            !long.TryParse(value[..split], NumberStyles.None, CultureInfo.InvariantCulture, out long saved) ||
            saved <= 0 || saved > day || value[^1] is < '0' or > '9' || value[^1] - '0' >= StartingHealth)
            throw new InvalidDataException("Invalid mine encounter.");
        return saved == day ? value[^1] - '0' : StartingHealth;
    }
}

public sealed record MineContactResult(CommandResult Result, PlayerVitals? Vitals = null,
    OnlinePlayer? Recovered = null, long Fee = 0);

public sealed partial class ServerEngine
{
    // Cooldowns follow farmhands across reconnects, independently for attacks and contact.
    private readonly Dictionary<long, long> _nextStrike = new();
    private readonly Dictionary<long, long> _nextContact = new();

    private ErrorCode CheckMineSite(Guid sessionId, long epoch, MineSite site, out OnlinePlayer actor)
    {
        var error = CheckActor(sessionId, epoch, out actor);
        if (error != ErrorCode.None) return error;
        if (site == null || MineSite.At(actor.LocationId) != site ||
            !_locations[actor.LocationId].Contains(site.Target)) return ErrorCode.InvalidLocation;
        if (actor.Minigame != null || actor.Fishing != null || actor.MountId.HasValue) return ErrorCode.ResourceBusy;
        return ErrorCode.None;
    }

    public Task<CommandResult> VisitMineFloorAsync(Guid sessionId, long epoch, MineSite site) => InvokeAsync(() =>
    {
        var error = CheckMineSite(sessionId, epoch, site, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (site.Floor <= _players[actor.PlayerId].Mine.ConnectedDepth) return NoChange();
        _revision++;
        RecordDepth(actor.PlayerId, site.Floor, connected: true);
        return Applied();
    });

    public Task<CommandResult> StrikeMineTargetAsync(Guid sessionId, long epoch, MineSite site, string? equipped = null) =>
        InvokeAsync(() => InteractWithTarget(sessionId, epoch, site, false, equipped));

    public Task<CommandResult> TouchMineTargetAsync(Guid sessionId, long epoch, MineSite site) =>
        InvokeAsync(() => InteractWithTarget(sessionId, epoch, site, true));

    // Capture the receipt in the same turn. A separate query could include a
    // teammate's purchase, a later move, or a disconnect from the same drain.
    public Task<MineContactResult> ResolveMineContactAsync(Guid sessionId, long epoch, MineSite site) => InvokeAsync(() =>
    {
        var wallet = _wallet;
        var result = InteractWithTarget(sessionId, epoch, site, true);
        if (result.Kind != ResultKind.Applied || !TryPlayer(sessionId, out var actor))
            return new MineContactResult(result);
        long id = actor.PlayerId;
        return new MineContactResult(result, _players[id].Vitals, actor.MovementEpoch == epoch ? null : actor,
            wallet.Balance(id) - _wallet.Balance(id));
    });

    private CommandResult InteractWithTarget(Guid sessionId, long epoch, MineSite site, bool contact, string? equipped = null)
    {
        var error = CheckMineSite(sessionId, epoch, site, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        var target = MineTargetPosition(site);
        double dx = actor.Position.X - target.X;
        double dy = actor.Position.Y - target.Y;
        double reach = contact ? 1.15 : 2.5;
        if (!actor.Position.IsFinite || dx * dx + dy * dy > reach * reach) return Reject(ErrorCode.OutOfReach);
        var flag = _teamFlags.GetValueOrDefault(site.Key);
        int hp = site.Health(_calendar.DayId, flag);
        if (hp == 0 || site.Enemy is not { } enemy) return Reject(ErrorCode.StaleEntity);
        long now = Environment.TickCount64;
        long id = actor.PlayerId;
        var cooldown = contact ? _nextContact : _nextStrike;
        if (cooldown.TryGetValue(id, out long ready) && ready > now) return Reject(ErrorCode.InvalidPhase);

        if (contact)
        {
            var vitals = _players[id].Vitals!;
            bool lethal = enemy.Damage >= vitals.Health;
            // A shaft rescue shares the impact revision. A save, disconnect or
            // second collision must never observe the incident half-applied.
            if (lethal && (vitals.Version >= long.MaxValue - 1 || actor.MovementEpoch == long.MaxValue ||
                _wallet.Version == long.MaxValue && _wallet.Balance(id) >= 10)) return Reject(ErrorCode.InvalidPhase);
            var hit = ChangeHealth(id, enemy.Damage, vitals.Version, "mine:contact", false);
            if (hit.Kind != ResultKind.Applied) return hit;
            cooldown[id] = now + 900;
            if (lethal) RescueNow(_players[id]);
            return hit;
        }

        // An explicit LAN weapon hint must still match the engine's selected
        // instance. A host-side encounter without a weapon uses a basic hit.
        if (equipped != null)
        {
            var bag = _inventories[InventoryModel.BackpackId(id)];
            if (equipped is not ("tool" or "rusty-sword") || bag.ActiveSlot is not int slot ||
                bag.Slots[slot] is not { Instance.Durability: > 0 } item || item.DefinitionId != equipped)
                return Reject(ErrorCode.InvalidTool);
        }
        int remaining = Math.Max(0, hp - MineSite.StrikePower(equipped));

        // Preflight the final hit before committing any side effect. A full drop
        // pool must leave the last point available for a later retry.
        WorldDropState? prize = null;
        ActivityChange? defeat = null;
        if (remaining == 0)
        {
            var loot = site.Reward(_calendar.DayId);
            if (!_itemDefinitions.TryGetValue(loot.DefinitionId, out var definition) || !ForageSite.ValidReward(definition, loot))
                return Reject(ErrorCode.InvalidPayload);
            defeat = PlanStat(_players[id], PlayerStat.MonstersDefeated, 1, MineSite.Source);
            if (_drops.Count >= _options.MaxWorldDrops || defeat == null) return Reject(ErrorCode.CapacityExceeded);
            prize = new(Guid.NewGuid().ToString("N"), site.LocationId, target, loot, id,
                ExpiresAtStep: _calendar.Step + DropTime.LifetimeSteps);
        }

        var result = UpdateFlag(FlagTarget.Team, site.Key, MineSite.Encode(_calendar.DayId, remaining),
            flag?.Version ?? 0, MineSite.Source, clear: false);
        if (result.Kind != ResultKind.Applied) return result;
        cooldown[id] = now + 450;
        if (prize != null && defeat != null)
        {
            _pursuits.Remove(site.LocationId);
            // One engine turn and one revision for depletion, experience and the
            // shared pickup. A repeat attack sees zero HP even after a reload.
            _drops.Add(prize.Id, prize);
            _players[id] = _players[id] with { Activity = defeat.State };
            PublishActivity(defeat);
            AwardSkill(id, SkillKind.Combat, enemy.Experience, MineSite.Source);
            Broadcast(Emit(new WorldDropSpawned(prize)));
        }
        return result;
    }
}
