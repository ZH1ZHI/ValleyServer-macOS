using System.Globalization;

namespace ValleyServer.Standalone;

// Stable, shared rooms. The separate generated dungeons have transient IDs.
public sealed record MineSite(string LocationId, int Floor, Position Target)
{
    public const int MaxHealth = 2, ContactDamage = 1;
    public static MineSite First { get; } = new("UndergroundMine1", 1, new(10, 6));
    public static MineSite Second { get; } = new("UndergroundMine2", 2, new(4, 7));
    public static MineSite? At(string id) => id == First.LocationId ? First : id == Second.LocationId ? Second : null;

    // One bounded entry per floor. A previous day's entry is deliberately inert.
    internal string Key => "mine.target." + LocationId;
    internal const string Source = "mine:encounter";
    internal static string Encode(long day, int hp) => FormattableString.Invariant($"{day}/{hp}");
    public int Health(WorldSnapshot world) => Health(world.Calendar.DayId, world.TeamFlags.GetValueOrDefault(Key));

    internal static int Health(long day, WorldFlagState? flag)
    {
        if (flag == null) return MaxHealth;
        var value = flag.Value.AsSpan();
        int split = value.IndexOf('/');
        if (flag.Source != Source || split <= 0 || split != value.Length - 2 ||
            !long.TryParse(value[..split], NumberStyles.None, CultureInfo.InvariantCulture, out long saved) ||
            saved <= 0 || saved > day || value[^1] is not ('0' or '1'))
            throw new InvalidDataException("Invalid mine encounter.");
        return saved == day ? value[^1] - '0' : MaxHealth;
    }
}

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
        if (site.Floor <= _players[actor.PlayerId].Mine.Deepest) return NoChange();
        _revision++;
        RecordDepth(actor.PlayerId, site.Floor);
        return Applied();
    });

    public Task<CommandResult> StrikeMineTargetAsync(Guid sessionId, long epoch, MineSite site) =>
        InvokeAsync(() => InteractWithTarget(sessionId, epoch, site, false));

    public Task<CommandResult> TouchMineTargetAsync(Guid sessionId, long epoch, MineSite site) =>
        InvokeAsync(() => InteractWithTarget(sessionId, epoch, site, true));

    private CommandResult InteractWithTarget(Guid sessionId, long epoch, MineSite site, bool contact)
    {
        var error = CheckMineSite(sessionId, epoch, site, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        double dx = actor.Position.X - site.Target.X;
        double dy = actor.Position.Y - site.Target.Y;
        double reach = contact ? 1.15 : 2.5;
        if (!actor.Position.IsFinite || dx * dx + dy * dy > reach * reach) return Reject(ErrorCode.OutOfReach);
        var flag = _teamFlags.GetValueOrDefault(site.Key);
        int hp = MineSite.Health(_calendar.DayId, flag);
        if (hp == 0) return Reject(ErrorCode.StaleEntity);
        long now = Environment.TickCount64;
        long id = actor.PlayerId;
        var cooldown = contact ? _nextContact : _nextStrike;
        if (cooldown.TryGetValue(id, out long ready) && ready > now) return Reject(ErrorCode.InvalidPhase);

        if (contact)
        {
            // The LAN client has no portable death/rescue flow. Always leave a way out.
            var vitals = _players[id].Vitals!;
            int amount = Math.Min(MineSite.ContactDamage, vitals.Health - 1);
            if (amount <= 0) return NoChange();
            var hit = ChangeHealth(id, amount, vitals.Version, "mine:contact", false);
            if (hit.Kind == ResultKind.Applied) cooldown[id] = now + 900;
            return hit;
        }

        // Preflight the final hit before committing any side effect. A full drop
        // pool must leave the last point available for a later retry.
        WorldDropState? prize = null;
        ActivityChange? defeat = null;
        if (hp == 1)
        {
            if (!_itemDefinitions.TryGetValue("ore", out var ore) || !InventoryModel.SupportsResource(ore, 1))
                return Reject(ErrorCode.InvalidPayload);
            defeat = PlanStat(_players[id], PlayerStat.MonstersDefeated, 1, MineSite.Source);
            if (_drops.Count >= _options.MaxWorldDrops || defeat == null) return Reject(ErrorCode.CapacityExceeded);
            prize = new(Guid.NewGuid().ToString("N"), site.LocationId, site.Target, new("ore", 1), id,
                ExpiresAtStep: _calendar.Step + DropTime.LifetimeSteps);
        }

        var result = UpdateFlag(FlagTarget.Team, site.Key, MineSite.Encode(_calendar.DayId, hp - 1),
            flag?.Version ?? 0, MineSite.Source, clear: false);
        if (result.Kind != ResultKind.Applied) return result;
        cooldown[id] = now + 450;
        if (prize != null && defeat != null)
        {
            // One engine turn and one revision for depletion, experience and the
            // shared pickup. A repeat attack sees zero HP even after a reload.
            _drops.Add(prize.Id, prize);
            _players[id] = _players[id] with { Activity = defeat.State };
            PublishActivity(defeat);
            AwardSkill(id, SkillKind.Combat, 5, MineSite.Source);
            Broadcast(Emit(new WorldDropSpawned(prize)));
        }
        return result;
    }
}
