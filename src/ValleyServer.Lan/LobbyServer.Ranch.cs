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
        if (verb == "!name")
        {
            var fields = chat.Text.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return await ApplyHerdChatAsync(connection, session, actor,
                fields.Length == 3 ? [verb, args[1], fields[2]] : [verb]);
        }
        if (verb is "!animals" or "!animal" or "!pet" or "!feed" or "!collect" or "!door" or "!breed" or "!incubate")
            return await ApplyHerdChatAsync(connection, session, actor, args);
        if (verb is not ("!build" or "!upgrade" or "!ranch")) return false;
        if (await engine.GetActiveMapsAsync(session.Id, actor.PlayerId) is not { } maps) return true;
        if (verb == "!ranch" && args.Length == 1)
        {
            if (maps.Ranches.Length == 0) return Reply("Visit the carpenter. !build coop X Y · !build barn X Y · !build well X Y");
            foreach (var house in maps.Ranches)
                Reply($"{house.Kind} ({house.Origin.X},{house.Origin.Y})" +
                    (house.IsRanch ? $" level {house.Level}, capacity {house.Capacity}" : house.SuppliesWater ? " · ready / 可取水" : "") +
                    (house.Project is { } p ? $", ready in {p.DaysLeft} night(s)" : ""));
            return true;
        }
        if (!CanExchange(session) || session.Sale != null || session.Construction != null ||
            session.Livestock != null || session.Smith != null ||
            await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is not { } owner)
            return Reply("Finish your current transaction first.");
        if (verb == "!ranch") return Reply(await EditRanchAsync(session, actor, maps, args));
        if (args.Length != (verb == "!build" ? 4 : 3) || !Number(args[^2], out int x) || !Number(args[^1], out int y))
            return Reply("Use !build coop X Y, !build barn X Y, !build well X Y or !upgrade X Y at the carpenter.");
        var origin = new Position(x, y);
        BuildingKind? kind = verb == "!build" ? args[1] switch
        {
            "coop" => BuildingKind.Coop,
            "barn" => BuildingKind.LivestockBarn,
            "well" => BuildingKind.Well,
            _ => null
        } : null;
        if (verb == "!build" && kind == null) return Reply("Choose coop, barn or well.");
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

    private sealed record Demolition(Guid Building, long Version, long Epoch, long Day, long Started, string Code);

    private async Task<string> EditRanchAsync(PeerSession session, OnlinePlayer actor, EntryMapSnapshot maps, string[] args)
    {
        const string help = "By the building / 在建筑旁 · !ranch move X Y NEW_X NEW_Y · !ranch demolish X Y";
        const string expired = "Invalid confirmation / 确认已失效 · !ranch demolish X Y";
        var pending = session.PendingRemoval;
        session.PendingRemoval = null;
        bool move = args[1] == "move";
        if ((move ? args.Length != 6 : args[1] != "demolish" || args.Length is not (4 or 5)) ||
            !Number(args[2], out int x) || !Number(args[3], out int y)) return help;
        var house = maps.Ranches.FirstOrDefault(b => b.Origin == new Position(x, y));
        if (house == null) return "No building there / 没找到建筑 · !ranch";
        if (!ServerEngine.NearBuilding(actor, house)) return "OutOfReach · Stand beside it / 请靠近建筑";
        if (house.Project != null) return "ResourceBusy · Under construction / 施工中";
        BuildingCommand command;
        if (move)
        {
            if (!Number(args[4], out int left) || !Number(args[5], out int top)) return help;
            var target = new Position(left, top);
            if ((house with { Origin = target }).Site().Any(tile => session.Farm.Blocked("Farm", tile)))
                return "PositionBlocked · Reserved tile / 保留地块";
            command = new MoveBuilding(session.Id, house.Id, house.Version, actor.MovementEpoch, target);
        }
        else
        {
            if (maps.Herd.Any(a => a.HomeId == house.Id)) return "ResourceBusy · Animals live here / 舍内有动物";
            long now = tradeClock.ElapsedMilliseconds;
            if (args.Length == 4)
            {
                string code = Guid.NewGuid().ToString("N")[..8];
                session.PendingRemoval = new(house.Id, house.Version, actor.MovementEpoch, session.Date.DayId, now, code);
                return $"Demolish {house.Kind}, no refund / 拆除不退款 · 30s · !ranch demolish {x} {y} {code}";
            }
            if (pending == null || pending.Code != args[4] || pending.Building != house.Id ||
                pending.Version != house.Version || pending.Epoch != actor.MovementEpoch ||
                pending.Day != session.Date.DayId || now - pending.Started >= 30000) return expired;
            command = new DemolishBuilding(session.Id, house.Id, pending.Version, pending.Epoch);
        }
        var result = await engine.ExecuteAsync(command);
        if (result.Kind == ResultKind.NoChange) return "Site unchanged / 位置未变";
        if (result.Kind != ResultKind.Applied) return $"Ranch / 牧场 · {result.Error}";
        checkpoints?.Request(move ? "building moved" : "building demolished");
        return move ? $"Moved / 已搬迁 · {args[4]} {args[5]}" : "Demolished / 已拆除";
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
            if (!house.IsRanch) return new(ResultKind.Rejected, ErrorCode.InvalidObject);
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
            // Fixed equipment changes inside the room. Never replace an occupied building for a new egg.
            if (next != null && next.Incubator != old.State.Incubator &&
                next == (old.State with { Version = next.Version, Incubator = next.Incubator }))
            {
                farm.Houses.Remember(id, old.Creation, next.Version, next, old.LastSent);
                continue;
            }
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
            {
                if (RanchItem.Machine(house) is { } machine)
                    farm.RoomItems.Remember(machine.Key, default, machine.Revision(maps.State.Calendar), machine);
                foreach (var animal in maps.Herd.Where(a => a.HomeId == house.Id))
                {
                    if (!maps.Pasture.ContainsKey(animal.Id)) farm.Herd.Remember(animal.Id, default, animal.Version, animal);
                    foreach (var item in RanchItem.For(animal)) farm.RoomItems.Remember(item.Key, default, 1, item);
                }
            }
        }
        return SyncHerd(target, farm, maps) && SyncGrass(target, farm, maps) && SyncRanchItems(target, farm, maps);
    }
}
