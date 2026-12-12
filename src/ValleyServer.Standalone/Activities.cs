namespace ValleyServer.Standalone;

public enum StoryOption { Grower, Angler }
public sealed record HarborStory(Guid Id, long Day, StoryOption? Choice = null, long? CompletionDay = null, bool Skipped = false)
{
    public string FlagKey => $"harbor.{Id:N}";
    public bool Completed => CompletionDay.HasValue;
    internal ItemStack Prize => Choice == StoryOption.Grower ? new("turnip-seed", 2) : new("bait", 2);
    internal static void Validate(WorldSnapshot w)
    {
        var ids = new HashSet<Guid>();
        foreach (var p in w.Players)
        {
            if (p.Story is not { } s) continue;
            if (w.SchemaVersion < 54 || w.Community.Island == null || s.Id == Guid.Empty || !ids.Add(s.Id) || s.Day < 1
                || s.Day > w.Calendar.DayId || s.Choice is { } c && !Enum.IsDefined(c) || s.Skipped && !s.Completed)
                throw new InvalidDataException("Invalid harbor story.");
            var flag = p.PersonalFlags.GetValueOrDefault(s.FlagKey);
            var mail = p.Mail.FirstOrDefault(m => m.Id == s.Id);
            if (!s.Completed)
            {
                if (flag != null || w.Players.Any(owner => owner.Mail.Any(m => m.Id == s.Id)))
                    throw new InvalidDataException("Unresolved story already paid.");
            }
            else if (s.CompletionDay < s.Day || s.CompletionDay > w.Calendar.DayId || s.Choice == null
                || flag != new WorldFlagState(s.Choice.ToString(), 1, "harbor")
                || mail == null || mail.Key != s.FlagKey || mail.Attachment != s.Prize || mail.DeliveryDay != s.CompletionDay)
                throw new InvalidDataException("Story outcome mismatch.");
        }
    }
}

public sealed record StartStoryEvent(long PlayerId, long ExpectedRevision);
public sealed record ChooseStoryOption(Guid SessionId, Guid StoryId, StoryOption Choice) : AwakePlayerCommand(SessionId);
public sealed record SkipStoryEvent(Guid SessionId, Guid StoryId) : AwakePlayerCommand(SessionId);
public sealed record CompleteStoryEvent(long PlayerId, Guid StoryId);
public sealed record StoryEventStarted(long PlayerId, HarborStory Story) : ServerEvent;
public sealed record StoryChoiceApplied(long PlayerId, Guid StoryId, StoryOption Option) : ServerEvent;
public sealed record StoryEventSkipped(long PlayerId, Guid StoryId) : ServerEvent;
public sealed record StoryEventCompleted(long PlayerId, HarborStory Story) : ServerEvent;

public enum SignalColor { Red, Blue, Green }
public sealed record MinigameRun(Guid Id, long EndStep, long NextStep, int Score)
{
    // A server challenge exposes just the next signal. No client-supplied score or elapsed time.
    public SignalColor Signal => (SignalColor)(Id.ToByteArray()[Score] % 3);
}
public sealed record MinigameRecord(int Best = 0, RewardReceipt? Prize = null)
{
    internal const int Target = 3;
    internal static readonly ItemStack Reward = new("relic", 1);
    internal static void Validate(WorldSnapshot w, RewardAudit audit)
    {
        foreach (var p in w.Players)
        {
            if (p.Arcade == null || p.Arcade.Best is < 0 or > Target || (p.Arcade.Best == Target) != (p.Arcade.Prize != null)
                || w.SchemaVersion < 54 && p.Arcade.Best > 0) throw new InvalidDataException("Invalid arcade record.");
            if (p.Arcade.Prize != null) audit.Add(p.Arcade.Prize, Reward, "arcade:signals", p.Id);
        }
    }
}

public sealed record StartMinigame(Guid SessionId, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record SubmitMinigameAction(Guid SessionId, Guid RunId, int Round, SignalColor Signal,
    int TargetSlot, long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);
public sealed record EndMinigame(long PlayerId, Guid RunId);
public sealed record MinigameSessionStarted(long PlayerId, MinigameRun Run) : ServerEvent;
public sealed record MinigameScoreChanged(long PlayerId, Guid RunId, int Score, int Best, MinigameRun? Next) : ServerEvent;
public sealed record MinigameRewardGranted(Guid RunId, RewardReceipt Reward) : ServerEvent;
public sealed record MinigameSessionEnded(long PlayerId, Guid RunId, int Score, string Reason) : ServerEvent;
