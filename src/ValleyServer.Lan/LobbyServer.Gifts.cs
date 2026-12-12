using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // The sender already has a local dictionary entry. Each recipient gets
    // a new creation clock, never the sender's inventory or client version.
    private sealed record GiftLink(SocialInvitation Invitation, NetConnection From, NetConnection To,
        NetVersion Outgoing, NetVersion Incoming);
    private readonly Dictionary<long, GiftLink> gifts = [];

    private static bool CanExchange(PeerSession session) =>
        session.Private != null && session.Chest == null && session.Drag == null && session.Discard == null;

    private bool OfferGift(NetConnection target, PeerSession peerSession, SocialInvitation invitation, out NetVersion created)
    {
        var team = peerSession.Team;
        var version = new NetVersion(team.Sent + 1, team.Received ?? 0);
        created = version;
        return team.Send(_ => Send(target, LobbyProtocol.GiftOffer(version, invitation.SenderId,
            invitation.RecipientId, invitation.Gift!)));
    }

    private void ReplyGift(NetConnection target, PeerSession session, long sender, NetVersion created, GiftEdit reply) =>
        session.Team.Send(tick => Send(target, LobbyProtocol.GiftReply(new(tick, session.Team.Received ?? 0),
            created, sender, reply)));

    private void RemoveIncoming(GiftLink link, PeerSession recipient) =>
        recipient.Team.Send(tick => Send(link.To, LobbyProtocol.GiftRemoval(new(tick, recipient.Team.Received ?? 0),
            link.Incoming, link.Invitation.SenderId)));

    private async Task GiftInputAsync(NetConnection source, PeerSession session, OnlinePlayer actor, GiftDelta request)
    {
        if (!session.Team.Accept(request.Clock.Client, request.Clock.Host)) return;
        CancelSale(session);
        if (request.Edit == GiftEdit.Offer)
        {
            var (target, other) = sessions.FirstOrDefault(s => s.Value.Actor?.PlayerId == request.Recipient);
            if (other != null && CanExchange(session) && CanExchange(other) && !gifts.ContainsKey(actor.PlayerId) &&
                request.Item is { Quantity: 1 } item && session.Private?.Backpack is { ActiveSlot: int slot } bag &&
                slot < LobbyProtocol.SlotCount(bag) && bag.Slots[slot] is { Instance: null } held && item.Matches(held))
            {
                var invitation = await engine.OfferHeldGiftAsync(session.Id, actor.MovementEpoch, request.Recipient,
                    bag.Version, slot, item.Id, item.Quality);
                if (invitation != null)
                {
                    if (OfferGift(target, other, invitation, out var created))
                    {
                        gifts.Add(actor.PlayerId, new(invitation, source, target, request.Creation, created));
                        return;
                    }
                    await engine.CancelGiftAsync(session.Id, invitation.Id);
                }
            }
            ReplyGift(source, session, actor.PlayerId, request.Creation, GiftEdit.Reject);
            return;
        }

        if (!gifts.TryGetValue(request.Sender, out var link)) return;
        var pending = link.Invitation;
        if (request.Edit is GiftEdit.Cancel or GiftEdit.Remove)
        {
            if (pending.SenderSession != session.Id || request.Creation != link.Outgoing) return;
            await engine.CancelGiftAsync(session.Id, pending.Id);
            FinishGift(link, request.Edit == GiftEdit.Cancel ? GiftEdit.Confirm : GiftEdit.Remove);
            return;
        }
        if (pending.RecipientSession != session.Id || request.Creation != link.Incoming) return;
        bool accept = request.Edit == GiftEdit.Accept && CanExchange(session) &&
            sessions.TryGetValue(link.From, out var sender) && CanExchange(sender);
        var result = await engine.ExecuteAsync(new RespondToProposal(session.Id, pending.Id, accept)
        {
            VisibleSlots = session.Private == null ? 0 : LobbyProtocol.SlotCount(session.Private.Backpack)
        });
        if (result.Kind != ResultKind.Applied)
            await engine.CancelGiftAsync(pending.SenderSession, pending.Id);
        FinishGift(link, accept && result.Kind == ResultKind.Applied ? GiftEdit.Accept : GiftEdit.Reject);
        if (request.Edit == GiftEdit.Accept) session.CorrectPlayer = true;
    }

    private void FinishGift(GiftLink link, GiftEdit reply)
    {
        var pending = link.Invitation;
        gifts.Remove(pending.SenderId);
        if (sessions.TryGetValue(link.To, out var other) && other.Id == pending.RecipientSession)
            RemoveIncoming(link, other);
        if (reply != GiftEdit.Remove && sessions.TryGetValue(link.From, out var sender) && sender.Id == pending.SenderSession)
        {
            ReplyGift(link.From, sender, pending.SenderId, link.Outgoing, reply);
            if (reply == GiftEdit.Accept) sender.CorrectPlayer = true;
        }
    }

    private async Task ExpireGiftsAsync()
    {
        if (gifts.Count == 0) return;
        var pending = await engine.PendingGiftIdsAsync();
        foreach (var link in gifts.Values.Where(g => !pending.Contains(g.Invitation.Id)).ToArray())
            FinishGift(link, GiftEdit.Reject);
    }

    private void RestoreIncomingGifts(NetConnection target, PeerSession session, JoinBaseline baseline)
    {
        foreach (var invitation in baseline.Invitations)
        {
            if (invitation.Kind != InvitationKind.Gift || invitation.RecipientSession != session.Id ||
                !gifts.TryGetValue(invitation.SenderId, out var link) || link.Invitation.Id != invitation.Id) continue;
            RemoveIncoming(link, session);
            if (OfferGift(target, session, invitation, out var created))
                gifts[invitation.SenderId] = link with { Incoming = created };
        }
    }
}
