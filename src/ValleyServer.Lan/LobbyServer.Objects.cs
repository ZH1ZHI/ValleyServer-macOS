using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private static bool ObjectChanged(ServerEvent e) => e is ObjectPlaced or ObjectRemoved or FenceStateChanged or
        GateStateChanged or SignDisplayChanged or
        MachineStateChanged or MachineProcessingStarted or MachineProgressChanged or MachineOutputReady or
        MachineOutputCollected or MachineProcessingCancelled;

    private bool SyncObjects(NetConnection target, FarmSync farm, EntryMapSnapshot maps)
    {
        var current = maps.Objects.Where(LobbyProtocol.VisibleObject).ToDictionary(o => (o.LocationId, o.Position));
        foreach (var (tile, old) in farm.Objects.Entries.ToArray())
        {
            // Client predictions can use a different timer, output and price.
            // A fresh reference at a batch boundary resets all three. Only
            // progress within the same batch uses relative NetIntDelta ticks.
            if (current.TryGetValue(tile, out var obj) && old.State.Id == obj.Id &&
                old.State.Machine?.Enabled == obj.Machine?.Enabled &&
                old.State.Machine?.Batch?.Id == obj.Machine?.Batch?.Id &&
                old.State.Machine?.Cycle == obj.Machine?.Cycle) continue;
            if (!farm.Clock.Send(tick => Send(target, LobbyProtocol.FarmObjectUpdate(old.State, NetEdit.Remove,
                    new(tick, farm.Clock.Received ?? 0), old.Creation, scene: farm.Scene(old.State.LocationId))))) return false;
            farm.Objects.Forget(tile, old.Creation);
        }
        foreach (var (tile, obj) in current)
        {
            farm.Objects.TryGet(tile, out var prior);
            if (!farm.Objects.Publish(farm.Clock, tile, obj.Version, obj, (edit, tick, version) =>
                Send(target, LobbyProtocol.FarmObjectUpdate(obj, edit,
                    new(tick, farm.Clock.Received ?? 0), version, prior.State, farm.Scene(obj.LocationId))))) return false;
        }
        return true;
    }

    private static int FindInputSlot(InventoryState bag, string id, ItemQuality? quality = null)
    {
        bool Matches(int index) => bag.Slots[index] is { } item && item.DefinitionId == id &&
            (!quality.HasValue || item.Quality == quality);
        int count = Math.Min(bag.Slots.Length, LobbyProtocol.SlotCount(bag));
        return bag.ActiveSlot is int index && index >= 0 && index < count && Matches(index) ? index :
            Enumerable.Range(0, count).FirstOrDefault(Matches, -1);
    }

    private async Task<bool> ApplyObjectAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        FarmObjectDelta input)
    {
        var farm = session.Farm;
        if (!farm.Clock.Accept(input.Clock.Client, input.Clock.Host)) return true;
        if (actor.LocationId == "Farm" && input.Action == ObjectAction.Collect &&
            farm.Tappers.TryGet(input.Tile, out var tap))
        {
            if (tap.Creation == input.Creation && input.Clock.Host >= tap.LastSent && tap.State.Ready &&
                session.Private is { Backpack: var inventory } && CanExchange(session) && session.Sale == null &&
                (await engine.ExecuteAsync(new UseTapper(session.Id, input.Tile, TapAction.Collect, tap.Revision,
                    inventory.Version, actor.MovementEpoch, LobbyProtocol.SlotCount(inventory)))).Kind == ResultKind.Applied)
                checkpoints?.Request("tree product");
            session.CorrectPlayer = true;
            return await RefreshFarmAsync(source, session, actor);
        }
        var key = (actor.LocationId, input.Tile);
        var scene = farm.Scene(actor.LocationId);
        bool known = farm.Objects.TryGet(key, out var seen);
        if (input.Action != ObjectAction.Place && (!known || seen.Creation != input.Creation)) return true;
        var state = await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId);
        if (state == null) return false;
        var bag = state.Backpack;
        int visible = LobbyProtocol.SlotCount(bag);
        bool accepted = false;
        if (session.Drag == null && session.Chest == null)
        {
            switch (input.Action)
            {
                case ObjectAction.Place when !known && input.Item != null && !farm.Blocked(actor.LocationId, input.Tile):
                    int slot = FindInputSlot(bag, input.Item);
                    if (slot < 0 || (await engine.ExecuteAsync(new PlaceObject(session.Id, slot, input.Tile,
                            bag.Version))).Kind != ResultKind.Applied) break;
                    var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
                    var placed = maps?.Objects.FirstOrDefault(o => o.LocationId == actor.LocationId && o.Position == input.Tile);
                    if (placed == null) return false;
                    farm.Objects.Remember(key, input.Creation, placed.Version, placed);
                    accepted = true;
                    break;
                case ObjectAction.Display when seen.State.ReturnItem.DefinitionId == "sign" &&
                    session.Discard == null && input.Clock.Host >= seen.LastSent:
                    int? held = null;
                    if (input.Icon != null)
                    {
                        if (bag.ActiveSlot is not int index || index >= visible || bag.Slots[index] is not { } item ||
                            !input.Icon.Matches(item)) break;
                        held = index;
                    }
                    accepted = (await engine.ExecuteAsync(new SetSignDisplay(session.Id, seen.State.Id,
                        seen.Revision, actor.MovementEpoch, bag.Version, held))).Kind != ResultKind.Rejected;
                    break;
                case ObjectAction.OpenGate or ObjectAction.CloseGate when seen.State.Fixture?.Kind == FixtureKind.Gate:
                    accepted = (await engine.ExecuteAsync(new ToggleGate(session.Id, seen.State.Id,
                        seen.Revision, actor.MovementEpoch, input.Action == ObjectAction.OpenGate))).Kind != ResultKind.Rejected;
                    break;
                case ObjectAction.Repair when seen.State.Fixture is { Kind: FixtureKind.Gate or FixtureKind.Fence }:
                    int wood = FindInputSlot(bag, "wood");
                    accepted = wood >= 0 && (await engine.ExecuteAsync(new RepairFence(session.Id, seen.State.Id,
                        seen.Revision, actor.MovementEpoch, wood, bag.Version))).Kind == ResultKind.Applied;
                    break;
                case ObjectAction.Remove:
                    if (input.Dirt != null && farm.Blocked(actor.LocationId, input.Tile)) break;
                    if (input.Debris != null && (input.Debris.Item != ItemHint.From(seen.State.ReturnItem) ||
                        farm.Drops.TryGet(input.Debris.Key, out _))) break;
                    var recovery = await engine.RecoverFarmObjectAsync(session.Id, actor.MovementEpoch, seen.State.Id,
                            seen.Revision, visible, input.Dirt != null);
                    if (!recovery.Recovered) break;
                    farm.Objects.Forget(key, input.Creation);
                    if (input.Debris != null && !farm.Clock.Send(tick => Send(source,
                        LobbyProtocol.DropUpdate(input.Debris.Key, null, input.Debris.Creation,
                            new(tick, farm.Clock.Received ?? 0), scene)))) return false;
                    if (input.Dirt is { } dirt)
                    {
                        var result = recovery.Soil;
                        if (result == null || result.IsWet != dirt.Wet) break;
                        farm.Tiles.Remember(input.Tile, dirt.Version, result.Version, result);
                    }
                    accepted = true;
                    break;
                case ObjectAction.Insert when input.Item != null && seen.State.Machine is { Enabled: true, Batch: null }:
                    if (!input.CanInsert(seen.State.ReturnItem.DefinitionId)) break;
                    int ingredient = FindInputSlot(bag, input.Item, input.Quality);
                    accepted = ingredient >= 0 && (await engine.ExecuteAsync(new InsertMachineInput(session.Id,
                        seen.State.Id, ingredient, bag.Version, seen.Revision) { VisibleSlots = visible })).Kind == ResultKind.Applied;
                    break;
                case ObjectAction.Collect or ObjectAction.HarvestHive when
                    seen.State.Machine is { ReadyOutput: not null, ProductionId: { } batchId } machine:
                    if (input.Action == ObjectAction.HarvestHive && machine.Cycle?.Kind != MachineKind.BeeHouse) break;
                    accepted = await engine.CollectFarmOutputAsync(session.Id, actor.MovementEpoch,
                        seen.State.Id, seen.Revision, batchId, visible);
                    break;
            }
        }
        if (input.Action is ObjectAction.OpenGate or ObjectAction.CloseGate or ObjectAction.Repair or ObjectAction.Display ||
            accepted && input.Action == ObjectAction.Place && input.Item is "fence" or "gate")
        {
            if (!accepted && input.Action == ObjectAction.Repair) session.CorrectPlayer = true;
            // Correct predicted gate, wear and sign fields in place. Both the
            // original dictionary key and any open Cabin must remain valid.
            var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
            if (maps == null) return false;
            var current = maps.Objects.FirstOrDefault(o => o.Position == input.Tile && o.LocationId == actor.LocationId);
            if (current?.ReturnItem.DefinitionId is "sign" or "gate" or "fence" &&
                farm.Objects.TryGet(key, out var previous) && previous.State.Id == current.Id)
            {
                if (!farm.Clock.Send(tick => Send(source, LobbyProtocol.FarmObjectUpdate(current, NetEdit.Update,
                    new(tick, farm.Clock.Received ?? 0), previous.Creation, previous.State, scene)))) return false;
                farm.Objects.Remember(key, previous.Creation, current.Version, current, farm.Clock.Sent);
            }
            return true;
        }
        if (!accepted)
        {
            session.CorrectPlayer = true;
            if (scene.CabinId != null)
            {
                // A client may have placed an object or applied a machine
                // prediction. Recreate only that entry on the live cabin.
                if (input.Action == ObjectAction.Place || known && input.Action != ObjectAction.Remove)
                {
                    var predicted = input.Action == ObjectAction.Place
                        ? new WorldObjectState("", actor.LocationId, input.Tile, new(input.Item!, 1)) : seen.State;
                    if (!farm.Clock.Send(tick => Send(source, LobbyProtocol.FarmObjectUpdate(predicted, NetEdit.Remove,
                        new(tick, farm.Clock.Received ?? 0), input.Creation, scene: scene)))) return false;
                }
                if (input.Debris is { } debris && !farm.Drops.TryGet(debris.Key, out _) &&
                    !farm.Clock.Send(tick => Send(source, LobbyProtocol.DropUpdate(debris.Key, null,
                        debris.Creation, new(tick, farm.Clock.Received ?? 0), scene)))) return false;
                if (known) farm.Objects.Forget(key, seen.Creation);
            }
            return await RefreshFarmAsync(source, session, actor);
        }
        Console.WriteLine($"Object {actor.PlayerId} {input.Action} ({input.Tile.X}, {input.Tile.Y}) {input.Item}");
        return true;
    }
}
