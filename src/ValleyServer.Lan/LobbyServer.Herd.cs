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
                var pos = Ranch.StallPosition(home.Kind, a.Stall!.Value);
                string token = a.Id.ToString("N")[..8];
                if (herd.Count(x => x.Id.ToString("N").StartsWith(token, StringComparison.Ordinal)) > 1) token = a.Id.ToString("N");
                string label = a.Name == null ? species.Name : $"{a.Name} ({species.Name})";
                Reply($"{token} {label} ({pos.X},{pos.Y}) age {a.Age}, " +
                    $"{(a.Fed ? "fed" : "needs hay")}, {(a.Petted ? "petted" : "needs petting")}, " +
                    (a.Produce is { } product ? $"ready {product.Item.DefinitionId} {species.Tool}" : "no produce"));
            }
            return true;
        }
        string success;
        CommandResult result;
        if (verb is "!animal" or "!door")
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
            if (args.Length != 2 || args[1].Length is not (8 or 32)) return Reply($"Use {verb} ID after !animals.");
            var found = maps.Herd.Where(a => a.Id.ToString("N").StartsWith(args[1], StringComparison.Ordinal)).ToArray();
            if (found.Length != 1) return Reply("Check the ID with !animals.");
            var a = found[0];
            if (verb == "!feed")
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
        if (!farm.Houses.TryGet(target.Home, out var home) || home.Creation != target.Creation) return true;
        var member = farm.Herd.Entries.FirstOrDefault(e => e.Value.State.HomeId == target.Home &&
            Ranch.NetworkId(e.Key) == input.Resident).Value;
        if (member.State == null || member.Creation != input.Creation ||
            !farm.Clock.Accept(target.Clock.Client, target.Clock.Host)) return true;
        if (input.Collect) session.CorrectPlayer = true;
        if (actor.LocationId == home.State.RoomId && target.Clock.Host >= member.LastSent &&
            (!input.Sheared || member.State.Kind == AnimalKind.Sheep) &&
            CanExchange(session) && session.Sale == null && session.Private is { Backpack: var bag })
        {
            var result = input.Collect
                ? await engine.GatherProduceAsync(session.Id, actor.MovementEpoch, member.State.Id, member.Revision,
                    bag.Version, LobbyProtocol.SlotCount(bag), AnimalCollection.Tool)
                : await engine.ExecuteAsync(new PetAnimal(session.Id, member.State.Id, member.Revision, actor.MovementEpoch));
            if (result.Kind == ResultKind.Applied)
            {
                checkpoints?.Request("animal care");
                return true;
            }
        }
        return farm.Clock.Send(tick => Send(source, LobbyProtocol.HerdEdit(home.State, home.Creation, [],
            member.State, NetEdit.Update, new(tick, target.Clock.Client), member.Creation)));
    }

    private bool SyncHerd(NetConnection target, FarmSync farm, EntryMapSnapshot maps)
    {
        bool Publish(AnimalState a, NetEdit op, uint tick, NetVersion version)
        {
            if (!farm.Houses.TryGet(a.HomeId, out var house)) return false;
            var residents = op == NetEdit.Update ? [] : maps.Herd.Where(t => t.HomeId == a.HomeId).ToArray();
            return Send(target, LobbyProtocol.HerdEdit(house.State, house.Creation, residents, a, op,
                new(tick, farm.Clock.Received ?? 0), version));
        }
        foreach (var (id, old) in farm.Herd.Entries.ToArray())
        {
            if (maps.Herd.Any(a => a.Id == id && a.HomeId == old.State.HomeId)) continue;
            if (!farm.Clock.Send(tick => Publish(old.State, NetEdit.Remove, tick, old.Creation))) return false;
            farm.Herd.Forget(id, old.Creation);
        }
        foreach (var a in maps.Herd)
            if (!farm.Herd.Publish(farm.Clock, a.Id, a.Version, a,
                (op, tick, version) => Publish(a, op, tick, version))) return false;
        return true;
    }
}
