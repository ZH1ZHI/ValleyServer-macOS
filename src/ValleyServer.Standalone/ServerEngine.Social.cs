using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private ImmutableArray<Bond> _bonds;
    private readonly Dictionary<Guid, SocialInvitation> _invitations = [];

    private ErrorCode GetBond(long id, Partner other, long version, out Bond b)
    {
        b = null!;
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return error;
        if (!_players.ContainsKey(id) || other.PlayerId.HasValue == other.NpcId.HasValue) return ErrorCode.InvalidPayload;
        if (other.PlayerId is long peer)
        {
            if (peer == id || !_players.ContainsKey(peer)) return ErrorCode.RoleUnavailable;
            if (peer < id) (id, other) = (peer, Partner.Player(id));
        }
        else if (!_npcs.ContainsKey(other.NpcId!.Value)) return ErrorCode.StaleEntity;
        b = _bonds.FirstOrDefault(p => p.PlayerId == id && p.Other == other) ?? new(id, other);
        return b.Version == version ? ErrorCode.None : ErrorCode.StaleEntity;
    }

    private void SetBond(Bond before, Bond next, string reason)
    {
        _bonds = before.Version == 0 ? _bonds.Add(next) : _bonds.Replace(before, next);
        if (before.Points != next.Points || reason == "gift") Broadcast(Emit(new FriendshipChanged(before, next, reason)));
        if (before.Status != next.Status) Broadcast(Emit(new RelationshipStatusChanged(before, next)));
    }

    public Task<CommandResult> ApplyFriendshipChangeAsync(ApplyFriendshipChange c) => InvokeAsync(() =>
    {
        var error = GetBond(c.PlayerId, c.Other, c.ExpectedVersion, out var current);
        if (error != ErrorCode.None) return Reject(error);
        if (!ItemFlowModel.ValidReference(c.Source) || c.Delta is < -100 or 0 or > 100) return Reject(ErrorCode.InvalidPayload);
        int points = Math.Clamp(current.Points + c.Delta, 0, 100);
        if (points == current.Points) return NoChange();
        _revision++;
        SetBond(current, current with { Points = points, Version = current.Version + 1 }, c.Source);
        return Applied();
    });

    private CommandResult GiftNpc(GiveGift c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        error = ReachNpc(actor, c.NpcId, c.NpcVersion, out var npc);
        if (error != ErrorCode.None) return Reject(error);
        error = GetBond(actor.PlayerId, Partner.Npc(npc.Id), c.ExpectedVersion, out var bond);
        if (error != ErrorCode.None) return Reject(error);
        if (!bond.CanGift(_calendar.DayId)) return Reject(ErrorCode.PurchaseLimit);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (c.SourceSlot < 0 || c.SourceSlot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        if (bag.Slots[c.SourceSlot] is not { } gift) return Reject(ErrorCode.InsufficientItems);
        var result = ConsumeResource(actor.PlayerId, c.SourceSlot, c.ExpectedBackpackVersion, gift.DefinitionId, 1,
            $"gift:{npc.Id:N}", out var flow);
        if (result.Kind != ResultKind.Applied) return result;
        SetBond(bond, bond.Gift(_calendar.DayId), "gift");
        Broadcast(Emit(new GiftGiven(actor.PlayerId, npc.Id, gift with { Quantity = 1 }, flow, _calendar.DayId)));
        return result;
    }

    private ErrorCode CanPropose(Bond b, InvitationKind kind)
    {
        if (kind == InvitationKind.Gift) return b.CanGift(_calendar.DayId) ? ErrorCode.None : ErrorCode.PurchaseLimit;
        if (kind == InvitationKind.Dating && (b.Status != RelationshipStatus.Friends || b.Points < 10)
            || kind == InvitationKind.Marriage && (b.Status != RelationshipStatus.Dating || b.Points < 20))
            return ErrorCode.MissingPrerequisite;
        if (_bonds.Any(other => other != b && other.Status != RelationshipStatus.Friends
            && (other.Involves(b.PlayerId) || other.Involves(b.Other)))) return ErrorCode.ResourceBusy;
        return ErrorCode.None;
    }

    // Clients without relationship revisions can offer one item from their
    // current hand. Resolve the bond and reserve the invitation in one turn.
    public Task<SocialInvitation?> OfferHeldGiftAsync(Guid sessionId, long epoch, long recipient, long bagVersion,
        int slot, string definitionId, ItemQuality quality) => InvokeAsync<SocialInvitation?>(() =>
    {
        if (!TryPlayer(sessionId, out var actor)) return null;
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.ActiveSlot != slot || bag.Slots[slot] is not { Instance: null } held ||
            held.DefinitionId != definitionId || held.Quality != quality) return null;
        long first = Math.Min(actor.PlayerId, recipient), second = Math.Max(actor.PlayerId, recipient);
        long version = _bonds.FirstOrDefault(b => b.PlayerId == first && b.Other.PlayerId == second)?.Version ?? 0;
        if (Dispatch(new TransferGiftToPlayer(sessionId, recipient, version, slot, bagVersion, epoch)).Kind != ResultKind.Applied)
            return null;
        return _invitations.Values.Single(i => i.SenderSession == sessionId).ForRecipient();
    });

    public Task<bool> CancelGiftAsync(Guid sessionId, Guid id) => InvokeAsync(() =>
        _invitations.TryGetValue(id, out var gift) && gift.Kind == InvitationKind.Gift &&
        gift.SenderSession == sessionId && _invitations.Remove(id));

    public Task<ImmutableHashSet<Guid>> PendingGiftIdsAsync() => InvokeAsync(() =>
        _invitations.Values.Where(i => i.Kind == InvitationKind.Gift).Select(i => i.Id).ToImmutableHashSet());

    private CommandResult Invite(Guid session, Partner other, long version, long epoch, InvitationKind kind,
        TransferGiftToPlayer? gift = null)
    {
        var error = CheckActor(session, epoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        error = GetBond(actor.PlayerId, other, version, out var b);
        if (error != ErrorCode.None) return Reject(error);
        error = CanPropose(b, kind);
        if (error != ErrorCode.None) return Reject(error);
        if (other.NpcId is Guid npcId)
        {
            var npc = _npcs[npcId];
            if (npc.LocationId != actor.LocationId || !CanReachPosition(actor, npc.Position)) return Reject(ErrorCode.OutOfReach);
            return ConfirmRelationship(actor.PlayerId, other, b, kind);
        }
        if (!_online.TryGetValue(other.PlayerId!.Value, out var peer)) return Reject(ErrorCode.RoleUnavailable);
        if (peer.LocationId != actor.LocationId || !CanReachPosition(peer, actor.Position)) return Reject(ErrorCode.OutOfReach);
        if (_invitations.Values.Any(o => o.SenderId == actor.PlayerId || o.RecipientId == peer.PlayerId)) return Reject(ErrorCode.ResourceBusy);
        ItemStack? offered = null;
        if (gift != null)
        {
            var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
            if (bag.Version != gift.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
            if (gift.SourceSlot < 0 || gift.SourceSlot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
            if (bag.Slots[gift.SourceSlot] is not { } item) return Reject(ErrorCode.InsufficientItems);
            offered = item with { Quantity = 1 };
        }
        var invite = new SocialInvitation(Guid.NewGuid(), kind, actor.PlayerId, peer.PlayerId, session, peer.SessionId,
            actor.MovementEpoch, peer.MovementEpoch, b.Version, _calendar.Step + 3, gift?.SourceSlot, gift?.ExpectedBackpackVersion, offered);
        _invitations.Add(invite.Id, invite);
        Send(_sessions[peer.SessionId], invite.ForRecipient());
        return Applied();
    }

    private void CancelInvitations(long? playerId = null)
    {
        foreach (var i in _invitations.Values.Where(i => i.RecipientId == playerId || i.SenderId == playerId
            || i.EndStep <= _calendar.Step || _calendar.TimeOfDay == 2600).ToArray()) _invitations.Remove(i.Id);
    }

    private CommandResult Respond(RespondToProposal c)
    {
        if (!_invitations.TryGetValue(c.InvitationId, out var i) || i.RecipientSession != c.SessionId) return Reject(ErrorCode.StaleEntity);
        var error = CheckActor(c.SessionId, i.RecipientEpoch, out var peer);
        if (error != ErrorCode.None) return Reject(error);
        var other = Partner.Player(peer.PlayerId);
        if (!c.Accept)
        {
            _invitations.Remove(i.Id);
            if (i.Kind == InvitationKind.Marriage) Broadcast(Emit(new MarriageProposalResolved(i.SenderId, other, false)));
            return Applied();
        }
        error = CheckActor(i.SenderSession, i.SenderEpoch, out var sender);
        if (error != ErrorCode.None) return Reject(error);
        if (sender.MountId != null || sender.Fishing != null || sender.LocationId != peer.LocationId || !CanReachPosition(peer, sender.Position))
            return Reject(ErrorCode.OutOfReach);
        error = GetBond(sender.PlayerId, other, i.BondVersion, out var before);
        if (error != ErrorCode.None) return Reject(error);
        error = CanPropose(before, i.Kind);
        if (error != ErrorCode.None) return Reject(error);
        if (i.Gift is not { } gift)
        {
            _invitations.Remove(i.Id);
            return ConfirmRelationship(sender.PlayerId, other, before, i.Kind);
        }
        var from = _inventories[InventoryModel.BackpackId(sender.PlayerId)];
        int slot = i.GiftSlot!.Value;
        if (from.Version != i.BagVersion || from.Version == long.MaxValue) return Reject(ErrorCode.StaleInventory);
        var stack = from.Slots[slot]!;
        var received = FitItems(_inventories[InventoryModel.BackpackId(peer.PlayerId)], [gift], c.VisibleSlots);
        if (received == null) return Reject(ErrorCode.InventoryFull);
        var paid = from.ReplaceSlot(slot, stack.Quantity == 1 ? null : stack with { Quantity = stack.Quantity - 1 });
        _invitations.Remove(i.Id);
        _inventories[from.Id] = paid;
        _inventories[received.Id] = received;
        _revision++;
        SetBond(before, before.Gift(_calendar.DayId), "gift");
        PublishSelection(sender.PlayerId, from, paid);
        Broadcast(Emit(new PlayerGiftTransferred(sender.PlayerId, peer.PlayerId, gift, new(from.Id, slot, stack, paid.Slots[slot]),
            new(from.Id, from.Version, paid.Version), received)));
        return Applied();
    }

    private CommandResult ConfirmRelationship(long id, Partner other, Bond before, InvitationKind kind)
    {
        bool wedding = kind == InvitationKind.Marriage;
        var next = before with { Version = before.Version + 1,
            Status = wedding ? RelationshipStatus.Engaged : RelationshipStatus.Dating,
            ScheduledDay = wedding ? _calendar.DayId + 1 : null, Householder = wedding ? id : null };
        _revision++;
        if (wedding) Broadcast(Emit(new MarriageProposalResolved(id, other, true)));
        SetBond(before, next, "proposal");
        if (wedding) Broadcast(Emit(new WeddingScheduled(next, next.ScheduledDay!.Value)));
        return Applied();
    }

    private CommandResult Divorce(RequestDivorce c)
    {
        if (!TryPlayer(c.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        var b = _bonds.SingleOrDefault(b => b.Involves(actor.PlayerId) && b.Status != RelationshipStatus.Friends);
        if (b == null || b.Version != c.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        if (b.Status == RelationshipStatus.Divorcing) return NoChange();
        var next = b.Status == RelationshipStatus.Married
            ? b with { Status = RelationshipStatus.Divorcing, ScheduledDay = _calendar.DayId + 1, Version = b.Version + 1 }
            : b with { Status = RelationshipStatus.Friends, ScheduledDay = null, Householder = null, Version = b.Version + 1 };
        _revision++;
        SetBond(b, next, "separation");
        return Applied();
    }

    private CommandResult ExpandFamily(ChooseFamilyOutcome c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        var b = _bonds.SingleOrDefault(b => b.Householder == actor.PlayerId && b.Status == RelationshipStatus.Married);
        if (b == null || b.Version != c.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        var owner = _players[actor.PlayerId];
        if (owner.HomeLocationId != actor.LocationId || _locations[actor.LocationId].Style?.Renovated != true)
            return Reject(ErrorCode.MissingPrerequisite);
        if (owner.Children.Length >= 2) return Reject(ErrorCode.CapacityExceeded);
        if (!PlayerRoster.ValidName(c.Name)) return Reject(ErrorCode.InvalidPayload);
        var child = new FamilyChild(Guid.NewGuid(), c.Name, _calendar.DayId, 0);
        _players[owner.Id] = owner with { Children = owner.Children.Add(child) };
        _bonds = _bonds.Replace(b, b with { Version = b.Version + 1 });
        _revision++;
        Broadcast(Emit(new ChildEventResolved(owner.Id, child, b.Version + 1)));
        return Applied();
    }

    private void PublishFamily(WorldSnapshot draft)
    {
        for (int i = 0; i < draft.Bonds.Length; i++)
        {
            var before = _bonds[i];
            var next = draft.Bonds[i];
            if (before.Status == next.Status) continue;
            bool married = next.Status == RelationshipStatus.Married;
            Broadcast(Emit(new RelationshipStatusChanged(before, next)));
            if (married) Broadcast(Emit(new WeddingCompleted(next, draft.Calendar.DayId, _players[next.Householder!.Value].HomeLocationId)));
            else
            {
                Broadcast(Emit(new DivorceCompleted(before, draft.Calendar.DayId)));
                if (before.Points != next.Points) Broadcast(Emit(new FriendshipChanged(before, next, "divorce")));
            }
            if (next.Other.PlayerId is long peer) Broadcast(Emit(new PlayerMarriageChanged(next.PlayerId, peer, married)));
        }
        _bonds = draft.Bonds;
        foreach (var p in draft.Players)
            for (int i = 0; i < p.Children.Length; i++)
            {
                var prior = _players[p.Id].Children[i];
                if (p.Children[i].Stage != prior.Stage) Broadcast(Emit(new ChildGrowthAdvanced(p.Id, prior, p.Children[i])));
            }
    }
}
