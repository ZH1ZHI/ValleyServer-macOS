namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> StartStoryEventAsync(StartStoryEvent c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite(c.ExpectedRevision);
        if (error != ErrorCode.None) return Reject(error);
        if (!_online.TryGetValue(c.PlayerId, out var actor)) return Reject(ErrorCode.RoleUnavailable);
        if (_community.Island == null) return Reject(ErrorCode.MissingPrerequisite);
        if (!AtFair(actor)) return Reject(ErrorCode.OutOfReach);
        var owner = _players[actor.PlayerId];
        if (owner.Story != null) return NoChange();
        var story = new HarborStory(Guid.NewGuid(), _calendar.DayId);
        _players[owner.Id] = owner with { Story = story };
        _revision++;
        Personal(owner.Id, new StoryEventStarted(owner.Id, story));
        return Applied();
    });

    private CommandResult StoryAction(AwakePlayerCommand c, Guid storyId)
    {
        if (!TryPlayer(c.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (c is SkipStoryEvent) return FinishStory(actor.PlayerId, storyId, true);
        var owner = _players[actor.PlayerId];
        if (owner.Story is not { } story || story.Id != storyId) return Reject(ErrorCode.StaleEntity);
        if (c is not ChooseStoryOption pick || !Enum.IsDefined(pick.Choice)) return Reject(ErrorCode.InvalidPayload);
        if (story.Choice.HasValue) return story.Choice == pick.Choice ? NoChange() : Reject(ErrorCode.InvalidPhase);
        _players[owner.Id] = owner with { Story = story with { Choice = pick.Choice } };
        _revision++;
        Personal(owner.Id, new StoryChoiceApplied(owner.Id, story.Id, pick.Choice));
        return Applied();
    }

    public Task<CommandResult> CompleteStoryEventAsync(CompleteStoryEvent c) =>
        InvokeAsync(() => FinishStory(c.PlayerId, c.StoryId, false));

    private CommandResult FinishStory(long id, Guid storyId, bool skip)
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_players.TryGetValue(id, out var owner)) return Reject(ErrorCode.RoleUnavailable);
        if (owner.Story is not { } s || s.Id != storyId) return Reject(ErrorCode.StaleEntity);
        if (s.Completed) return NoChange();
        if (!skip && s.Choice == null) return Reject(ErrorCode.MissingPrerequisite);
        var choice = s.Choice ?? StoryOption.Grower;
        var next = s with { Choice = choice, CompletionDay = _calendar.DayId, Skipped = skip };
        if (!MailState.ValidAttachment(next.Prize, _itemDefinitions)) return Reject(ErrorCode.InvalidPayload);
        // Mail makes both normal completion and skipping safe with a full backpack or an offline recipient.
        var mail = new MailState(s.Id, s.FlagKey, _calendar.DayId, next.Prize, MailStatus.Delivered);
        var flag = new WorldFlagState(choice.ToString(), 1, "harbor");
        _players[id] = owner with { Story = next, Mail = owner.Mail.Add(mail), PersonalFlags = owner.PersonalFlags.Add(s.FlagKey, flag) };
        _revision++;
        if (skip) Personal(id, new StoryEventSkipped(id, storyId));
        if (!s.Choice.HasValue) Personal(id, new StoryChoiceApplied(id, storyId, choice));
        Personal(id, new WorldFlagChanged(FlagTarget.Personal(id), s.FlagKey, FlagChange.Set, null, flag));
        Personal(id, new MailScheduled(id, mail with { Status = MailStatus.Scheduled }));
        Personal(id, new MailDelivered(id, mail));
        Personal(id, new StoryEventCompleted(id, next));
        return Applied();
    }

    private CommandResult BeginArcade(StartMinigame c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (!AtFair(actor)) return Reject(ErrorCode.OutOfReach);
        if (actor.Minigame != null || actor.ReadyFestival != null) return Reject(ErrorCode.ResourceBusy);
        var run = new MinigameRun(Guid.NewGuid(), _calendar.Step + 5, _calendar.Step, 0);
        _online[actor.PlayerId] = actor with { Minigame = run };
        Personal(actor.PlayerId, new MinigameSessionStarted(actor.PlayerId, run));
        return Applied();
    }

    public Task<CommandResult> EndMinigameAsync(EndMinigame c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_online.TryGetValue(c.PlayerId, out var actor) || actor.Minigame?.Id != c.RunId) return Reject(ErrorCode.StaleEntity);
        StopArcade(actor.PlayerId, "host");
        return Applied();
    });

    private void StopArcade(long id, string reason)
    {
        var p = _online[id];
        if (p.Minigame is not { } run) return;
        _online[id] = p with { Minigame = null };
        Personal(id, new MinigameSessionEnded(id, run.Id, run.Score, reason));
    }

    private void ExpireArcade()
    {
        foreach (var p in _online.Values.Where(p => p.Minigame is { } m
            && (m.EndStep <= _calendar.Step || _calendar.TimeOfDay == 2600)).ToArray())
            StopArcade(p.PlayerId, "timeout");
    }

    private CommandResult PlayArcade(SubmitMinigameAction c)
    {
        if (!TryPlayer(c.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (actor.Minigame is not { } run || run.Id != c.RunId || c.Round != run.Score) return Reject(ErrorCode.StaleEntity);
        if (!AtFair(actor) || _calendar.Step < run.NextStep || _calendar.Step >= run.EndStep) return Reject(ErrorCode.InvalidPhase);
        if (!Enum.IsDefined(c.Signal)) return Reject(ErrorCode.InvalidPayload);
        long id = actor.PlayerId;
        if (run.Signal != c.Signal)
        {
            StopArcade(id, "miss");
            return Applied();
        }

        var player = _players[id];
        var board = player.Arcade;
        int score = run.Score + 1;
        bool won = score == MinigameRecord.Target;
        RewardReceipt? payment = null;
        if (won && board.Prize == null)
        {
            var result = GrantReward(id, c.TargetSlot, c.ExpectedBackpackVersion, MinigameRecord.Reward, "arcade:signals", out payment);
            if (result.Kind != ResultKind.Applied) return result;
            board = board with { Prize = payment };
        }
        else if (score > board.Best) _revision++;
        board = board with { Best = Math.Max(score, board.Best) };
        _players[id] = player with { Arcade = board };
        var next = run with { Score = score, NextStep = _calendar.Step + 1 };
        _online[id] = actor with { Minigame = next };
        Personal(id, new MinigameScoreChanged(id, run.Id, score, board.Best, won ? null : next));
        if (payment != null) Personal(id, new MinigameRewardGranted(run.Id, payment));
        if (won) StopArcade(id, "complete");
        return Applied();
    }
}
