using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private RestorationState _restoration;

    private ErrorCode ProjectActor(Guid session, long epoch, string location, out OnlinePlayer actor)
    {
        var error = CheckActor(session, epoch, out actor);
        if (error != ErrorCode.None) return error;
        if (actor.LocationId != location) return ErrorCode.InvalidLocation;
        if (actor.Fishing != null || actor.Minigame != null || actor.MountId.HasValue) return ErrorCode.ResourceBusy;
        if (!HasTravelFlag(TravelProgress.Center)) return ErrorCode.MissingPrerequisite;
        return ErrorCode.None;
    }

    public Task<CommandResult> InspectScrollAsync(Guid session, long epoch) => InvokeAsync(() =>
    {
        var error = ProjectActor(session, epoch, "CommunityCenter", out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (!CanReachPosition(actor, StandardBundles.Note(1))) return Reject(ErrorCode.OutOfReach);
        if (_restoration.ScrollDay(actor.PlayerId) != 0) return NoChange();
        _restoration = _restoration with
        {
            Version = _restoration.Version + 1,
            ScrollDays = _restoration.ScrollDays.Add(actor.PlayerId, _calendar.DayId)
        };
        _revision++;
        return Applied();
    });

    public Task<CommandResult> LearnScrollAsync(Guid session, long epoch) => InvokeAsync(() =>
    {
        var error = ProjectActor(session, epoch, "WizardHouse", out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (_restoration.CanRead(actor.PlayerId)) return NoChange();
        if (!_restoration.HasWizardInvitation(actor.PlayerId, _calendar.DayId) ||
            _calendar.TimeOfDay is < 600 or >= 2300) return Reject(ErrorCode.MissingPrerequisite);
        _restoration = _restoration with
        {
            Version = _restoration.Version + 1,
            Readers = _restoration.Readers.Add(actor.PlayerId)
        };
        _revision++;
        return Applied();
    });

    private ErrorCode CheckOffering(Guid session, long epoch, StandardBundle bundle, long expectedVersion,
        out OnlinePlayer actor)
    {
        var error = ProjectActor(session, epoch, "CommunityCenter", out actor);
        if (error != ErrorCode.None) return error;
        if (_restoration.Version != expectedVersion || _restoration.Completed(bundle.Id)) return ErrorCode.StaleEntity;
        if (!_restoration.CanRead(actor.PlayerId) || !_restoration.RoomUnlocked(bundle.Room))
            return ErrorCode.MissingPrerequisite;
        return CanReachPosition(actor, StandardBundles.Note(bundle.Room)) ? ErrorCode.None : ErrorCode.OutOfReach;
    }

    public Task<CommandResult> DonateAsync(Guid session, long epoch, int bundleId, int index, int sourceSlot,
        long bagVersion, long expectedVersion) => InvokeAsync(() =>
    {
        if (StandardBundles.Find(bundleId) is not { Price: 0 } bundle || index < 0 || index >= bundle.Items.Length)
            return Reject(ErrorCode.InvalidPayload);
        var error = CheckOffering(session, epoch, bundle, expectedVersion, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        var slots = _restoration.Slots.GetValueOrDefault(bundle.Id, []);
        if (slots.Contains(index)) return Reject(ErrorCode.StaleEntity);
        var bag = _inventories[InventoryModel.BackpackId(actor.PlayerId)];
        if (bag.Version != bagVersion) return Reject(ErrorCode.StaleInventory);
        if (sourceSlot < 0 || sourceSlot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
        var ingredient = bundle.Items[index];
        if (bag.Slots[sourceSlot] is not { Instance: null } item ||
            item.DefinitionId != StandardBundles.ItemId(ingredient.ObjectId) || item.Quality < ingredient.Minimum)
            return Reject(ErrorCode.IncompatibleStack);
        var result = ApplyItemFlow(ItemFlowKind.Consume, Guid.NewGuid(), bag.Id, sourceSlot,
            item with { Quantity = ingredient.Count }, bagVersion, $"offering:{bundle.Id}:{index}");
        if (result.Kind != ResultKind.Applied) return result;
        _restoration = _restoration with
        {
            Version = _restoration.Version + 1,
            Slots = _restoration.Slots.SetItem(bundle.Id, slots.Add(index))
        };
        return Applied();
    });
}

public sealed partial record RestorationState
{
    public bool HasWizardInvitation(long playerId, long dayId)
    {
        long read = ScrollDay(playerId);
        if (read <= 0 || dayId <= read) return false;
        // Days are one-based. A festival on the first morning delays delivery.
        return dayId > read + 1 || (read % 112 + 1) is not (13 or 24 or 39 or 56 or 72 or 83 or 92 or 109);
    }

    public ImmutableSortedSet<long> BoatPassengers { get; init; } = [];

    internal RestorationState For(long viewer) => this with
    {
        ScrollDays = ScrollDays.Where(x => x.Key == viewer).ToImmutableDictionary(),
        Readers = CanRead(viewer) ? [viewer] : [],
        BoatPassengers = BoatPassengers.Contains(viewer) ? [viewer] : []
    };

    internal static void Validate(WorldSnapshot world)
    {
        var state = world.Restoration;
        if (state == null || state.Version < 0 || state.Version > world.Revision ||
            state.BoatPassengers == null || state.BoatPassengers.Any(id => !world.WasPlayer(id)) ||
            state.ScrollDays == null || state.Readers == null || state.Slots == null ||
            state.ScrollDays.Any(p => !world.WasPlayer(p.Key) || p.Value < 1 || p.Value > world.Calendar.DayId) ||
            state.Readers.Any(id => !state.HasWizardInvitation(id, world.Calendar.DayId)))
            throw new InvalidDataException("Invalid restoration progress.");
        long changes = state.ScrollDays.Count + state.Readers.Count;
        // Replay the room thresholds using completed sets only. A locked room
        // cannot supply the completion count needed to open itself.
        int available = 0;
        foreach (int room in new[] { 1, 0, 2, 3, 5, 4 })
        {
            int required = room switch { 1 => 0, 0 or 2 => 1, 3 => 2, 5 => 3, _ => 4 };
            foreach (var bundle in StandardBundles.All.Where(b => b.Room == room))
            {
                if (!state.Slots.TryGetValue(bundle.Id, out var slots)) continue;
                if (available < required || slots.IsDefaultOrEmpty || slots.Length > bundle.Needed ||
                    slots.Distinct().Count() != slots.Length ||
                    slots.Any(index => index < 0 || index >= Math.Max(1, bundle.Items.Length)))
                    throw new InvalidDataException("Invalid donation slots.");
                changes += slots.Length;
                if (slots.Length == bundle.Needed) available++;
            }
        }
        if (state.RestoredRooms == null || state.RestoredRooms.Any(room => !state.RoomComplete(room)))
            throw new InvalidDataException("Invalid restoration rewards.");
        if (state.Repairs == null || state.Repairs.Any(id => StandardBundles.BoatCost(id) == 0) ||
            state.Repairs.Count > 0 && !state.BoatInvitation || state.FerryReady && state.Repairs.Count != 3)
            throw new InvalidDataException("Invalid boat repairs.");
        changes += state.Repairs.Count + state.BoatPassengers.Count;
        if (state.Slots.Any(p => StandardBundles.Find(p.Key) == null) ||
            state.Slots.Count > 0 && state.Readers.Count == 0 || state.Version != changes)
            throw new InvalidDataException("Invalid donation history.");
    }
}
