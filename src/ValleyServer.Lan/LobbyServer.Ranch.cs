using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task<bool> ApplyRanchChatAsync(NetConnection connection, PeerSession session, OnlinePlayer actor, ChatInput chat)
    {
        if (chat.Recipient != 0 || !chat.Text.StartsWith('!')) return false;
        string[] args = chat.Text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string verb = args[0];
        if (verb is "!animals" or "!animal" or "!pet" or "!feed" or "!collect" or "!door")
            return await ApplyHerdChatAsync(connection, session, actor, args);
        if (verb is not ("!build" or "!upgrade" or "!ranch")) return false;
        if (await engine.GetActiveMapsAsync(session.Id, actor.PlayerId) is not { } maps) return true;
        if (verb == "!ranch")
        {
            if (maps.Ranches.Length == 0) return Reply("Visit the carpenter. !build coop X Y or !build barn X Y");
            foreach (var house in maps.Ranches)
                Reply($"{house.Kind} ({house.Origin.X},{house.Origin.Y}) level {house.Level}, capacity {house.Capacity}" +
                    (house.Project is { } p ? $", ready in {p.DaysLeft} night(s)" : ""));
            return true;
        }
        if (!CanExchange(session) || session.Sale != null || session.Construction != null ||
            await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is not { } owner)
            return Reply("Finish your current transaction first.");
        if (args.Length != (verb == "!build" ? 4 : 3) || !Number(args[^2], out int x) || !Number(args[^1], out int y))
            return Reply("Use !build coop X Y, !build barn X Y or !upgrade X Y at the carpenter.");
        var origin = new Position(x, y);
        if (verb == "!build" && args[1] is not ("coop" or "barn")) return Reply("Choose coop or barn.");
        BuildingKind? kind = verb != "!build" ? null : args[1] == "coop" ? BuildingKind.Coop : BuildingKind.LivestockBarn;
        var result = await OrderConstructionAsync(session, actor, maps, owner, origin, kind);
        if (result.Error == ErrorCode.PositionBlocked) return Reply("That site is blocked.");
        if (result.Error == ErrorCode.InvalidLocation) return Reply("No building there. Use !ranch for coordinates.");
        if (result.Kind != ResultKind.Applied) return Reply($"Construction declined. {result.Error}");
        return Reply($"Construction started at {x} {y}. Use !ranch to check progress.");

        bool Reply(string message)
        {
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, message));
            return true;
        }
    }

    private async Task<CommandResult> OrderConstructionAsync(PeerSession session, OnlinePlayer actor,
        EntryMapSnapshot maps, PrivatePlayerState owner, Position origin, BuildingKind? kind)
    {
        int slots = LobbyProtocol.SlotCount(owner.Backpack);
        ServerCommand order;
        if (kind.HasValue)
        {
            var draft = new BuildingState(Guid.Empty, kind.Value, origin, 0, 0, null);
            if (draft.Site().Any(p => session.Farm.Blocked("Farm", p) ||
                maps.Ranches.Any(other => other.Site().Contains(p)))) return new(ResultKind.Rejected, ErrorCode.PositionBlocked);
            order = new StartBuildingConstruction(session.Id, kind.Value, origin, actor.MovementEpoch, maps.WalletVersion)
                { ExpectedBackpackVersion = owner.Backpack.Version, VisibleSlots = slots };
        }
        else
        {
            var house = maps.Ranches.FirstOrDefault(b => b.Origin == origin);
            if (house == null) return new(ResultKind.Rejected, ErrorCode.InvalidLocation);
            order = new UpgradeBuilding(session.Id, house.Id, house.Version, actor.MovementEpoch, maps.WalletVersion)
                { ExpectedBackpackVersion = owner.Backpack.Version, VisibleSlots = slots };
        }
        var result = await engine.ExecuteAsync(order);
        if (result.Kind == ResultKind.Applied) checkpoints?.Request("ranch construction");
        return result;
    }

    private async Task<bool> ApplyAnimalDoorAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        RanchDoorDelta input)
    {
        var farm = session.Farm;
        var target = input.Target;
        if (!farm.Houses.TryGet(target.Home, out var seen) || target.Creation != seen.Creation ||
            !farm.Clock.Accept(target.Clock.Client, target.Clock.Host)) return true;
        if (actor.LocationId == "Farm" && target.Clock.Host >= seen.LastSent &&
            (await engine.ExecuteAsync(new SetAnimalDoor(session.Id, target.Home, seen.Revision,
                actor.MovementEpoch, input.Open))).Kind == ResultKind.Applied)
        {
            checkpoints?.Request("animal door");
            return true;
        }
        // Even rejected clicks change the sender's local door. Repair just
        // that prediction without detaching anybody's current interior.
        return farm.Clock.Send(tick => Send(source, LobbyProtocol.DoorEdit(seen.State,
            new(tick, target.Clock.Client), seen.Creation)));
    }

    private static void InstallRanchRooms(PeerSession session, EntryMapSnapshot maps)
    {
        foreach (var old in session.Destinations.Keys.Where(Ranch.IsRoom).ToArray()) session.Destinations.Remove(old);
        foreach (var house in maps.Ranches)
            if (house.RoomId is { } name)
            {
                var (width, height) = Ranch.RoomSize(house.Kind, house.Level);
                session.Destinations.Add(name, new(name, width, height, false, house.Id) { BuildingId = house.Id });
            }
    }

    private bool SyncRanches(NetConnection target, PeerSession session, EntryMapSnapshot maps)
    {
        var farm = session.Farm;
        InstallRanchRooms(session, maps);
        foreach (var (id, old) in farm.Houses.Entries.ToArray())
        {
            var next = maps.Ranches.FirstOrDefault(b => b.Id == id);
            if (next != null && (next.Version == old.Revision ||
                next == (old.State with { Version = next.Version, AnimalDoorOpen = next.AnimalDoorOpen }) ||
                next.Level > 0 && next == (old.State with { Version = next.Version, Project = next.Project }))) continue;
            if (!farm.Clock.Send(tick => Send(target, LobbyProtocol.HouseEdit(old.State, maps,
                NetEdit.Remove, new(tick, farm.Clock.Received ?? 0), old.Creation)))) return false;
            farm.Houses.Forget(id, old.Creation);
            foreach (var entry in farm.RoomItems.Entries.Where(e => e.Key.Home == id).ToArray())
                farm.RoomItems.Forget(entry.Key, entry.Value.Creation);
            foreach (var resident in farm.Herd.Entries.Where(e => e.Value.State.HomeId == id).ToArray())
            {
                if (farm.Pasture.TryGetValue(resident.Key, out var tile) &&
                    !farm.Clock.Send(tick => Send(target, LobbyProtocol.PastureEdit(resident.Value.State, tile,
                        NetEdit.Remove, new(tick, farm.Clock.Received ?? 0), resident.Value.Creation)))) return false;
                farm.Pasture.Remove(resident.Key);
                farm.Herd.Forget(resident.Key, resident.Value.Creation);
            }
        }
        foreach (var house in maps.Ranches)
        {
            bool added = !farm.Houses.TryGet(house.Id, out var before);
            bool upgrade = !added && before.State.Project != house.Project;
            if (!farm.Houses.Publish(farm.Clock, house.Id, house.Version, house, (edit, tick, creation) =>
                Send(target, edit != NetEdit.Update
                    ? LobbyProtocol.HouseEdit(house, maps, edit, new(tick, farm.Clock.Received ?? 0), creation)
                    : upgrade ? LobbyProtocol.UpgradeEdit(house, new(tick, farm.Clock.Received ?? 0), creation)
                    : LobbyProtocol.DoorEdit(house, new(tick, farm.Clock.Received ?? 0), creation))))
                return false;
            if (added)
                foreach (var animal in maps.Herd.Where(a => a.HomeId == house.Id))
                {
                    if (!maps.Pasture.ContainsKey(animal.Id)) farm.Herd.Remember(animal.Id, default, animal.Version, animal);
                    foreach (var item in RanchItem.For(animal)) farm.RoomItems.Remember(item.Key, default, 1, item);
                }
        }
        return SyncHerd(target, farm, maps) && SyncGrass(target, farm, maps) && SyncRanchItems(target, farm, maps);
    }
}
