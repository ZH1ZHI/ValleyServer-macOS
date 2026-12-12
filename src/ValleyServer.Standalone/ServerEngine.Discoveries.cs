namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommandResult Discover(DiscoveryCommand c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        long id = actor.PlayerId;
        var player = _players[id];
        var d = player.Discoveries;
        var bag = _inventories[InventoryModel.BackpackId(id)];
        if (bag.Version != c.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        switch (c)
        {
            case ReadBook or ReadSecretNote:
            {
                bool guide = c is ReadBook;
                if ((guide ? d.Book : d.Note) != null) return NoChange();
                string item = guide ? "field-guide" : "sealed-note";
                var result = ConsumeResource(id, c.Slot, bag.Version, item, 1, $"read:{item}", out var cost);
                if (result.Kind != ResultKind.Applied) return result;
                var receipt = new ProjectContribution(cost, id, _flowsById[cost].Item);
                if (guide)
                {
                    d = d with { Book = receipt };
                    Personal(id, new BookRead(receipt));
                    Personal(id, new BookPowerUnlocked(id, "study"));
                }
                else
                {
                    d = d with { Note = receipt };
                    Personal(id, new SecretNoteRead(receipt, "Farm", DiscoveryState.Cache));
                }
                break;
            }
            case ClaimMasteryReward or ResolveTreasure:
            {
                bool cache = c is ResolveTreasure;
                if ((cache ? d.Treasure : d.Mastery) != null) return NoChange();
                if (cache ? d.Note == null : player.MasteryExperience < DiscoveryState.MasteryTarget)
                    return Reject(ErrorCode.MissingPrerequisite);
                if (cache && (actor.LocationId != "Farm" || !CanReachPosition(actor, DiscoveryState.Cache))) return Reject(ErrorCode.OutOfReach);
                var result = GrantReward(id, c.Slot, bag.Version, cache ? DiscoveryState.TreasurePrize : DiscoveryState.MasteryPrize,
                    cache ? "treasure:cache" : "mastery:reward", out var receipt);
                if (result.Kind != ResultKind.Applied) return result;
                d = cache ? d with { Treasure = receipt } : d with { Mastery = receipt };
                Personal(id, cache ? new TreasureResolved(receipt, "Farm", DiscoveryState.Cache)
                    : new MasteryRewardClaimed(receipt, player.MasteryExperience));
                break;
            }
            default: return Reject(ErrorCode.InvalidPayload);
        }
        var next = player with { Discoveries = d };
        _players[id] = next;
        UpdatePerfection(next);
        return Applied();
    }

    public Task<CommandResult> EvaluateAchievementAsync(EvaluateAchievement c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite(c.ExpectedRevision);
        if (error != ErrorCode.None) return Reject(error);
        if (!_players.TryGetValue(c.PlayerId, out var p)) return Reject(ErrorCode.RoleUnavailable);
        return UpdatePerfection(p, ownRevision: true) ? Applied() : NoChange();
    });

    private bool UpdatePerfection(PlayerRecord player, bool ownRevision = false)
    {
        var earned = DiscoveryState.Earned(player, _community, _island, _festivals);
        if (player.Achievements.SetEquals(earned)) return false;
        if (ownRevision) _revision++;
        var next = player with { Achievements = earned };
        _players[player.Id] = next;
        PublishAchievements(player, next);
        return true;
    }

    private void PublishAchievements(PlayerRecord before, PlayerRecord next)
    {
        if (before.Achievements.SetEquals(next.Achievements)) return;
        foreach (var key in next.Achievements.Except(before.Achievements))
            Personal(next.Id, new AchievementUnlocked(next.Id, key));
        Personal(next.Id, new PerfectionProgressChanged(next.Id, next.Achievements.Count, Enum.GetValues<Milestone>().Length));
    }
}
