using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum MailStatus { Scheduled, Delivered, Read, Claimed }
public sealed record MailState(Guid Id, string Key, long DeliveryDay, ItemStack? Attachment, MailStatus Status,
    RewardReceipt? Receipt = null)
{
    internal string Source => $"mail:{Id:N}";

    internal static bool ValidAttachment(ItemStack? item, Dictionary<string, ItemDefinition> definitions) => item == null
        || (item.Quantity > 0 && !string.IsNullOrWhiteSpace(item.DefinitionId) && item.Instance == null && Enum.IsDefined(item.Quality)
            && definitions.TryGetValue(item.DefinitionId, out var d) && item.Quantity <= d.MaxStack);

    internal static void Validate(WorldSnapshot w, Dictionary<string, ItemDefinition> definitions, RewardAudit audit)
    {
        var ids = new HashSet<Guid>();
        foreach (var p in w.Players)
        {
            if (p.Mail.IsDefault || w.SchemaVersion < 48 && !p.Mail.IsEmpty) throw new InvalidDataException("Invalid mailbox.");
            foreach (var m in p.Mail)
            {
                if (m == null || m.Id == Guid.Empty || !ids.Add(m.Id) || !ItemFlowModel.ValidReference(m.Key)
                    || m.DeliveryDay < 1 || !Enum.IsDefined(m.Status) || (m.DeliveryDay > w.Calendar.DayId) != (m.Status == MailStatus.Scheduled)
                    || !ValidAttachment(m.Attachment, definitions) || (m.Status == MailStatus.Claimed) != (m.Receipt != null)
                    || (m.Receipt != null && m.Attachment == null)) throw new InvalidDataException("Invalid mail.");
                if (m.Receipt != null) audit.Add(m.Receipt, m.Attachment!, m.Source, p.Id);
            }
        }
    }

    internal static WorldSnapshot Advance(WorldSnapshot w, Guid _) => w with
    {
        Players = w.Players.Select(p => p.Mail.IsEmpty ? p : p with
        {
            Mail = p.Mail.Select(m => m.Status == MailStatus.Scheduled && m.DeliveryDay <= w.Calendar.DayId
                ? m with { Status = MailStatus.Delivered } : m).ToImmutableArray()
        }).ToImmutableArray()
    };
}

public sealed record ScheduleMail(Guid MailId, long PlayerId, string Key, long DeliveryDay, ItemStack? Attachment = null);
public sealed record ReadMail(Guid SessionId, Guid MailId) : AwakePlayerCommand(SessionId);
public sealed record ClaimMailAttachment(Guid SessionId, Guid MailId, int TargetSlot, long ExpectedBackpackVersion)
    : AwakePlayerCommand(SessionId);

public sealed record MailScheduled(long PlayerId, MailState Mail) : ServerEvent;
public sealed record MailDelivered(long PlayerId, MailState Mail) : ServerEvent;
public sealed record MailRead(long PlayerId, Guid MailId) : ServerEvent;
public sealed record MailAttachmentClaimed(long PlayerId, Guid MailId, RewardReceipt Receipt) : ServerEvent;
