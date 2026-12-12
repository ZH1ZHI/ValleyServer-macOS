using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private sealed class PeerSession(Guid id, LobbySnapshot offer)
    {
        public Guid Id { get; } = id;
        public LobbySnapshot Offer { get; } = offer;
        public DailyConditions? Conditions { get; set; }
        public OnlinePlayer? Actor { get; set; }
        public Dictionary<string, LocationDefinition> Destinations { get; } = new(StringComparer.Ordinal);
        public FarmSync Farm { get; } = new();
        public Dictionary<string, OutdoorSync> Outdoors { get; } = new(StringComparer.Ordinal);
        public long ChatSequence { get; set; }
        public uint ChestSent { get; set; }
        public ChestInventoryBaseline? Chest { get; set; }
        public PublicLoadout? Look { get; set; }
        public PrivatePlayerState? Private { get; set; }
        public DropPair? Discard { get; set; }
        public CraftBook Recipes { get; } = new();
        public BackpackDraft? Drag { get; set; }
        public uint BagSent { get; set; }
        public bool CorrectPlayer { get; set; }
        public bool CorrectPosition { get; set; }
        public NetVersion PersonalWallet { get; set; }
        public Position? WakeDefault { get; set; }
        public FarmerDelta? WakeLocation { get; set; }
        public ReplicaClock Host { get; } = new();
        public ReplicaClock Team { get; } = new();
        public ReplicaClock World { get; } = new();
        public ReplicaClock Farmer { get; } = new();
        public Dictionary<long, PeerView> Peers { get; } = new();

        // Both halves of a discard, and the held cursor, belong to the map
        // and inventory on which they started. Never finish across a reset.
        public void CancelPendingItems()
        {
            if (Discard == null && Drag == null) return;
            Discard = null;
            Drag = null;
            CorrectPlayer = true;
        }
    }

    // A named root remains available for team chat and night barriers. Keep the
    // last loadout actually sent to this viewer so a reunion can also clear items.
    private sealed class PeerView(PublicLoadout look)
    {
        private readonly ReplicaClock clock = new();
        public PublicLoadout Look { get; private set; } = look;

        public bool Send(Func<uint, bool> enqueue, PublicLoadout? visible = null)
        {
            if (!clock.Send(enqueue)) return false;
            if (visible != null) Look = visible;
            return true;
        }
    }

    private async Task ReplicateAsync(NetConnection connection, PeerSession session, OnlinePlayer actor)
    {
        var events = await engine.DrainOutboundAsync(session.Id);
        if (!await engine.IsPlayerActiveAsync(session.Id, actor.PlayerId))
        {
            connection.Disconnect("Session closed");
            await CloseAsync(connection);
            return;
        }
        if (events.Any(m => m.Payload is EventUpdate { Event.Payload: DayStarted }))
            await StartOvernightAsync();
        if (overnight != null) return;

        if (session.Discard is { } incomplete && Expired(incomplete, actor))
        {
            session.Discard = null;
            session.CorrectPlayer = true;
        }
        bool restorePeers = false;
        bool refresh = session.CorrectPlayer;
        bool checkChests = false;
        bool checkObjects = false;
        bool checkForage = false;
        bool checkShipping = false;
        bool checkPlayer = false;
        bool weather = false;
        bool luck = false;
        Calendar? date = null;
        // The engine already filters hearing by location and distance. Join a
        // one-shot signal only to its own committed tile change in this drain.
        HashSet<(long Revision, Guid Cause, Position Tile, string Cue)>? audible = null;
        if (actor.LocationId == "Farm")
            foreach (var message in events)
                if (message.Payload is EventUpdate { Event: { Payload: SharedSoundTriggered
                    { Origin.LocationId: "Farm", SoundId: "tool.hit" or "water.pour" } sound } source })
                    (audible ??= []).Add((source.WorldRevision, source.CausationId, sound.Origin.Position, sound.SoundId));

        bool Heard(EventEnvelope e, long owner, SoilTile soil, string cue) =>
            owner != actor.PlayerId && audible?.Remove((e.WorldRevision, e.CausationId, soil.Position, cue)) == true;

        foreach (var item in events)
        {
            if (item.Payload is JoinBaseline baseline)
            {
                refresh = restorePeers = true;
                session.CorrectPosition = true;
                session.CancelPendingItems();
                if (baseline.World.ViewerId != actor.PlayerId ||
                    !await RefreshFarmAsync(connection, session, actor)) return;
                RestoreIncomingGifts(connection, session, baseline);
                date = baseline.World.Calendar;
                session.Conditions = baseline.World.Conditions;
                weather = luck = true;
                if (sleep is { } vote && vote.Check.Id == baseline.ReadyCheck?.Id)
                    Send(connection, LobbyProtocol.ReadyAmounts("sleep", vote.Waiting.Count, vote.Check.Participants.Count));
                continue;
            }
            if (item.Payload is ChestInventoryBaseline) checkChests = true;
            if (item.Payload is not EventUpdate update) continue;
            if (update.Event.Payload is ChatMessageAccepted chat)
            {
                // The vanilla sender draws its own line before the server sees the packet.
                if (chat.PlayerId != actor.PlayerId && chat.Recipients.Contains(actor.PlayerId))
                    Send(connection, ChatInput.Encode(chat, actor.PlayerId));
                continue;
            }
            if (update.Event.Payload is PlayerEmoteTriggered emote)
            {
                if (emote.Origin.LocationId == actor.LocationId && LobbyProtocol.KnownEmote(emote.Cue) &&
                    session.Peers.TryGetValue(emote.PlayerId, out var clock) &&
                    sessions.Values.Any(s => s.Actor is { } player && player.PlayerId == emote.PlayerId &&
                        player.LocationId == actor.LocationId && player.MovementEpoch == emote.MovementEpoch))
                    clock.Send(tick => Send(connection, LobbyProtocol.PeerEmote(emote.PlayerId, tick, emote.Cue)));
                continue;
            }
            // Movement is already published on its own path. Walking out of range
            // emits ChestClosed, so walking alone never needs a whole map projection.
            if (update.Event.Payload is PlayerPositionChanged or PresentationEvent) continue;
            if (update.Event.Payload is not GameTimeAdvanced)
            {
                checkPlayer = true;
                if (ObjectChanged(update.Event.Payload)) checkObjects = true;
                if (ChestChanged(update.Event.Payload) || session.Chest != null) checkChests = true;
            }
            switch (update.Event.Payload)
            {
                case ReadyCheckCancelled cancelled when sleep?.Check.Id == cancelled.Check.Id:
                    ClearSleep();
                    break;
                case LocationWeatherChanged change:
                    UpdateWeather(change.Region, change.After, false);
                    break;
                case WeatherForecastChanged change:
                    UpdateWeather(change.Region, change.After, true);
                    break;
                case DailyLuckChanged change:
                    session.Conditions = session.Conditions! with { Luck = change.After };
                    luck = true;
                    break;
                case GameTimeAdvanced time:
                    if (date != null) { date = time.Current; break; }
                    session.World.Send(tick => Send(connection, LobbyProtocol.WorldTime(tick, time.Current.TimeOfDay)));
                    break;
                case FoodConsumed meal when meal.Food.DefinitionId is "turnip" or "bean":
                    if (session.Peers.TryGetValue(meal.PlayerId, out var eater) && sessions.Values.Any(s =>
                        s.Actor is { } player && player.PlayerId == meal.PlayerId && player.LocationId == actor.LocationId))
                        eater.Send(tick => Send(connection, LobbyProtocol.PeerMeal(meal.PlayerId, tick, meal.Food)));
                    break;
                case ShippingItemDeposited or ShippingItemWithdrawn or ShippingSettled or WalletModeChanged:
                    checkShipping = true;
                    break;
                case ForageSpawned spawned:
                    checkForage |= spawned.Node.LocationId == "Farm" || spawned.Node.LocationId == actor.LocationId;
                    break;
                case ForageCollected pickup:
                    checkForage |= pickup.Node.LocationId == "Farm" || pickup.Node.LocationId == actor.LocationId;
                    break;
                case WorldDropSpawned spawn:
                    SyncDrop(connection, session.Farm, spawn.Drop.Id, spawn.Drop);
                    break;
                case WorldDropPickedUp pickup:
                    SyncDrop(connection, session.Farm, pickup.Before.Id, pickup.After);
                    break;
                case WorldDropRemoved deleted:
                    SyncDrop(connection, session.Farm, deleted.Drop.Id, null);
                    break;
                case WorldDropPositionChanged move:
                    SyncDrop(connection, session.Farm, move.After.Id, move.After);
                    break;
                case WorldDropClaimChanged claim:
                    SyncDrop(connection, session.Farm, claim.After.Id, claim.After);
                    break;
                case SoilTilled till:
                    SyncSoil(connection, session.Farm, till.Tile,
                        Heard(update.Event, till.PlayerId, till.Tile, "tool.hit") ? FarmImpact.Hoe : FarmImpact.None);
                    break;
                case SoilWatered water:
                    SyncSoil(connection, session.Farm, water.Tile,
                        Heard(update.Event, water.PlayerId, water.Tile, "water.pour") ? FarmImpact.Water : FarmImpact.None);
                    break;
                case SoilRemoved removal:
                    RemoveSoil(connection, session.Farm, removal.Tile);
                    break;
                default:
                    foreach (var tile in SoilChanges(update.Event.Payload))
                        SyncSoil(connection, session.Farm, tile);
                    break;
            }
        }
        if (weather && !SendWeather(connection, session, actor.LocationId, date)) return;
        if (luck && !SendLuck(connection, session)) return;
        if (checkObjects || checkChests || checkShipping || checkForage)
        {
            var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
            if (maps == null || checkShipping && !SyncSharedBin(connection, session.Farm, maps) ||
                checkForage && (!SyncForage(connection, session.Farm, maps) ||
                    session.Outdoors.TryGetValue(actor.LocationId, out var outside) && !SyncForage(connection, outside, maps)) ||
                checkObjects && !SyncObjects(connection, session.Farm, maps) ||
                checkChests && !await SyncChestsAsync(connection, session, actor, maps: maps)) return;
        }
        if (refresh || checkPlayer || session.CorrectPosition)
        {
            var state = await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId);
            if (state != null && SyncPrivate(connection, session, state, refresh)) session.CorrectPlayer = false;
        }

        if (restorePeers) RestorePeers(connection, session, force: true);

        void UpdateWeather(WeatherRegion region, WeatherReading reading, bool forecast)
        {
            var conditions = session.Conditions!;
            var current = conditions.Regions[region];
            var next = forecast ? current with { Forecast = reading } : current with { Today = reading };
            session.Conditions = conditions with { Regions = conditions.Regions.SetItem(region, next) };
            weather |= region == LobbyProtocol.Region(actor.LocationId);
        }
    }

    private void RestorePeers(NetConnection connection, PeerSession viewer, bool force)
    {
        foreach (var other in sessions.Values)
        {
            if (other.Actor is not { } actor || actor.LocationId != viewer.Actor?.LocationId ||
                !viewer.Peers.TryGetValue(actor.PlayerId, out var view)) continue;
            view.Send(tick => Send(connection, LobbyProtocol.PeerMovement(actor, tick, true,
                force ? null : view.Look, other.Look)), other.Look);
        }
    }

    private bool SendWeather(NetConnection connection, PeerSession session, string scene, Calendar? date = null) =>
        session.World.Send(tick => Send(connection,
            LobbyProtocol.WorldConditions(tick, session.Conditions!.Regions[LobbyProtocol.Region(scene)], date)));

    private bool SendLuck(NetConnection connection, PeerSession session) =>
        session.Team.Send(tick => Send(connection,
            LobbyProtocol.TeamLuck(new(tick, session.Team.Received ?? 0), session.Conditions!.Luck.Value)));

    private sealed class FarmSync() : OutdoorSync("Farm")
    {
        public ShippingState Shipping { get; set; } = ShippingState.Empty;
        public uint ShippingSent { get; set; }
        public long DayId { get; set; }
        public ReplicaMap<Guid, WorldDropState> Drops { get; } = new();
        public ReplicaMap<(string Location, Position Tile), MapChest> Chests { get; } = new();
        private FarmScene cabin;
        private readonly HashSet<(string, Position)> reserved = [];
        public FarmScene Scene(string location) => location switch
        {
            "Farm" => default,
            "Cabin" => cabin,
            _ => throw new ArgumentException("Not part of the farm.")
        };

        public bool Blocked(string location, Position tile) =>
            !WarpRequest.InBounds(location, tile) || reserved.Contains((location, tile)) ||
            location == "Farm" && Travel.IsFarmArrival(tile);
        public ReplicaMap<(string Location, Position Tile), WorldObjectState> Objects { get; } = new();
        public ReplicaMap<Position, SoilTile> Tiles { get; } = new();

        public void Reset(EntryMapSnapshot snapshot)
        {
            Shipping = snapshot.State.WalletMode == WalletMode.Shared ? snapshot.Shipping : ShippingState.Empty;
            ShippingSent = Clock.Sent;
            DayId = snapshot.State.Calendar.DayId;
            Drops.Reset();
            foreach (var drop in snapshot.Drops.Where(LobbyProtocol.VisibleDrop))
                Drops.Remember(Guid.ParseExact(drop.Id, "N"), default, drop.Version, drop);
            cabin = new(FarmScene.BuildingId(snapshot.WorldId, true));
            reserved.Clear();
            reserved.UnionWith(FarmScene.Reserved(snapshot));
            Chests.Reset();
            foreach (var chest in snapshot.Chests.Where(VisibleChest))
                Chests.Remember((chest.LocationId, chest.Position), default, chest.Version, chest);
            Objects.Reset();
            foreach (var obj in snapshot.Objects.Where(LobbyProtocol.VisibleObject))
                Objects.Remember((obj.LocationId, obj.Position), default, obj.Version, obj);
            InstallForage(snapshot);
            Tiles.Reset();
            foreach (var tile in snapshot.Soil.Where(t => t.LocationId == "Farm"))
                Tiles.Remember(tile.Position, default, tile.Version, tile);
        }
    }

    private async Task<bool> RefreshFarmAsync(NetConnection connection, PeerSession session, OnlinePlayer actor)
    {
        if (actor.LocationId == "Cabin") return await ReconcileFarmAsync(connection, session, actor);
        var snapshot = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        if (snapshot == null || !snapshot.Locations.Any(l => l.Id == "Farm" && l.InstanceId == null) ||
            !await ReplaceFarmAsync(connection, session, actor, snapshot, activate: false)) return false;
        return actor.LocationId == "Farm" ||
            SendOutdoorMap(connection, session, snapshot, activate: false);
    }

    private async Task<bool> ReplaceFarmAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        EntryMapSnapshot snapshot, bool activate)
    {
        if (!session.Farm.Clock.Replace(tick => Send(connection, activate ?
                LobbyProtocol.ActivateMap(snapshot, tick) : LobbyProtocol.RefreshFarm(snapshot, tick)))) return false;
        session.CancelPendingItems();
        session.Farm.Reset(snapshot);
        session.Chest = null;
        return !snapshot.Chests.Any(c => c.LockedBy == actor.PlayerId) ||
            await SyncChestsAsync(connection, session, actor);
    }

    // The client keeps the parent Farm root alive while inside its Cabin.
    // Replacing that root then leaves the door pointing at yesterday's map.
    // Reconcile from the current snapshot on both resync and overnight completion.
    private async Task<bool> ReconcileFarmAsync(NetConnection connection, PeerSession session, OnlinePlayer actor)
    {
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        if (maps == null) return false;
        var farm = session.Farm;
        var tiles = maps.Soil.Where(t => t.LocationId == "Farm").ToDictionary(t => t.Position);
        foreach (var (pos, old) in farm.Tiles.Entries.ToArray())
            if (!tiles.ContainsKey(pos)) RemoveSoil(connection, farm, old.State);
        foreach (var tile in tiles.Values) SyncSoil(connection, farm, tile);
        var drops = maps.Drops.Where(LobbyProtocol.VisibleDrop).ToDictionary(d => d.Id);
        foreach (var old in farm.Drops.Entries.Select(e => e.Value.State).ToArray())
            if (!drops.ContainsKey(old.Id)) SyncDrop(connection, farm, old.Id, null);
        foreach (var drop in drops.Values) SyncDrop(connection, farm, drop.Id, drop);
        return SyncSharedBin(connection, farm, maps) && SyncForage(connection, farm, maps) &&
            SyncObjects(connection, farm, maps) &&
            await SyncChestsAsync(connection, session, actor, session.Chest?.Chest.Id, maps);
    }
}
