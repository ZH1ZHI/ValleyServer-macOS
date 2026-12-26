using System.Collections.Immutable;
using System.Globalization;

namespace ValleyServer.Standalone;

// A local dialogue box sends a change to the farmer's friendship dictionary.
// Only the requested interaction is an input. The engine owns the clock, NPC,
// actual cost, relationship score and per-player limits.
public sealed record InteractWithResident(Guid SessionId, string Name, long ExpectedMovementEpoch,
    long ExpectedDay, int? GiftSlot = null, long BackpackVersion = 0) : AwakePlayerCommand(SessionId);

public sealed record ResidentFriendship(string Name, int Points, bool Talked, int GiftsThisWeek,
    bool Gifted, long LastGiftDay)
{
    internal static string DialogueKey(Guid id) => $"dialogue.{id:N}";

    internal static bool Spoke(PlayerRecord owner, Guid id, long day) =>
        owner.PersonalFlags.GetValueOrDefault(DialogueKey(id))?.Value?.StartsWith(
            day.ToString(CultureInfo.InvariantCulture) + "/", StringComparison.Ordinal) == true;

    internal static ImmutableArray<ResidentFriendship> For(PlayerRecord owner, ImmutableArray<Bond> bonds, long day)
    {
        if (bonds.IsEmpty) return [];
        var result = ImmutableArray.CreateBuilder<ResidentFriendship>();
        foreach (var b in bonds)
        {
            if (b.PlayerId != owner.Id || b.Other.NpcId is not Guid id || ResidentSchedule.NameOf(id) is not { } name) continue;
            result.Add(new(name, b.Points, Spoke(owner, id, day),
                Bond.Week(b.LastGiftDay) == Bond.Week(day) ? b.WeeklyGifts : 0,
                b.LastGiftDay == day, b.LastGiftDay));
        }
        return result.ToImmutable();
    }
}

public sealed partial class ServerEngine
{
    private CommandResult Interact(InteractWithResident request)
    {
        var error = CheckActor(request.SessionId, request.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (request.ExpectedDay != _calendar.DayId) return Reject(ErrorCode.StaleUpdate);
        var resident = ResidentSchedule.ResidentsAt(actor.LocationId, _calendar, _conditions)
            .FirstOrDefault(npc => npc.Name == request.Name);
        if (resident == null || !CanReachPosition(actor, new(resident.X, resident.Y))) return Reject(ErrorCode.OutOfReach);
        var id = actor.PlayerId;
        var owner = _players[id];
        var other = Partner.Npc(resident.Key);
        var bond = _bonds.FirstOrDefault(b => b.PlayerId == id && b.Other == other) ?? new(id, other);
        if (request.GiftSlot is int slot)
        {
            var profile = ResidentProfile.Find(resident.Name);
            bool birthday = profile?.IsBirthday(_calendar) == true;
            if (!bond.CanGift(_calendar.DayId) && (!birthday || bond.LastGiftDay == _calendar.DayId))
                return Reject(ErrorCode.PurchaseLimit);
            var bag = _inventories[InventoryModel.BackpackId(id)];
            if (slot < 0 || slot >= bag.Slots.Length || slot != bag.ActiveSlot ||
                bag.Slots[slot] is not { Instance: null } item) return Reject(ErrorCode.InvalidSlot);
            var paid = ConsumeResource(id, slot, request.BackpackVersion, item.DefinitionId, 1,
                $"gift:{resident.Key:N}", out var flow);
            if (paid.Kind != ResultKind.Applied) return paid;
            var updated = bond.Gift(_calendar.DayId);
            // Persist the ordinary two-slot quota even after the birthday
            // exception. LastGiftDay still prevents a repeat on that day.
            SetBond(bond, updated with
            {
                WeeklyGifts = Math.Min(2, updated.WeeklyGifts),
                Points = Math.Min(100, bond.Points + (profile?.GiftPoints(item, birthday) ?? 10))
            }, "gift");
            Personal(id, new GiftGiven(id, resident.Key, item with { Quantity = 1 }, flow, _calendar.DayId));
            return paid;
        }

        if (ResidentFriendship.Spoke(owner, resident.Key, _calendar.DayId)) return NoChange();
        string key = ResidentFriendship.DialogueKey(resident.Key);
        string value = _calendar.DayId.ToString(CultureInfo.InvariantCulture) + "/" + DialogueChoice.Greeting;
        var result = UpdateFlag(FlagTarget.Personal(id), key, value, owner.PersonalFlags.GetValueOrDefault(key)?.Version ?? 0,
            "dialogue", false);
        if (result.Kind != ResultKind.Applied) return result;
        SetBond(bond, bond with { Points = Math.Min(100, bond.Points + 2), Version = bond.Version + 1 }, "greeting");
        Personal(id, new NpcDialogueOutcomeApplied(resident.Key, id, Guid.NewGuid(), DialogueChoice.Greeting, _calendar.DayId));
        return result;
    }
}
