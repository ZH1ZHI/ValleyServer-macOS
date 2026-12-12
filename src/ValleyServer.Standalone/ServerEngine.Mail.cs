namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> ScheduleMailAsync(ScheduleMail c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_players.TryGetValue(c.PlayerId, out var owner)) return Reject(ErrorCode.RoleUnavailable);
        if (c.MailId == Guid.Empty || !ItemFlowModel.ValidReference(c.Key) || !MailState.ValidAttachment(c.Attachment, _itemDefinitions))
            return Reject(ErrorCode.InvalidPayload);
        if (_players.Values.Any(p => p.Story?.Id == c.MailId)) return Reject(ErrorCode.AccessDenied);
        var existing = owner.Mail.FirstOrDefault(m => m.Id == c.MailId);
        if (existing != null)
            return existing.Key == c.Key && existing.Attachment == c.Attachment && existing.DeliveryDay == c.DeliveryDay
                ? NoChange() : Reject(ErrorCode.InvalidPayload);
        if (c.DeliveryDay < _calendar.DayId || _players.Values.Any(p => p.Mail.Any(m => m.Id == c.MailId)))
            return Reject(ErrorCode.InvalidPayload);
        var scheduled = new MailState(c.MailId, c.Key, c.DeliveryDay, c.Attachment, MailStatus.Scheduled);
        var next = c.DeliveryDay == _calendar.DayId ? scheduled with { Status = MailStatus.Delivered } : scheduled;
        _players[owner.Id] = owner with { Mail = owner.Mail.Add(next) };
        _revision++;
        Personal(owner.Id, new MailScheduled(owner.Id, scheduled));
        if (next.Status == MailStatus.Delivered) Personal(owner.Id, new MailDelivered(owner.Id, next));
        return Applied();
    });

    private CommandResult Inbox(AwakePlayerCommand c, Guid mailId)
    {
        if (!TryPlayer(c.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        var owner = _players[actor.PlayerId];
        if (owner.Mail.FirstOrDefault(m => m.Id == mailId) is not { } m) return Reject(ErrorCode.StaleEntity);
        if (m.Status == MailStatus.Scheduled) return Reject(ErrorCode.InvalidPhase);
        if (c is ReadMail)
        {
            if (m.Status != MailStatus.Delivered) return NoChange();
            _players[owner.Id] = owner with { Mail = owner.Mail.Replace(m, m with { Status = MailStatus.Read }) };
            _revision++;
            Personal(owner.Id, new MailRead(owner.Id, m.Id));
            return Applied();
        }
        if (c is not ClaimMailAttachment claim || m.Status != MailStatus.Read || m.Attachment == null)
            return Reject(ErrorCode.InvalidPhase);
        var result = GrantReward(owner.Id, claim.TargetSlot, claim.ExpectedBackpackVersion, m.Attachment, m.Source, out var receipt);
        if (result.Kind != ResultKind.Applied) return result;
        var updated = m with { Status = MailStatus.Claimed, Receipt = receipt };
        _players[owner.Id] = owner with { Mail = owner.Mail.Replace(m, updated) };
        Personal(owner.Id, new MailAttachmentClaimed(owner.Id, m.Id, receipt));
        return Applied();
    }

    private void PublishMail(PlayerRecord before, PlayerRecord next)
    {
        for (int i = 0; i < next.Mail.Length; i++)
            if (before.Mail[i].Status == MailStatus.Scheduled && next.Mail[i].Status == MailStatus.Delivered)
                Personal(next.Id, new MailDelivered(next.Id, next.Mail[i]));
    }
}
