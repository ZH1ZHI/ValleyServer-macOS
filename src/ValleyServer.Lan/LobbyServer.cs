using System.Diagnostics;
using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private const string UnavailableRole = "Invalid or unavailable farmhand";
    private readonly ServerEngine engine;
    private readonly NetServer peer;
    private readonly LanBinding binding;
    private readonly LanCheckpoints? checkpoints;
    private readonly Dictionary<NetConnection, PeerSession> sessions = new();
    public int Port => peer.Port;

    public LobbyServer(ServerEngine engine, int port, TimeSpan? checkpointInterval = null, LanBinding? binding = null)
    {
        this.engine = engine;
        this.binding = binding ?? LanBinding.Local;
        if (checkpointInterval is { } interval) checkpoints = new(engine, interval, Environment.TickCount64);
        var config = new NetPeerConfiguration(LobbyProtocol.Application)
        {
            LocalAddress = this.binding.Address,
            Port = port,
            UseMessageRecycling = false,
            // Allow players at the selection screen to compete for a free
            // slot without counting those connections as joined players.
            MaximumConnections = LobbySnapshot.MaxPlayers * 2
        };
        config.EnableMessageType(NetIncomingMessageType.DiscoveryRequest | NetIncomingMessageType.ConnectionApproval);
        peer = new NetServer(config);
        peer.Start();
    }

    public async Task RunAsync(CancellationToken stop)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            long previous = Stopwatch.GetTimestamp();
            while (await timer.WaitForNextTickAsync(stop))
            {
                long now = Stopwatch.GetTimestamp();
                var elapsed = Stopwatch.GetElapsedTime(previous, now);
                if (elapsed >= TimeSpan.FromMilliseconds(100))
                {
                    previous = now;
                    await TickAsync(elapsed);
                }
                for (int i = 0; i < 64 && peer.ReadMessage(out var message); i++)
                {
                    try { await HandleAsync(message); }
                    finally { peer.Recycle(message); }
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            peer.Shutdown("Lobby closed");
            foreach (var connection in sessions.Keys.ToArray()) await CloseAsync(connection);
            if (checkpoints != null) await checkpoints.FinishAsync();
            for (int i = 0; i < 100 && peer.Status != NetPeerStatus.NotRunning; i++) await Task.Delay(10);
        }
    }

    private async Task HandleAsync(NetIncomingMessage message)
    {
        if (message.SenderEndPoint is not { } endpoint || !binding.Allows(endpoint.Address))
        {
            if (message.MessageType == NetIncomingMessageType.ConnectionApproval) message.SenderConnection?.Deny();
            return;
        }
        if (message.MessageType == NetIncomingMessageType.DiscoveryRequest)
        {
            var discovery = peer.CreateMessage();
            discovery.Write(LobbyProtocol.Version);
            discovery.Write(LobbyProtocol.ServerName);
            peer.SendDiscoveryResponse(discovery, endpoint);
            return;
        }
        if (message.SenderConnection is not { } connection) return;
        switch (message.MessageType)
        {
            case NetIncomingMessageType.ConnectionApproval:
                if (settlement != null || overnight != null) { connection.Deny("Farm is waking up"); break; }
                if (IsFull) { connection.Deny("Farm is full"); break; }
                var hail = peer.CreateMessage();
                hail.Write(LobbyProtocol.Version);
                connection.Approve(hail);
                break;
            case NetIncomingMessageType.StatusChanged:
                var status = (NetConnectionStatus)message.ReadByte();
                if (status == NetConnectionStatus.Connected) await OpenAsync(connection);
                else if (status == NetConnectionStatus.Disconnected) await CloseAsync(connection);
                break;
            case NetIncomingMessageType.Data:
                if (!await HandleDataAsync(connection, message))
                {
                    connection.Disconnect(UnavailableRole);
                    await CloseAsync(connection);
                }
                break;
        }
    }

    private bool IsFull => sessions.Values.Count(s => s.Actor != null) >= engine.PlayerLimit;

    private async Task OpenAsync(NetConnection connection)
    {
        if (sessions.ContainsKey(connection)) return;
        // Other approved connections can finish selection before the handshake.
        if (IsFull) { connection.Disconnect("Farm is full"); return; }
        var id = Guid.NewGuid();
        var result = await engine.ExecuteAsync(new OpenSession(id));
        if (result.Kind != ResultKind.Applied)
        {
            connection.Disconnect("Lobby unavailable");
            return;
        }
        var messages = await engine.DrainOutboundAsync(id);
        if (messages is [{ Payload: AvailablePlayers available }])
        {
            var lobby = LobbySnapshot.Project(available);
            sessions.Add(connection, new(id, lobby));
            var packet = peer.CreateMessage();
            packet.Write(LobbyProtocol.Encode(lobby));
            var sent = peer.SendMessage(packet, connection, NetDeliveryMethod.ReliableOrdered);
            if (sent is NetSendResult.Sent or NetSendResult.Queued)
            {
                Console.WriteLine($"Lobby {id} opened, {lobby.Players.Length} available farmhands");
                return;
            }
        }
        else await engine.ExecuteAsync(new LeavePlayer(id, "no roster"));
        connection.Disconnect("Lobby list unavailable");
        await CloseAsync(connection);
    }

    private async Task<bool> HandleDataAsync(NetConnection connection, NetIncomingMessage message)
    {
        if (!sessions.TryGetValue(connection, out var session) || message.LengthBits % 8 != 0 ||
            message.LengthBytes == 0) return false;
        // The game notifies the host before closing its UDP connection. Respect
        // this even during a save. CloseAsync also handles the later transport
        // event and will only release this session once.
        if (session.Actor is { } departing && message.DeliveryMethod == NetDeliveryMethod.ReliableOrdered &&
            LobbyProtocol.IsDeparture(message.Data.AsSpan(0, message.LengthBytes), departing.PlayerId))
        {
            connection.Disconnect("Returned to title");
            await CloseAsync(connection);
            return true;
        }
        if (settlement != null) return session.Actor != null;
        if (session.Actor is { } actor)
        {
            if (message.DeliveryMethod != NetDeliveryMethod.ReliableOrdered) return true;
            var packetData = LobbyProtocol.Unpack(message.Data.AsSpan(0, message.LengthBytes));
            if (!packetData.IsEmpty && packetData[0] == 31)
            {
                var input = ReadyInput.Read(packetData, actor.PlayerId);
                if (input == null) return true;
                if (overnight != null) await OvernightInputAsync(session, input.Name, input);
                else if (input.Name == "sleep") await SleepInputAsync(connection, session, input);
                return true;
            }
            if (overnight != null)
            {
                if (LobbyProtocol.ReadBarrier(packetData, actor.PlayerId) is string key)
                    await OvernightInputAsync(session, key);
                else if (overnight.Vote == "ready_for_save" &&
                    FarmerDelta.ReadSaveVersion(packetData, actor.PlayerId) is { } save)
                    session.Farmer.Accept(save.Host, save.Client);
                else if (actor.LocationId == "Cabin" && overnight.Barrier is null or "removeItemsFromWorld" or "mail" or "checkcompletion" &&
                    FarmerDelta.ReadFrame(packetData, actor.PlayerId, session.Farmer.Sent) is { Tile: { } landing, Scene: null or "Cabin" } incoming &&
                    WarpRequest.InBounds("Cabin", landing) && Math.Abs(landing.X - actor.Position.X) <= 1.5 &&
                    Math.Abs(landing.Y - actor.Position.Y) <= 1.5 && session.Farmer.Accept(incoming.Tick, incoming.Acknowledged))
                    session.WakeLocation = incoming;
                return true;
            }
            if (!packetData.IsEmpty && packetData[0] == 22)
            {
                if (BoatRepair.Read(packetData, actor.PlayerId) is int part)
                    await RepairBoatAsync(session, actor, part);
                return true;
            }
            if (!packetData.IsEmpty && packetData[0] == 33)
            {
                if (CenterIntro.Completed(packetData, actor.PlayerId)) await CompleteIntroAsync(actor);
                return true;
            }
            if (!packetData.IsEmpty && packetData[0] == 12 && actor.LocationId == "CommunityCenter")
            {
                if (CenterOffering.Read(packetData, actor.PlayerId) is { } offer)
                    await OfferAsync(session, offer);
                return true;
            }
            if (!packetData.IsEmpty && packetData[0] == 13)
            {
                if (session.Private is { } buyer &&
                    CarpenterTeam.Read(packetData, actor.PlayerId, buyer.WalletMode, session.PersonalWallet) is { } build)
                    return await ApplyBuildTeamAsync(connection, session, actor, buyer, build);
                if (ApplyShopMoney(connection, session, actor, packetData, out var sale, out var fare))
                {
                    if (fare != null) session.Fare = await engine.ApproveFareAsync(session.Id, actor.MovementEpoch, fare);
                    else if (actor.LocationId == "CommunityCenter") await CommitVaultAsync(session);
                    else if (sale != null) await SendRetailOrderAsync(connection, session, actor, sale);
                    else if (session.Smith != null) await TryStartSmithAsync(session, actor);
                    else if (session.Livestock != null)
                        await TryBuyAnimalAsync(session, actor);
                    else if (session.Construction is { Grant: 0 } order)
                        await TryUpgradeAsync(session, actor, order);
                    return true;
                }
                if (GiftDelta.Read(packetData, actor.PlayerId) is { } gift)
                    await GiftInputAsync(connection, session, actor, gift);
                return true;
            }
            if (!packetData.IsEmpty && packetData[0] == 10)
            {
                if (ChatInput.Read(packetData, actor.PlayerId) is { } chat)
                {
                    if (LobbyProtocol.PlayerGuide(actor, chat) is { } guide)
                    {
                        Send(connection, LobbyProtocol.Notice(actor.PlayerId, guide));
                        return true;
                    }
                    if (LobbyProtocol.DayGuide(chat, session.Date, session.Conditions) is { } day)
                    {
                        Send(connection, LobbyProtocol.Notice(actor.PlayerId, day));
                        return true;
                    }
                    if (chat.Recipient == 0 && chat.Text.Equals("!me", StringComparison.OrdinalIgnoreCase))
                    {
                        if (await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is { } self)
                            Send(connection, LobbyProtocol.Notice(actor.PlayerId, LobbyProtocol.PersonalStats(self, chat.Language == "zh")));
                        return true;
                    }
                    if (await ApplyFriendQueryAsync(connection, session, actor, chat)) return true;
                    if (await ApplyMailChatAsync(connection, session, actor, chat)) return true;
                    if (await ApplyTaskChatAsync(connection, session, actor, chat)) return true;
                    if (await ApplyEncounterChatAsync(connection, session, actor, chat)) return true;
                    if (await ApplySmithChatAsync(connection, session, actor, chat)) return true;
                    if (await ApplyRanchChatAsync(connection, session, actor, chat)) return true;
                    if (await ApplyProductionChatAsync(connection, session, actor, chat)) return true;
                    if (await ApplyShopChatAsync(connection, session, actor, chat)) return true;
                    long? target = chat.Recipient == 0 ? null : chat.Recipient;
                    await engine.ExecuteAsync(new SendChat(session.Id, ++session.ChatSequence,
                        target == null ? ChatScope.Team : ChatScope.Private, chat.Text, target)
                        { Language = chat.Language });
                }
                return true;
            }
            if (!packetData.IsEmpty && packetData[0] == 5)
            {
                var warp = WarpRequest.ReadEnvelope(packetData, actor.PlayerId);
                return warp != null && await WarpAsync(connection, session, actor, warp);
            }
            if (!packetData.IsEmpty && packetData[0] == 32)
            {
                if (session.Drag != null || session.Private == null ||
                    ChestHit.Read(packetData, actor.PlayerId, actor.LocationId) is not { } hit ||
                    !session.Farm.Chests.TryGet((actor.LocationId, hit.Tile), out var chest)) return true;
                var destination = HitChest.PushTarget(actor.Position, hit.Tile);
                await engine.ExecuteAsync(new HitChest(session.Id, chest.State.Id, chest.State.Version,
                    actor.MovementEpoch, LobbyProtocol.SlotCount(session.Private.Backpack))
                {
                    AllowPush = !session.Farm.Blocked(actor.LocationId, destination)
                });
                session.CorrectPlayer = true;
                return await SyncChestsAsync(connection, session, actor);
            }
            if (!packetData.IsEmpty && packetData[0] == 6)
            {
                if (ConstructionSite.Read(packetData, actor.PlayerId) is { } proposal)
                    return await ApplyBuildSiteAsync(connection, session, actor, proposal);
                if (session.Construction is { Grant: > 0 } && actor.LocationId == "ScienceHouse" &&
                    ConstructionSite.OtherPlacement(packetData, actor.PlayerId) is { } other &&
                    session.Farm.Clock.Accept(other.Client, other.Host))
                {
                    session.CorrectPlayer = true;
                    return await engine.GetActiveMapsAsync(session.Id, actor.PlayerId) is { } placementSnapshot &&
                        await ReplaceFarmAsync(connection, session, actor, placementSnapshot, false);
                }
                if (UpgradeProposal.Read(packetData, actor.PlayerId) is { } upgrade)
                    return await ApplyUpgradeAsync(connection, session, actor, upgrade);
                if (RanchDoorDelta.Read(packetData, actor.PlayerId) is { } door)
                    return await ApplyAnimalDoorAsync(connection, session, actor, door);
                if (AnimalPurchase.Read(packetData, actor.PlayerId) is { } animalOrder)
                    return await ApplyLivestockOrderAsync(connection, session, actor, animalOrder);
                if (RanchItemDelta.Read(packetData, actor.PlayerId) is { } item)
                    return item.Edit switch
                    {
                        NetEdit.Remove => await ApplyRanchPickupAsync(connection, session, actor, item),
                        NetEdit.Update => await ApplyIncubatorAsync(connection, session, actor, item),
                        _ => await ApplyTroughAsync(connection, session, actor, item)
                    };
                if (RanchCareDelta.Read(packetData, actor.PlayerId) is { } care)
                    return await ApplyAnimalCareAsync(connection, session, actor, care);
                if (actor.LocationId == "CommunityCenter" && CenterLock.Read(packetData, actor.PlayerId) is { } action)
                    return HandleNoteLock(connection, session, actor, action);
                // Object removals, encounter updates and debris share
                // the active MineShaft root and its per-viewer clock.
                if (actor.LocationId is not ("Farm" or "Cabin") &&
                    session.Outdoors.TryGetValue(actor.LocationId, out var outside) &&
                    FarmObjectDelta.ReadOutdoor(packetData, actor.PlayerId, actor.LocationId) is { } pickup &&
                    outside.Forage.TryGet(pickup.Tile, out var found))
                    return await ApplyForageAsync(connection, session, actor, outside, pickup, found);
                if (MineSite.At(actor.LocationId) is { } site)
                {
                    if (MineVeinDelta.Read(packetData, actor.PlayerId, site) is { } swing)
                        return await ApplySwingAsync(connection, session, actor, site, swing);
                    if (LobbyProtocol.ReadMineDrop(packetData, actor.PlayerId, site.LocationId) is { } mineDrop)
                        return await ApplyMineDropAsync(connection, session, actor, mineDrop);
                    if (MineAttackDelta.Read(packetData, actor.PlayerId, site.LocationId, LobbyProtocol.MineKey(site)) is { } impact)
                        return await MineInputAsync(connection, session, actor, site, impact);
                    return true;
                }
                if (actor.LocationId == "Farm")
                {
                    var shipment = ShippingDelta.Read(packetData, actor.PlayerId, out var prediction);
                    if (prediction is { } version)
                        return await ApplyShippingAsync(connection, session, actor, version, shipment);
                }
                if (actor.LocationId == "Greenhouse" &&
                    LocationDelta.ReadBatch(packetData, actor.PlayerId, actor.LocationId) is { } indoor)
                    return await ApplySoilAsync(connection, session, actor, indoor);
                if (actor.LocationId is not ("Farm" or "Cabin")) return true;
                var scene = session.Farm.Scene(actor.LocationId);
                if (DropDelta.Read(packetData, actor.PlayerId, scene) is { } drop)
                    return await ApplyDropAsync(connection, session, actor, drop);
                if (FarmObjectDelta.Read(packetData, actor.PlayerId, scene) is { } obj)
                {
                    if (actor.LocationId == "Farm" && obj.Action == ObjectAction.Remove &&
                        session.Farm.Forage.TryGet(obj.Tile, out var pile))
                        return await ApplyForageAsync(connection, session, actor, session.Farm, obj, pile);
                    if (obj.Action != ObjectAction.Remove || session.Farm.Objects.TryGet((actor.LocationId, obj.Tile), out _))
                        return await ApplyObjectAsync(connection, session, actor, obj);
                }
                if (ChestDelta.Read(packetData, actor.PlayerId, scene) is { } chest)
                    return await ApplyChestAsync(connection, session, actor, chest);
                if (actor.LocationId == "Farm" && GrassStarterDelta.Read(packetData, actor.PlayerId) is { } grass)
                    return await ApplyGrassStarterAsync(connection, session, actor, grass);
                // A removal alone has the same wire shape for grass and soil.
                // Only claim an edit addressed to a known grass reference.
                if (actor.LocationId == "Farm" && GrassSweepDelta.Read(packetData, actor.PlayerId) is { } sweep &&
                    sweep.Cuts.Any(c => session.Farm.Grass.TryGet(c.Tile, out _)))
                    return await ApplyGrassSweepAsync(connection, session, actor, sweep);
                if (actor.LocationId == "Farm" && OrchardDelta.Read(packetData, actor.PlayerId) is { } orchard)
                    return await ApplyOrchardAsync(connection, session, actor, orchard);
                var soil = LocationDelta.ReadBatch(packetData, actor.PlayerId);
                if (soil != null && actor.LocationId == "Farm")
                    return await ApplySoilAsync(connection, session, actor, soil);
                return true;
            }
            var delta = FarmerDelta.ReadFrame(packetData, actor.PlayerId, session.Farmer.Sent);
            if (delta == null || delta.Scene != null && delta.Scene != actor.LocationId ||
                !session.Farmer.Accept(delta.Tick, delta.Acknowledged)) return true;
            if (delta.SawScroll || delta.LearnedScript) await ProjectSignalAsync(connection, session, actor, delta);
            // The client may send the placeholder before loading the MineShaft.
            // Keep the authoritative landing and any bundled tool/scene fields.
            if (session.AwaitingMineLanding && delta.Tile is { } mineTile)
            {
                if (mineTile == new Position(6, 6.25)) delta = delta with { Tile = null };
                else session.AwaitingMineLanding = false;
            }
            if (delta.Tile is { } hidden && HiddenBusSprite(actor, hidden))
                delta = delta with { Tile = null };
            // Ignore the stock bus camera's moving sprite (and the temporary
            // warp target) until the passenger actually steps off the vehicle.
            if (session.ArrivalUntil != 0 && delta.Tile is { } transit)
            {
                if (Environment.TickCount64 < session.ArrivalUntil &&
                    (Math.Abs(transit.X - actor.Position.X) > 1.5 || Math.Abs(transit.Y - actor.Position.Y) > 1.5))
                    delta = delta with { Tile = null };
                else session.ArrivalUntil = 0;
            }
            if (session.RestoringUntil != 0 && delta.Tile is { } arrival)
            {
                if (Environment.TickCount64 < session.RestoringUntil &&
                    (Math.Abs(arrival.X - actor.Position.X) > 0.75 || Math.Abs(arrival.Y - actor.Position.Y) > 0.75))
                    return session.Farmer.Send(tick => Send(connection, LobbyProtocol.PositionCorrection(actor,
                        new(session.Farmer.Received ?? 0, tick))));
                session.RestoringUntil = 0;
            }
            if (delta.Emote is { } cue)
                await engine.ExecuteAsync(new SendEmote(session.Id, delta.Tick, actor.MovementEpoch, cue));
            if (delta.InBed == false && sleep?.Waiting.Contains(session.Id) == true)
                await SleepInputAsync(connection, session, new("sleep", ReadyOperation.Cancel));
            // One Farmer root can carry independent movement and inventory edits.
            // A rejected layout corrects the bag, without dropping a valid step.
            await ApplyPrivateInputAsync(connection, session, actor, delta);
            if (delta.Tile == null && delta.Facing == null) return true;
            var tile = delta.Tile ?? actor.Position;
            var facing = delta.Facing ?? actor.Facing;
            if (!WarpRequest.InBounds(actor.LocationId, tile) ||
                Math.Abs(tile.X - actor.Position.X) > 4 || Math.Abs(tile.Y - actor.Position.Y) > 4)
            {
                session.CorrectPosition = true;
                return true;
            }
            var move = new ApplyPlayerMovement(session.Id, tile, facing, delta.Tick, actor.MovementEpoch);
            var outcome = await engine.ExecuteAsync(move);
            if (outcome.Kind == ResultKind.Rejected)
            {
                if (outcome.Error is ErrorCode.PositionBlocked or ErrorCode.InvalidPayload) session.CorrectPosition = true;
                return true;
            }
            // A valid step or a warp in this drain supersedes a pending correction.
            if (delta.Tile != null) session.CorrectPosition = false;
            var updated = actor with { Position = tile, Facing = facing, LastMovementSequence = delta.Tick };
            session.Actor = updated;
            if (outcome.Kind == ResultKind.Applied)
            {
                if (session.Contact != null && MineSite.At(updated.LocationId) is { } contactSite)
                {
                    if (!await ApplyMineContactAsync(connection, session, updated, contactSite)) return false;
                    if (session.Actor?.MovementEpoch != updated.MovementEpoch) return true;
                }
                await CollectNearbyAsync(session, actor, updated);
                foreach (var (target, viewerSession) in sessions)
                {
                    if (viewerSession.Actor?.LocationId != actor.LocationId ||
                        !viewerSession.Peers.TryGetValue(actor.PlayerId, out var clock)) continue;
                    clock.Send(tick => Send(target, LobbyProtocol.PeerMovement(updated, tick)));
                }
            }
            return true;
        }
        if (message.DeliveryMethod != NetDeliveryMethod.ReliableOrdered) return false;
        if (overnight != null) return false;
        var packet = LobbyProtocol.Unpack(message.Data.AsSpan(0, message.LengthBytes));
        if (packet is [PlayerIntroduction.ModContext, ..])
        {
            if (session.ContextPlayerId.HasValue) return false;
            session.ContextPlayerId = PlayerIntroduction.ReadContext(packet, session.Offer);
            return session.ContextPlayerId.HasValue;
        }
        var player = PlayerIntroduction.ReadUnpacked(packet, session.Offer);
        if (player == null || session.ContextPlayerId is long expected && player.Id != expected) return false;
        var result = await engine.ExecuteAsync(new ReservePlayer(session.Id, player.Id, player.ProfileVersion));
        if (result.Kind != ResultKind.Applied)
        {
            // Lidgren sends the disconnect reason once over UDP. For a valid
            // offer lost to another player, queue one extra notice via Deny.
            // HandleAsync still disconnects and releases the session exactly once.
            if (result.Error == ErrorCode.RoleUnavailable) connection.Deny(UnavailableRole);
            return false;
        }

        Console.WriteLine($"Lobby {session.Id} reserved farmhand {player.Id}");
        var snapshot = await engine.GetEntryMapsAsync(session.Id, player.Id);
        if (snapshot == null || snapshot.State.Calendar.DayId != session.Offer.Calendar.DayId ||
            snapshot.State.Health != player.Health || snapshot.State.MaxHealth != player.MaxHealth) return false;
        if (player.Resume != LobbySnapshot.Resume(snapshot.ResumeLocationId, snapshot.State.ResumePosition, snapshot.State.Calendar))
            return false;
        foreach (var location in snapshot.StaticLocations.Where(l => ClientMap.Supported.ContainsKey(l.Id)))
            session.Destinations.Add(location.Id, location);
        InstallRanchRooms(session, snapshot);
        if (!session.Destinations.ContainsKey(snapshot.ResumeLocationId)) return false;
        var scenes = LobbyProtocol.IntroduceLocations(snapshot, encounter.Health).ToArray();
        if (scenes.Length == 0) return false;
        var join = new JoinPlayer(session.Id, player.Id) { ExpectedRevision = snapshot.Revision };
        if ((await engine.ExecuteAsync(join)).Kind != ResultKind.Applied) return false;

        // The internal JoinBaseline has no wire representation. Its viewer must match the reservation.
        var outbound = await engine.DrainOutboundAsync(session.Id);
        var baseline = outbound.Select(m => m.Payload).OfType<JoinBaseline>().SingleOrDefault();
        var viewer = baseline?.OnlinePlayers.SingleOrDefault(p => p.PlayerId == player.Id);
        if (baseline?.World.ViewerId != player.Id || viewer == null) return false;
        session.WorldMineDepth = baseline.World.Players.Max(p => p.Mine.ConnectedDepth);
        var owner = PrivatePlayerState.FromBaseline(baseline);
        var introduction = LobbyProtocol.IntroduceServer(snapshot, session.WorldMineDepth, owner);
        foreach (var frame in scenes.Append(introduction))
            if (!Send(connection, frame)) return false;
        session.Actor = viewer;
        if (sleep != null) ClearSleep();
        session.Conditions = snapshot.State.Conditions;
        session.Date = snapshot.State.Calendar;
        session.WorldId = snapshot.WorldId;
        session.Stock.Install(snapshot.State);
        session.Farm.Reset(snapshot);
        if (!Ranch.FarmRoot(viewer.LocationId))
        {
            var outside = new OutdoorSync(viewer.LocationId);
            outside.InstallForage(snapshot);
            session.Outdoors.Add(viewer.LocationId, outside);
            if (viewer.LocationId != "CommunityCenter") BindOutdoorRoot(session, snapshot);
        }
        if (!SyncPrivate(connection, session, owner, refresh: true)) return false;
        // A role can be released by the engine before the transport notices a ban.
        // Remove the old root before introducing the same ID from a new session.
        foreach (var (target, other) in sessions.ToArray())
        {
            if (target == connection || other.Actor == null) continue;
            var current = baseline.OnlinePlayers.SingleOrDefault(p => p.SessionId == other.Id);
            if (current == null)
            {
                target.Disconnect("Session closed");
                await CloseAsync(target);
            }
        }
        if (!JoinScene(connection, session, viewer)) return false;
        // Before the host arrives the client can only construct a generic
        // center. Install its typed root now, without starting another warp.
        if (viewer.LocationId == "CommunityCenter" &&
            !ReplaceOutdoorMap(connection, session, snapshot, activate: false)) return false;
        Console.WriteLine($"Introduced player {player.Id} with {scenes.Length} scenes from revision {snapshot.Revision}");
        return true;
    }

    private bool JoinScene(NetConnection connection, PeerSession session, OnlinePlayer actor)
    {
        if (!WarpRequest.InBounds(actor.LocationId, actor.Position)) return true;
        var profile = session.Offer.Players.Single(p => p.Id == actor.PlayerId);
        foreach (var (target, other) in sessions)
        {
            if (target == connection || other.Actor is not { } peerActor ||
                !WarpRequest.InBounds(peerActor.LocationId, peerActor.Position)) continue;
            // All participants need a named farmer root for team chat and night
            // barriers, even if their first meeting is on different maps. Once
            // introduced, an off-map viewer only needs the departure update.
            if (peerActor.LocationId != actor.LocationId && session.Peers.ContainsKey(peerActor.PlayerId))
            {
                SyncActor(target, other, profile, actor, session.Look);
                continue;
            }
            var peerProfile = other.Offer.Players.Single(p => p.Id == peerActor.PlayerId);
            if (!SyncActor(connection, session, peerProfile, peerActor, other.Look)) return false;
            SyncActor(target, other, profile, actor, session.Look);
        }
        return true;
    }

    private async Task<bool> WarpAsync(NetConnection connection, PeerSession session, OnlinePlayer actor, WarpRequest warp)
    {
        // 1.6.15 aligns the 32px farmer sprite 16 world pixels below the requested tile.
        // The shared base cabin always places arrivals at its door.
        bool ladderOpen = MineSite.At(actor.LocationId) is { HasNext: true } floor &&
            MineSite.At(warp.Location)?.Floor == floor.Floor + 1 &&
            (floor.RestFloor || (await engine.GetActiveMapsAsync(session.Id, actor.PlayerId))?.State.MineTargetHealth == 0);
        if (!MineRoute(actor, ref warp, ladderOpen, session.WorldMineDepth))
            return await RestoreSceneAsync(connection, session, actor, "Use the mine ladder / 请在矿梯旁操作");
        var landing = warp.Location == "Cabin" ? FarmScene.Landing : new Position(warp.Tile.X, warp.Tile.Y + 0.25);
        if (!WarpRequest.InBounds(warp.Location, warp.Tile) ||
            !session.Destinations.TryGetValue(warp.Location, out var destination) || !destination.Contains(landing))
            return await RestoreSceneAsync(connection, session, actor);
        if (intro is { } request && request.Session == session.Id && actor.LocationId == "Town" &&
            actor.MovementEpoch == request.Epoch && request.Expires > Environment.TickCount64)
        {
            // Event-only camera transitions must never move a saved player
            // inside the locked building, or change the completion epoch.
            if (warp is { Location: "CommunityCenter", Tile: { X: 0, Y: 0 }, NeedsMap: true, Facing: 0 })
                return await ShowIntroInteriorAsync(connection, actor, destination, request);
            if (request.Interior && warp is { Location: "Town", Tile: { X: 31, Y: 11 }, NeedsMap: false, Facing: 2 })
                return true;
        }
        var command = new ChangePlayerLocation(session.Id, warp.Location, landing, warp.Facing, actor.MovementEpoch);
        var farm = ClientMap.Supported["Farm"];
        // The first sailing includes a local warp back to the ticket machine
        // before the journey animation. Carry only the original, unexpired
        // intent across that transition. Never start a fresh timer here.
        var approval = session.Fare;
        bool transfer = actor.LocationId == "BoatTunnel" &&
            warp is { Location: "BoatTunnel", Tile: { X: 4, Y: 10 } } &&
            approval?.Matches(session.Id, actor.MovementEpoch, session.Date.DayId, PassengerRoute.Ferry) == true;
        var passenger = BoardPassenger(session, actor, warp);
        var (result, actual) = passenger == null
            ? await engine.WarpWithFarmFallbackAsync(command, farm.Width, farm.Height)
            : (await engine.RideAsync(session.Id, actor.MovementEpoch, passenger,
                passenger.Fare > 0 ? approval : null), passenger.Landing);
        if (result.Kind == ResultKind.Rejected)
        {
            string? message = (result.Error, warp.Location) switch
            {
                (ErrorCode.MissingPrerequisite, "Greenhouse") => "Restore the pantry / 需要先修复茶水间",
                (ErrorCode.MissingPrerequisite, "CommunityCenter") => "Community Center is locked / 社区中心尚未开放",
                (ErrorCode.MissingPrerequisite, "Desert") => "Desert bus needs repairs / 前往沙漠的巴士尚未修复",
                (ErrorCode.MissingPrerequisite, "IslandSouth") => "Island ferry unavailable / 姜岛航线尚未开通或已停航",
                (ErrorCode.AccessDenied, "CommunityCenter") => "Enter from Town / 请从城镇进入社区中心",
                (ErrorCode.AccessDenied, "Desert") => "Ticket required. Buy a bus ticket at the stop / 请在车站购票乘车",
                (ErrorCode.AccessDenied, "IslandSouth") =>
                    "Ticket required. Buy a ferry ticket at the dock / 请在船坞购票乘船",
                _ => null
            };
            return await RestoreSceneAsync(connection, session, actor, message);
        }
        if (passenger != null) checkpoints?.Request("passenger trip");
        var moved = actor with { LocationId = warp.Location, Position = actual, Facing = passenger?.Facing ?? warp.Facing,
            MovementEpoch = actor.MovementEpoch + (result.Kind == ResultKind.Applied ? 1 : 0) };
        if (transfer) session.Fare = approval;
        session.ArrivalUntil = passenger == PassengerRoute.Bus || passenger == PassengerRoute.BusReturn
            ? Environment.TickCount64 + 20_000 : 0;
        session.RestoringUntil = 0;
        ReleaseNote(session);
        session.Note = new();
        session.Actor = moved;
        session.CorrectPosition = false;
        if (moved.MovementEpoch != actor.MovementEpoch) session.CancelPendingItems();
        var mine = MineSite.At(moved.LocationId);
        session.AwaitingMineLanding = mine != null;
        if (mine != null && (await engine.VisitMineFloorAsync(session.Id, moved.MovementEpoch, mine)).Kind == ResultKind.Applied)
            checkpoints?.Request("mine depth");
        session.Contact = null;
        if (warp.NeedsMap || !Ranch.FarmRoot(warp.Location))
        {
            var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
            if (maps == null || maps.ResumeLocationId != warp.Location) return false;
            if (Ranch.FarmRoot(warp.Location))
            {
                if (!await ReplaceFarmAsync(connection, session, moved, maps, activate: true)) return false;
            }
            // A cached center may have missed room completions and releases
            // while away. Refresh its root even when the client knows the map.
            else if (!warp.NeedsMap && mine == null && warp.Location is not ("CommunityCenter" or "Greenhouse") &&
                     session.Outdoors.TryGetValue(warp.Location, out var cached))
            {
                if (!SyncForage(connection, cached, maps) || !SyncResident(connection, session, moved.LocationId) ||
                    warp.Location == "Mine" && !SyncEncounter(connection, session))
                    return false;
            }
            else if (!ReplaceOutdoorMap(connection, session, maps, activate: warp.NeedsMap)) return false;
        }
        if (LobbyProtocol.Region(actor.LocationId) != LobbyProtocol.Region(moved.LocationId) &&
            !SendWeather(connection, session, moved.LocationId)) return false;
        if (actual != landing && !session.Farmer.Send(tick => Send(connection,
            LobbyProtocol.PositionCorrection(moved, new(session.Farmer.Received ?? 0, tick))))) return false;
        Console.WriteLine($"Player {actor.PlayerId}: {actor.LocationId} -> {moved.LocationId} ({actual.X}, {actual.Y})");
        return JoinScene(connection, session, moved) && await OfferIntroAsync(connection, actor, moved);
    }

    // An ignored map request leaves vanilla clients waiting behind a black screen.
    // Finish the pending load on the last known scene, then repair predicted movement.
    private async Task<bool> RestoreSceneAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        string? message = null, bool relocate = false)
    {
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        if (maps == null || maps.ResumeLocationId != actor.LocationId) return false;
        ReleaseNote(session);
        session.Note = new();
        session.Fare = null;
        session.Contact = null;
        session.CancelPendingItems();
        if (Ranch.FarmRoot(actor.LocationId))
        {
            if (!await ReplaceFarmAsync(connection, session, actor, maps, activate: true)) return false;
        }
        else if (!ReplaceOutdoorMap(connection, session, maps, activate: true)) return false;
        session.CorrectPosition = false;
        if (!session.Farmer.Send(tick => Send(connection, LobbyProtocol.PositionCorrection(actor,
                new(session.Farmer.Received ?? 0, tick), location: relocate)))) return false;
        session.RestoringUntil = Environment.TickCount64 + 2500;
        Console.WriteLine($"Player {actor.PlayerId}: restored {actor.LocationId}");
        return Send(connection, LobbyProtocol.Notice(actor.PlayerId, message ?? "Location unavailable / 此地点暂未开放"));
    }

    private bool Send(NetConnection target, byte[] frame)
    {
        var packet = peer.CreateMessage();
        packet.Write(frame);
        if (peer.SendMessage(packet, target, NetDeliveryMethod.ReliableOrdered)
            is NetSendResult.Sent or NetSendResult.Queued) return true;
        target.Disconnect("Peer synchronization failed");
        return false;
    }

    private bool SyncActor(NetConnection target, PeerSession viewer, FarmhandPreview profile, OnlinePlayer actor, PublicLoadout? look)
    {
        var visible = viewer.Actor?.LocationId == actor.LocationId ? look : null;
        if (viewer.Peers.TryGetValue(actor.PlayerId, out var view))
            return view.Send(tick => Send(target, LobbyProtocol.PeerMovement(actor, tick, true, view.Look, visible)), visible);
        if (!Send(target, LobbyProtocol.IntroducePeer(profile, actor, visible))) return false;
        viewer.Peers[actor.PlayerId] = new(visible ?? PublicLoadout.Empty);
        return true;
    }

    private async Task CloseAsync(NetConnection connection)
    {
        if (!sessions.Remove(connection, out var session)) return;
        ReleaseNote(session);
        if (intro?.Session == session.Id) intro = null;
        if (session.Actor is { } departing && peer.Status == NetPeerStatus.Running)
        {
            foreach (var (target, viewer) in sessions)
                if (viewer.Peers.Remove(departing.PlayerId))
                    Send(target, LobbyProtocol.PeerLeft(departing.PlayerId));
        }
        var id = session.Id;
        await engine.ExecuteAsync(new LeavePlayer(id, "lobby closed"));
        if (peer.Status == NetPeerStatus.Running) await ExpireGiftsAsync();
        if (session.Actor != null && peer.Status == NetPeerStatus.Running && sessions.Values.All(s => s.Actor == null))
            checkpoints?.Request();
        if (session.Actor != null && sleep != null) ClearSleep();
        if (overnight is { } round && round.Includes(id))
        {
            round.Remove(id);
            await ContinueOvernightAsync(round);
        }
        Console.WriteLine($"Lobby {id} closed");
    }
}
