using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum RelationshipStatus { Friends, Dating, Engaged, Married, Divorcing }
public enum InvitationKind { Gift, Dating, Marriage }
public readonly record struct Partner(long? PlayerId, Guid? NpcId)
{
    public static Partner Player(long id) => new(id, null);
    public static Partner Npc(Guid id) => new(null, id);
}

public sealed record Bond(long PlayerId, Partner Other, long Version = 0, int Points = 0, long LastGiftDay = 0,
    int WeeklyGifts = 0, RelationshipStatus Status = RelationshipStatus.Friends, long? ScheduledDay = null, long? Householder = null)
{
    internal bool Involves(long id) => PlayerId == id || Other.PlayerId == id;
    internal bool Involves(Partner target) => target.PlayerId is long id ? Involves(id) : Other.NpcId == target.NpcId;
    internal static long Week(long day) => (day - 1) / 7;
    internal bool CanGift(long day) => LastGiftDay != day && (Week(LastGiftDay) != Week(day) || WeeklyGifts < 2);
    internal Bond Gift(long day) => this with
    {
        Version = Version + 1, LastGiftDay = day, WeeklyGifts = (Week(LastGiftDay) == Week(day) ? WeeklyGifts : 0) + 1,
        Points = Math.Min(100, Points + 10)
    };

    internal static void Validate(WorldSnapshot w)
    {
        var pairs = new HashSet<(long, Partner)>();
        var partners = new HashSet<Partner>();
        var players = w.Players.Select(p => p.Id).ToHashSet();
        var residents = w.Entities!.Npcs.Select(n => n.Id).ToHashSet();
        if (w.Bonds.IsDefault || w.SchemaVersion < 49 && !w.Bonds.IsEmpty) throw new InvalidDataException("Invalid relationships.");
        foreach (var b in w.Bonds)
        {
            if (b == null || !players.Contains(b.PlayerId) || !pairs.Add((b.PlayerId, b.Other)) || !Enum.IsDefined(b.Status)
                || (b.Other.PlayerId.HasValue == b.Other.NpcId.HasValue)
                || b.Other.PlayerId is long peer && (peer <= b.PlayerId || !players.Contains(peer))
                || b.Other.NpcId is Guid npc && !residents.Contains(npc)
                    && (ResidentSchedule.NameOf(npc) == null || b.Status != RelationshipStatus.Friends)
                || b.Points is < 0 or > 100
                || b.Version < 1 || b.Version > w.Revision || b.LastGiftDay < 0 || b.LastGiftDay > w.Calendar.DayId
                || b.WeeklyGifts is < 0 or > 2 || (b.LastGiftDay == 0) != (b.WeeklyGifts == 0)
                || (b.Status is RelationshipStatus.Engaged or RelationshipStatus.Divorcing) != b.ScheduledDay.HasValue
                || (b.ScheduledDay.HasValue && b.ScheduledDay != w.Calendar.DayId + 1)
                || (b.Status is RelationshipStatus.Engaged or RelationshipStatus.Married or RelationshipStatus.Divorcing) != b.Householder.HasValue
                || b.Householder is long head && !b.Involves(head)
                || b.Status != RelationshipStatus.Friends && (!partners.Add(Partner.Player(b.PlayerId)) || !partners.Add(b.Other)))
                throw new InvalidDataException("Invalid bond or conflicting partners.");
        }
        var children = new HashSet<Guid>();
        foreach (var player in w.Players)
        {
            if (player.Children.IsDefault || player.Children.Length > 2 || w.SchemaVersion < 49 && !player.Children.IsEmpty)
                throw new InvalidDataException("Invalid family.");
            foreach (var child in player.Children)
                if (child == null || child.Id == Guid.Empty || !children.Add(child.Id) || !PlayerRoster.ValidName(child.Name)
                    || child.JoinedDay < 1 || child.JoinedDay > w.Calendar.DayId || child.Stage != child.StageAt(w.Calendar.DayId))
                    throw new InvalidDataException("Invalid child.");
        }
    }

    internal static WorldSnapshot Advance(WorldSnapshot w, Guid _)
    {
        long day = w.Calendar.DayId;
        var bonds = w.Bonds.Select(b => b.ScheduledDay != day ? b : b.Status == RelationshipStatus.Engaged
            ? b with { Status = RelationshipStatus.Married, ScheduledDay = null, Version = b.Version + 1 }
            : b with { Status = RelationshipStatus.Friends, Points = 0, ScheduledDay = null, Householder = null, Version = b.Version + 1 })
            .ToImmutableArray();
        var players = w.Players.Select(p => p.Children.IsEmpty ? p : p with
        {
            Children = p.Children.Select(child => child with { Stage = child.StageAt(day) }).ToImmutableArray()
        }).ToImmutableArray();
        return w with { Bonds = bonds, Players = players };
    }
}

