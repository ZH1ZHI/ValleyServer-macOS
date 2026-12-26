using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task<bool> UseWorkshopAsync(NetConnection connection, PeerSession session, OnlinePlayer actor, string[] args)
    {
        string verb = args[0].ToLowerInvariant();
        int i = verb == "!place" ? 2 : 1;
        if (actor.LocationId is not ("Farm" or "Cabin")) return Reply("Use machines in your cabin or on the farm.");
        if (args.Length != (verb is "!place" or "!load" ? 4 : 3) ||
            !Number(args[i], out int x) || !Number(args[i + 1], out int y))
            return Reply("Use !place TYPE X Y, !load X Y SLOT (first slot = 1), !machine X Y, !take X Y or !pickup X Y.");
        if (!CanExchange(session) || session.Sale != null ||
            await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is not { } state)
            return Reply("Finish your current transaction first.");
        var tile = new Position(x, y);
        var bag = state.Backpack;
        int limit = LobbyProtocol.SlotCount(bag);
        CommandResult result;
        string success;
        if (verb == "!place")
        {
            var plan = Workshop.Machines.FirstOrDefault(m => m.Key == args[1].ToLowerInvariant());
            if (plan == null) return Reply("Types " + string.Join(", ", Workshop.Machines.Select(m => m.Key)));
            if (session.Farm.Blocked(actor.LocationId, tile)) return Reply("That tile is blocked.");
            int slot = FindInputSlot(bag, plan.ItemId);
            if (slot < 0) return Reply($"Craft it with !craft {plan.Key}.");
            result = await engine.ExecuteAsync(new PlaceObject(session.Id, slot, tile, bag.Version));
            success = $"Placed {plan.Name} at {x} {y}.";
        }
        else
        {
            var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
            var obj = maps?.Objects.FirstOrDefault(o => o.LocationId == actor.LocationId && o.Position == tile);
            if (obj?.Machine is not { } machine || !Workshop.ByItem.ContainsKey(obj.ReturnItem.DefinitionId))
                return Reply("No machine on that tile.");
            if (verb == "!machine" && machine.Cycle is { } cycle)
                return Reply(cycle.Ready ? $"Ready. Use !take {x} {y}."
                    : cycle.Kind == MachineKind.BeeHouse ? $"Wild honey {cycle.Progress}/4 nights. Paused during winter."
                    : "Waiting for a storm.");
            if (verb == "!machine") return Reply(machine.Batch is { } current
                ? $"{current.RecipeId} / {current.Output.Quantity} x {current.Output.DefinitionId}, {current.MinutesLeft} min left."
                : "Idle. Use !load X Y SLOT.");
            if (verb == "!pickup")
            {
                if (!(await engine.RecoverFarmObjectAsync(session.Id, actor.MovementEpoch, obj.Id, obj.Version, limit, false)).Recovered)
                    return Reply("Empty the machine first, stand nearby and check backpack space.");
                checkpoints?.Request("machine recovery");
                return Reply($"Recovered {Workshop.ByItem[obj.ReturnItem.DefinitionId].Name}.");
            }
            if (verb == "!take")
            {
                if (machine.ReadyOutput is not { } output || machine.ProductionId is not { } id) return Reply("No output ready.");
                if (!await engine.CollectFarmOutputAsync(session.Id, actor.MovementEpoch, obj.Id, obj.Version, id, limit))
                    return Reply("Check distance and backpack space, or try !machine X Y.");
                checkpoints?.Request("machine output");
                return Reply($"Collected {output.Quantity} x {output.DefinitionId}.");
            }
            if (machine.Cycle != null) return Reply("Production is automatic. Use !machine X Y.");
            if (machine.Batch != null) return Reply("Machine busy.");
            if (!Number(args[3], out int input) || input < 1 || input > Math.Min(limit, bag.Slots.Length))
                return Reply("Choose a backpack slot starting at 1.");
            result = await engine.ExecuteAsync(new InsertMachineInput(session.Id, obj.Id, input - 1, bag.Version, obj.Version)
                { VisibleSlots = limit });
            success = "Processing. Use !machine X Y to check progress.";
        }
        if (result.Kind != ResultKind.Applied) return Reply($"Machine request declined. {result.Error}");
        checkpoints?.Request("workshop");
        return Reply(success);

        bool Reply(string text)
        {
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, text));
            return true;
        }
    }
}
