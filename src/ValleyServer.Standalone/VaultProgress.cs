using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public sealed partial record RestorationState
{
    public ImmutableSortedSet<int> RestoredRooms { get; init; } = [];
    [JsonIgnore] public bool BusReady => RestoredRooms.Contains(4);

    private static WorldSnapshot OpenRoute(WorldSnapshot world, string key, string reason)
    {
        var flag = world.TeamFlags.GetValueOrDefault(key);
        if (flag?.Value == TravelProgress.Enabled) return world;
        return world with { TeamFlags = world.TeamFlags.SetItem(key,
            new(TravelProgress.Enabled, (flag?.Version ?? 0) + 1, reason)) };
    }

    // A funded room is committed to the next morning's draft. Only a successful
    // overnight save publishes the restoration and opens a route to passengers.
    internal static WorldSnapshot Morning(WorldSnapshot world, Guid transition)
    {
        var state = world.Restoration;
        var restored = state.RestoredRooms.Union(Enumerable.Range(0, 6).Where(state.RoomComplete));
        if (state.BoatInvitation && state.Repairs.Count == 3 && !state.FerryReady)
        {
            world = OpenRoute(world, TravelProgress.Ferry, "boat-repair");
            return world with { Restoration = state with { FerryReady = true } };
        }
        if (restored.Count == state.RestoredRooms.Count) return world;
        world = world with { Restoration = state with { RestoredRooms = restored } };
        if (!state.BusReady && restored.Contains(4)) world = OpenRoute(world, TravelProgress.Bus, "vault");
        return world;
    }
}

public sealed partial class ServerEngine
{
    public Task<CommandResult> DepositGoldAsync(Guid session, long epoch, int bundleId,
        long walletVersion, long expectedVersion) => InvokeAsync(() =>
    {
        if (StandardBundles.Find(bundleId) is not { Price: > 0 } bundle) return Reject(ErrorCode.InvalidPayload);
        var error = CheckOffering(session, epoch, bundle, expectedVersion, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (_wallet.Version != walletVersion) return Reject(ErrorCode.StaleEntity);
        error = _wallet.Plan(actor.PlayerId, CurrencyKind.Gold, -bundle.Price, out var wallet);
        if (error != ErrorCode.None) return Reject(error);
        _restoration = _restoration with
        {
            Version = _restoration.Version + 1,
            Slots = _restoration.Slots.Add(bundle.Id, [0])
        };
        _revision++;
        CommitWallet(wallet, $"vault:{bundleId}");
        return Applied();
    });

    private void PublishRestoration(WorldSnapshot draft)
    {
        var before = _restoration;
        _restoration = draft.Restoration;
        _teamFlags = draft.TeamFlags;
        foreach (int room in _restoration.RestoredRooms.Except(before.RestoredRooms))
            Broadcast(Emit(new CommunityRoomCompleted($"standard:{room}", _restoration.Version)));
        if (_restoration.BoatInvitation && !before.BoatInvitation)
            Broadcast(Emit(new CommunityCenterRestored(_restoration.Version)));
        if (_restoration.FerryReady && !before.FerryReady)
            Broadcast(Emit(new WorldRouteChanged("boat", true, _restoration.Version)));
        if (_restoration.BusReady && !before.BusReady)
            Broadcast(Emit(new WorldRouteChanged("bus", true, _restoration.Version)));
    }
}