public sealed record FamilyChild(Guid Id, string Name, long JoinedDay, int Stage)
{
    internal int StageAt(long day) => (day - JoinedDay) switch { >= 5 => 2, >= 2 => 1, _ => 0 };
}

public sealed record SocialInvitation(Guid Id, InvitationKind Kind, long SenderId, long RecipientId, Guid SenderSession,
    Guid RecipientSession, long SenderEpoch, long RecipientEpoch, long BondVersion, long EndStep, int? GiftSlot = null,
    long? BagVersion = null, ItemStack? Gift = null) : ReplicationPayload
{
    internal SocialInvitation ForRecipient() => this with { GiftSlot = null, BagVersion = null };
}
public sealed record ApplyFriendshipChange(long PlayerId, Partner Other, int Delta, long ExpectedVersion, string Source);
public sealed record GiveGift(Guid SessionId, Guid NpcId, long NpcVersion, long ExpectedVersion, int SourceSlot,
    long ExpectedBackpackVersion, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record TransferGiftToPlayer(Guid SessionId, long RecipientId, long ExpectedVersion, int SourceSlot,
    long ExpectedBackpackVersion, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record ProposeRelationship(Guid SessionId, Partner Other, long ExpectedVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public sealed record ProposeMarriage(Guid SessionId, Partner Other, long ExpectedVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public sealed record RespondToProposal(Guid SessionId, Guid InvitationId, bool Accept) : AwakePlayerCommand(SessionId)
{
    public int VisibleSlots { get; init; } = int.MaxValue;
}
public sealed record RequestDivorce(Guid SessionId, long ExpectedVersion) : AwakePlayerCommand(SessionId);
public sealed record ChooseFamilyOutcome(Guid SessionId, string Name, long ExpectedVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);

public sealed record GiftGiven(long PlayerId, Guid NpcId, ItemStack Item, Guid CostId, long DayId) : ServerEvent;
public sealed record FriendshipChanged(Bond Before, Bond After, string Reason) : ServerEvent;
public sealed record RelationshipStatusChanged(Bond Before, Bond After) : ServerEvent;
public sealed record MarriageProposalResolved(long PlayerId, Partner Other, bool Accepted) : ServerEvent;
public sealed record WeddingScheduled(Bond Couple, long DayId) : ServerEvent;
public sealed record WeddingCompleted(Bond Couple, long DayId, string Home) : ServerEvent;
public sealed record DivorceCompleted(Bond FormerCouple, long DayId) : ServerEvent;
public sealed record ChildEventResolved(long Householder, FamilyChild Child, long BondVersion) : ServerEvent;
public sealed record ChildGrowthAdvanced(long Householder, FamilyChild Before, FamilyChild After) : ServerEvent;
public sealed record PlayerGiftTransferred(long Sender, long Recipient, ItemStack Item, SlotChange Paid,
    InventoryVersion SourceVersion, InventoryState Received) : ServerEvent;
public sealed record PlayerMarriageChanged(long PlayerId, long PartnerId, bool Married) : ServerEvent;
