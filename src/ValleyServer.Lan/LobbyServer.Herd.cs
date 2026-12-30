using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task<bool> ApplyHerdChatAsync(NetConnection connection, PeerSession session, OnlinePlayer actor, string[] args)
    {
        if (!CanExchange(session) || session.Sale != null ||
            await engine.GetActiveMapsAsync(session.Id, actor.PlayerId) is not { } maps ||
            await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is not { } owner)
            return Reply("Finish your current transaction first.");
        var verb = args[0];
        var bag = owner.Backpack;
        int slots = LobbyProtocol.SlotCount(bag);
        var epoch = actor.MovementEpoch;
        if (verb == "!animals")
        {
            var home = maps.Ranches.FirstOrDefault(h => h.RoomId == actor.LocationId);
            if (home == null) return Reply("Use !animals inside a coop or barn. At Marnie's use !animal TYPE X Y.");
            var herd = maps.Herd.Where(a => a.HomeId == home.Id).ToArray();
            if (herd.Length == 0) return Reply("No animals here.");
            foreach (var a in herd)
            {
                var species = Ranch.Kinds[a.Kind];
                bool outside = maps.Pasture.TryGetValue(a.Id, out var pos);
                if (!outside) pos = Ranch.StallPosition(home.Kind, a.Stall!.Value);
                string token = a.Id.ToString("N")[..8];
                if (herd.Count(x => x.Id.ToString("N").StartsWith(token, StringComparison.Ordinal)) > 1) token = a.Id.ToString("N");
                string label = a.Name == null ? species.Name : $"{a.Name} ({species.Name})";
                string breeding = Ranch.CanBreed(a, home) ? (a.AllowReproduction ? "breeding on, " : "breeding off, ") : "";
                Reply($"{token} {label} {(outside ? "outside " : "")}({pos.X},{pos.Y}) age {a.Age}, " +
                    $"{breeding}{(a.Fed ? "fed" : "needs hay")}, {(a.Petted ? "petted" : "needs petting")}, " +
                    (a.Produce is { } product ? $"ready {product.Item.DefinitionId} {species.Tool}" : "no produce"));
            }
            return true;
        }
        string success;
        CommandResult result;
        if (verb == "!incubate")
        {
            var house = maps.Ranches.FirstOrDefault(h => h.RoomId == actor.LocationId);
            if (house == null || !IncubatingEgg.HasMachine(house))
                return Reply("Use !incubate inside a Big or Deluxe Coop. / 请进入大型或豪华鸡舍。");
            if (args.Length == 1)
            {
                if (house.Incubator is not { } egg)
                    return Reply("Incubator empty. Use !incubate SLOT near (2,3). / 靠近孵化器，输入 !incubate 背包格号。");
                int left = egg.MinutesLeft(maps.State.Calendar);
                if (left > 0) return Reply($"Incubating · {left} minutes / 剩余 {left} 游戏分钟");
                if (maps.Herd.Count(a => a.HomeId == house.Id) >= house.Capacity)
                    return Reply("Coop full. Free a stall and enter again. / 鸡舍已满，请腾出位置后重新进入。");
                return Reply("Ready. Enter the finished coop again. / 已到孵化时间，请在完工后重新进入鸡舍。");
            }
            if (args.Length != 2 || !Number(args[1], out int slot) || slot < 1 || slot > slots)
                return Reply($"Use !incubate with a backpack slot from 1 to {slots}.");
            result = await engine.ExecuteAsync(new HatchAnimal(session.Id, house.Id, house.Version, epoch, slot - 1, bag.Version));
            success = "Incubating / 已开始孵化。输入 !incubate 查看剩余时间。";
        }
        else if (verb is "!animal" or "!door")
        {
            int i = verb == "!animal" ? 2 : 1;
            if (args.Length != 4 || !Number(args[i], out int x) || !Number(args[i + 1], out int y))
                return Reply("Use !animal TYPE X Y at Marnie's or !door X Y open/close by the building.");
            var home = maps.Ranches.FirstOrDefault(h => h.Origin == new Position(x, y));
            if (home == null) return Reply("No building there. Check !ranch.");
            if (verb == "!animal")
            {
                var species = Ranch.Species.FirstOrDefault(s => s.Key == args[1]);
                if (species == null) return Reply("Choose " + string.Join(", ", Ranch.Species.Select(s => s.Key)));
                result = await engine.ExecuteAsync(new BuyAnimal(session.Id, home.Id, home.Version, epoch, species.Kind, maps.WalletVersion));
                success = $"Purchased {species.Name} for {species.Price}g. Use !animals inside its home.";
            }
            else
            {
                if (args[3] is not ("open" or "close")) return Reply("Choose open or close.");
                result = await engine.ExecuteAsync(new SetAnimalDoor(session.Id, home.Id, home.Version, epoch, args[3] == "open"));
                success = args[3] == "open" ? "Door opened." : "Door closed.";
            }
        }
        else
        {
            if (verb == "!breed" && (args.Length != 3 || args[2] is not ("on" or "off")))
                return Reply("Use !breed ID on/off after !animals.");
            if (verb == "!name" && args.Length != 3)
                return Reply("Use !name ID NAME after !animals.");
            if (args.Length != (verb is "!breed" or "!name" ? 3 : 2) || args[1].Length is not (8 or 32))
                return Reply("Check the ID with !animals.");
            var found = maps.Herd.Where(a => a.Id.ToString("N").StartsWith(args[1], StringComparison.Ordinal)).ToArray();
            if (found.Length != 1) return Reply("Check the ID with !animals.");
            var a = found[0];
            if (verb == "!name")
            {
                result = await engine.ExecuteAsync(new NameOffspring(session.Id, a.Id, a.Version, epoch, args[2]));
                success = $"Named / 已命名 · {args[2]}";
            }
            else if (verb == "!breed")
            {
                result = await engine.ExecuteAsync(new SetAnimalReproduction(session.Id, a.Id, a.Version, epoch, args[2] == "on"));
                success = args[2] == "on" ? "Breeding enabled / 已允许繁殖" : "Breeding disabled / 已关闭繁殖";
            }
            else if (verb == "!feed")
            {
                int source = Array.FindIndex(bag.Slots.Take(slots).ToArray(), t => t?.DefinitionId == "cc-178");
                if (source < 0) return Reply("Buy hay at Marnie's with !buy 178 1.");
                result = await engine.ExecuteAsync(new FeedAnimal(session.Id, a.Id, a.Version, epoch, source, bag.Version));
                success = "Fed one hay.";
            }
            else if (verb == "!pet")
            {
                result = await engine.ExecuteAsync(new PetAnimal(session.Id, a.Id, a.Version, epoch));
                success = "Petted.";
            }
            else
            {
                result = await engine.GatherProduceAsync(session.Id, epoch, a.Id, a.Version, bag.Version, slots);
                success = $"Collected {a.Produce?.Item.DefinitionId}.";
            }
        }
        if (result.Kind == ResultKind.NoChange) return Reply("Already done.");
        if (result.Kind == ResultKind.Rejected) return Reply($"Ranch request declined. {result.Error}");
        checkpoints?.Request("animal care");
        return Reply(success);

        bool Reply(string message)
        {
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, message));
            return true;
        }
    }

    private async Task<bool> ApplyAnimalCareAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        RanchCareDelta input)
    {
        var farm = session.Farm;
        var target = input.Target;
        var member = farm.Herd.Entries.FirstOrDefault(e => Ranch.NetworkId(e.Key) == input.Resident).Value;
        if (member.State == null || member.Creation != input.Creation ||
            !farm.Houses.TryGet(member.State.HomeId, out var home) ||
            farm.Pasture.TryGetValue(member.State.Id, out var tile) != input.Outside ||
            !input.Outside && (member.State.HomeId != target.Home || home.Creation != target.Creation) ||
            !farm.Clock.Accept(target.Clock.Client, target.Clock.Host)) return true;
        if (input.Collect) session.CorrectPlayer = true;
        if (actor.LocationId == (input.Outside ? "Farm" : home.State.RoomId) && target.Clock.Host >= member.LastSent &&
            (!input.Sheared || member.State.Kind == AnimalKind.Sheep) &&
            CanExchange(session) && session.Sale == null && session.Private is { Backpack: var bag })
        {
            var result = input.Reproduction is bool allow
                ? await engine.ExecuteAsync(new SetAnimalReproduction(session.Id, member.State.Id, member.Revision,
                    actor.MovementEpoch, allow))
                : input.Collect
                ? await engine.GatherProduceAsync(session.Id, actor.MovementEpoch, member.State.Id, member.Revision,
                    bag.Version, LobbyProtocol.SlotCount(bag), AnimalCollection.Tool)
                : await engine.ExecuteAsync(new PetAnimal(session.Id, member.State.Id, member.Revision, actor.MovementEpoch));
            if (result.Kind == ResultKind.Applied)
            {
                checkpoints?.Request("animal care");
                return true;
            }
        }
        return farm.Clock.Send(tick => Send(source, input.Outside
            ? LobbyProtocol.PastureEdit(member.State, tile, NetEdit.Update, new(tick, target.Clock.Client), member.Creation)
            : LobbyProtocol.HerdEdit(home.State, home.Creation, [], member.State, NetEdit.Update,
                new(tick, target.Clock.Client), member.Creation)));
    }

    private bool SyncHerd(NetConnection target, FarmSync farm, EntryMapSnapshot maps)
    {
        var current = maps.Herd.ToDictionary(a => a.Id);
        bool Publish(AnimalState a, NetEdit op, uint tick, NetVersion version)
        {
            if (!farm.Houses.TryGet(a.HomeId, out var house)) return false;
            var clock = new NetVersion(tick, farm.Clock.Received ?? 0);
            var positions = op == NetEdit.Remove ? (IReadOnlyDictionary<Guid, Position>)farm.Pasture : maps.Pasture;
            if (positions.TryGetValue(a.Id, out var tile))
                return Send(target, LobbyProtocol.PastureEdit(a, tile, op, clock, version));
            var residents = op == NetEdit.Update ? [] : maps.Herd.Where(t => t.HomeId == a.HomeId).ToArray();
            return Send(target, LobbyProtocol.HerdEdit(house.State, house.Creation, residents, a, op, clock, version));
        }

        // A dictionary transfer keeps the logical identity and creates a new
        // dictionary generation. An old room click cannot pet a new farm entry.
        foreach (var (id, old) in farm.Herd.Entries.ToArray())
        {
            if (current.TryGetValue(id, out var active) && active.HomeId == old.State.HomeId &&
                farm.Pasture.ContainsKey(id) == maps.Pasture.ContainsKey(id)) continue;
            if (!farm.Clock.Send(tick => Publish(old.State, NetEdit.Remove, tick, old.Creation))) return false;
            farm.Herd.Forget(id, old.Creation);
            farm.Pasture.Remove(id);
        }
        foreach (var a in maps.Herd)
        {
            if (maps.Pasture.TryGetValue(a.Id, out var tile) && farm.Pasture.TryGetValue(a.Id, out var previous) &&
                tile != previous && farm.Herd.TryGet(a.Id, out var seen) && seen.Revision == a.Version)
            {
                if (!farm.Clock.Send(tick => Send(target, LobbyProtocol.PastureEdit(a, tile, NetEdit.Update,
                    new(tick, farm.Clock.Received ?? 0), seen.Creation, care: false)))) return false;
                farm.Herd.Remember(a.Id, seen.Creation, a.Version, a, farm.Clock.Sent);
            }
            else if (!farm.Herd.Publish(farm.Clock, a.Id, a.Version, a,
                (op, tick, version) => Publish(a, op, tick, version))) return false;
            if (maps.Pasture.ContainsKey(a.Id)) farm.Pasture[a.Id] = tile;
        }
        return true;
    }

    private bool SyncGrass(NetConnection target, FarmSync farm, EntryMapSnapshot maps)
    {
        var current = maps.Grass.ToDictionary(p => p.Position);
        foreach (var (tile, old) in farm.Grass.Entries.ToArray())
        {
            // A trim keeps the dictionary reference. Replacing a cleared
            // patch starts a fresh lifetime even if it occupies the same tile.
            if (current.TryGetValue(tile, out var next) && (next.Version == old.Revision ||
                next.GrassCuts > old.State.GrassCuts && next.CreatedDayId == old.State.CreatedDayId)) continue;
            if (!farm.Clock.Send(tick => Send(target, LobbyProtocol.GrassEdit(old.State, NetEdit.Remove,
                new(tick, farm.Clock.Received ?? 0), old.Creation)))) return false;
            farm.Grass.Forget(tile, old.Creation);
        }
        foreach (var patch in maps.Grass)
            if (!farm.Grass.Publish(farm.Clock, patch.Position,
                patch.Version, patch, (op, tick, version) => Send(target, LobbyProtocol.GrassEdit(patch,
                    op, new(tick, farm.Clock.Received ?? 0), version)))) return false;
        return true;
    }
}
