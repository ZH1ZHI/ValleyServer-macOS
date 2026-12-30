using System.Text;
using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private static readonly Position CabinMailbox = new(FarmScene.CabinX + FarmScene.CabinWidth - 1,
        FarmScene.CabinY + FarmScene.CabinHeight - 1);

    private async Task OpenMailboxAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        FarmerDelta delta)
    {
        if (session.Private is not { Inbox: { } letter } owner ||
            LobbyProtocol.MailMarker(owner) != delta.OpenedLetter || delta.Acknowledged < session.BagSent ||
            actor.LocationId != "Farm" || Math.Abs(actor.Position.X - CabinMailbox.X) > 1.5 ||
            Math.Abs(actor.Position.Y - CabinMailbox.Y) > 1.5) return;
        void Reply(string text) => Send(connection, LobbyProtocol.Notice(actor.PlayerId, text));
        if (!CanExchange(session) || session.Sale != null || session.Construction != null ||
            await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is not { } current ||
            current.Backpack.Version != owner.Backpack.Version || current.Inbox != letter)
        {
            Reply("Mail · Try again after the current action / 请先完成当前操作");
            return;
        }
        var mail = letter.Mail;
        var read = await engine.ExecuteAsync(new ReadMail(session.Id, mail.Id));
        if (read.Kind == ResultKind.Rejected) return;
        if (read.Kind == ResultKind.Applied) checkpoints?.Request("cabin letter opened");
        string label = $"#{letter.Number} · {LetterLabel(mail)}";
        if (mail.Attachment == null) { Reply(label); return; }
        if (!LobbyProtocol.Mapped(mail.Attachment))
        {
            Reply(label + " · Unsupported attachment / 暂不支持此附件");
            return;
        }
        var claim = await engine.ExecuteAsync(new CollectMail(session.Id, mail.Id, current.Backpack.Version,
            LobbyProtocol.SlotCount(current.Backpack)));
        if (claim.Kind != ResultKind.Applied)
        {
            Reply($"{label} · {claim.Error} · Retry / 稍后领取 · !mail claim {letter.Number}");
            return;
        }
        checkpoints?.Request("cabin parcel collected");
        Reply($"Claimed / 已领取 · {label}");
    }

    // Host-provided subject keys and character names are displayed as plain
    // text. Keep eight Unicode names small enough for one private notice.
    private static string MailLabel(string value, int limit) =>
        string.Concat(value.EnumerateRunes().Take(limit).Select(c => Rune.IsLetterOrDigit(c) ||
            c.Value is '-' or '.' or '_' or ' ' ? c.ToString() : "_"));

    private static string LetterLabel(MailState letter)
    {
        string sender = letter.Parcel is { } parcel ? $"From #{parcel.Sender}" : MailLabel(letter.Key, 20);
        if (letter.Attachment is not { } item) return sender;
        string key = item.DefinitionId switch { "cc-178" => "hay", "grass-starter" => "grass", _ => item.DefinitionId };
        return $"{sender} · {item.Quantity} {MailLabel(key, 24)}";
    }

    private async Task<bool> ApplyMailChatAsync(NetConnection connection, PeerSession session,
        OnlinePlayer actor, ChatInput input)
    {
        if (input.Recipient != 0 || !input.Text.StartsWith("!mail", StringComparison.OrdinalIgnoreCase)) return false;
        string[] args = input.Text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (args[0] != "!mail") return false;
        const string usage = "Usage / 用法 · !mail [page] · !mail read <n> · !mail claim <n> · !mail players · !mail send <id> <wood|stone|ore|bait|hay|grass> <1-99>";
        if (args is ["!mail", "players"])
        {
            var snapshot = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
            if (snapshot == null) return true;
            return Reply($"You / 你 #{actor.PlayerId} · " + string.Join(" · ",
                snapshot.Members.Select(p => $"#{p.Id} {MailLabel(p.Name, 8)}")));
        }
        if (args.Length <= 2)
        {
            int page = 1;
            if (args.Length == 2 && (!Number(args[1], out page) || page < 1)) return Reply(usage);
            var box = await engine.GetMailPageAsync(session.Id, page);
            if (box == null) return Reply("No page / 无此页");
            if (box.Letters.IsEmpty) return Reply("Inbox empty / 暂无来信 · !mail players · !mail send <id> wood 1");
            return Reply($"Mail {page}/{box.Pages} · " +
                string.Join(" · ", box.Letters.Select(m => $"#{m.Number} D{m.Mail.DeliveryDay} {m.Mail.Status}")) +
                " · !mail read <n> · !mail claim <n>");
        }

        if (args is ["!mail", "read" or "claim", var index] && Number(index, out int number) && number > 0)
        {
            var letter = await engine.GetDeliveredMailAsync(session.Id, number);
            if (letter == null) return Reply("No letter / 无此来信");
            if (args[1] == "read")
            {
                var read = await engine.ExecuteAsync(new ReadMail(session.Id, letter.Id));
                if (read.Kind == ResultKind.Rejected) return Reply($"Mail · {read.Error}");
                if (read.Kind == ResultKind.Applied) checkpoints?.Request("letter opened");
                string tip = letter.Status == MailStatus.Claimed ? " · Claimed / 已领取" :
                    letter.Attachment == null ? "" : $" · !mail claim {number}";
                return Reply($"#{number} · {LetterLabel(letter)}{tip}");
            }
            if (letter.Status == MailStatus.Delivered) return Reply($"Read first / 请先阅读 · !mail read {number}");
            if (letter.Status == MailStatus.Claimed) return Reply("Attachment already claimed / 附件已领取");
            if (letter.Attachment == null) return Reply("No attachment / 没有附件");
            if (!LobbyProtocol.Mapped(letter.Attachment)) return Reply("Attachment not supported / 暂不支持此附件");
            var bag = await MailBag();
            if (bag == null) return Reply("Finish your current transaction first / 请先结束当前交易");
            var claim = await engine.ExecuteAsync(new CollectMail(session.Id, letter.Id, bag.Version, LobbyProtocol.SlotCount(bag)));
            if (claim.Kind != ResultKind.Applied) return Reply($"Mail · {claim.Error} · Claim later / 可稍后再领");
            checkpoints?.Request("letter collected");
            return Reply($"Claimed / 已领取 · {LetterLabel(letter)}");
        }
        if (args is ["!mail", "send", var target, var item, var amount] &&
            Number(target, out int to) && to > 0 && Number(amount, out int count))
        {
            string key = item switch { "hay" => "cc-178", "grass" => "grass-starter", _ => item };
            if (!ParcelOrigin.Allows(key, count)) return Reply(usage);
            var bag = await MailBag();
            if (bag == null) return Reply("Finish your current transaction first / 请先结束当前交易");
            var sent = await engine.ExecuteAsync(new SendSupplyParcel(session.Id, actor.MovementEpoch, session.Date.DayId,
                to, key, count, bag.Version, LobbyProtocol.SlotCount(bag)));
            if (sent.Kind != ResultKind.Applied) return Reply($"Parcel / 包裹 · {sent.Error}");
            checkpoints?.Request("farm parcel");
            return Reply($"Sent / 已寄出 · {count} {item} → #{to} · D{session.Date.DayId + 1}");
        }
        return Reply(usage);

        bool Reply(string text)
        {
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, text));
            return true;
        }

        async Task<InventoryState?> MailBag() =>
            CanExchange(session) && session.Sale == null && session.Construction == null && session.Livestock == null
                ? (await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId))?.Backpack : null;
    }
}
