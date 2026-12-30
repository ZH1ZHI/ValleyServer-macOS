using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record ParcelOrigin(long Sender, Guid CostId)
{
    internal const string Subject = "farm.parcel";
    internal static string Source(Guid mail, long recipient) => FormattableString.Invariant($"parcel:{mail:N}:{recipient}");
    public static bool Allows(string item, int count) => count is > 0 and <= 99 &&
        item is "wood" or "stone" or "ore" or "bait" or "cc-178" or "grass-starter";
}

public sealed record SendSupplyParcel(Guid SessionId, long ExpectedMovementEpoch, long ExpectedDayId, long Recipient,
    string ItemId, int Quantity, long ExpectedBackpackVersion, int VisibleSlots) : AwakePlayerCommand(SessionId);
public sealed record CollectMail(Guid SessionId, Guid MailId, long ExpectedBackpackVersion, int VisibleSlots)
    : AwakePlayerCommand(SessionId);

public sealed record Letter(int Number, MailState Mail)
{
    // The cabin exposes one delivered letter at a time. Unread mail takes
    // priority over parcels waiting for inventory space. Numbers stay stable.
    internal static Letter? Next(PlayerRecord owner)
    {
        Letter? retry = null;
        for (int i = 0; i < owner.Mail.Length; i++)
        {
            var entry = owner.Mail[i];
            if (entry.Status == MailStatus.Delivered) return new(i + 1, entry);
            if (entry is { Status: MailStatus.Read, Parcel: not null, Attachment: not null })
                retry ??= new(i + 1, entry);
        }
        return retry;
    }
}
public sealed record MailPage(ImmutableArray<Letter> Letters, int Pages)
{
    public const int PageSize = 4;
}

public sealed partial class ServerEngine
{
    // Letter numbers refer to the original append-only mailbox, never a
    // position within a filtered page. A dawn delivery cannot redirect a claim.
    public Task<MailState?> GetDeliveredMailAsync(Guid sessionId, int number) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var player) || number < 1) return null;
        var mail = _players[player.PlayerId].Mail;
        return number <= mail.Length && mail[number - 1].Status != MailStatus.Scheduled ? mail[number - 1] : null;
    });

    public Task<MailPage?> GetMailPageAsync(Guid sessionId, int page) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var player) || page < 1) return null;
        var letters = _players[player.PlayerId].Mail;
        var received = letters.Select((mail, i) => new Letter(i + 1, mail))
            .Where(l => l.Mail.Status != MailStatus.Scheduled)
            .OrderByDescending(l => l.Mail.DeliveryDay).ThenByDescending(l => l.Number).ToArray();
        int pages = Math.Max(1, (received.Length + MailPage.PageSize - 1) / MailPage.PageSize);
        return page > pages ? null : new MailPage(received.Skip((page - 1) * MailPage.PageSize)
            .Take(MailPage.PageSize).ToImmutableArray(), pages);
    });

    private CommandResult PostParcel(SendSupplyParcel request)
    {
        var error = CheckActor(request.SessionId, request.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (request.ExpectedDayId != _calendar.DayId) return Reject(ErrorCode.StaleEntity);
        if (actor.PlayerId == request.Recipient || request.VisibleSlots < 1 ||
            !ParcelOrigin.Allows(request.ItemId, request.Quantity)) return Reject(ErrorCode.InvalidPayload);
        if (!_players.TryGetValue(request.Recipient, out var recipient) || recipient.Access.Banned)
            return Reject(ErrorCode.RoleUnavailable);
        long tomorrow = _calendar.DayId + 1;
        if (recipient.Mail.Any(m => m.Parcel?.Sender == actor.PlayerId && m.DeliveryDay == tomorrow))
            return Reject(ErrorCode.PurchaseLimit);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != request.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        int slot = Enumerable.Range(0, Math.Min(request.VisibleSlots, bag.Slots.Length)).FirstOrDefault(i =>
            bag.Slots[i] is { Instance: null, Quality: ItemQuality.Normal } stack &&
            stack.DefinitionId == request.ItemId && stack.Quantity >= request.Quantity, -1);
        if (slot < 0) return Reject(ErrorCode.InsufficientItems);

        var id = Guid.NewGuid();
        var paid = ConsumeResource(actor.PlayerId, slot, bag.Version, request.ItemId, request.Quantity,
            ParcelOrigin.Source(id, recipient.Id), out var cost);
        if (paid.Kind != ResultKind.Applied) return paid;
        // The single engine turn and revision include both the inventory debit
        // and the letter. Existing dawn settlement delivers it even when offline.
        var mail = new MailState(id, ParcelOrigin.Subject, tomorrow, new(request.ItemId, request.Quantity),
            MailStatus.Scheduled) { Parcel = new(actor.PlayerId, cost) };
        _players[recipient.Id] = recipient with { Mail = recipient.Mail.Add(mail) };
        Personal(recipient.Id, new MailScheduled(recipient.Id, mail));
        return paid;
    }

    private CommandResult CollectAttachment(CollectMail request)
    {
        if (!TryPlayer(request.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        var letter = _players[actor.PlayerId].Mail.FirstOrDefault(m => m.Id == request.MailId);
        if (letter == null) return Reject(ErrorCode.StaleEntity);
        if (letter.Status != MailStatus.Read || letter.Attachment == null) return Reject(ErrorCode.InvalidPhase);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != request.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        int slot = FindReceiveSlot(bag, letter.Attachment, request.VisibleSlots);
        if (slot < 0) return Reject(ErrorCode.InventoryFull);
        return Inbox(new ClaimMailAttachment(request.SessionId, request.MailId, slot, bag.Version), request.MailId);
    }
}
