using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task<bool> UseTreeAsync(NetConnection connection, PeerSession session, OnlinePlayer actor, string[] args)
    {
        bool Reply(string text) => Send(connection, LobbyProtocol.Notice(actor.PlayerId, text));
        string verb = args[0].ToLowerInvariant();
        int i = verb == "!plant" ? 2 : 1;
        if (actor.LocationId != "Farm" || args.Length != i + 2 || !Number(args[i], out int x) ||
            !Number(args[i + 1], out int y))
            return Reply("Farm / 农场 · !plant oak/maple/pine X Y · !tap X Y · !untap X Y");
        if (!CanExchange(session) || session.Sale != null ||
            await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is not { } state)
            return Reply("Finish your current transaction first.");
        var tile = new Position(x, y);
        var bag = state.Backpack;
        CommandResult result;
        string success;
        if (verb == "!plant")
        {
            var seed = Woodlot.Species.FirstOrDefault(s => s.Key == args[1].ToLowerInvariant());
            if (seed == null) return Reply("Use oak, maple or pine.");
            int slot = FindInputSlot(bag, seed.SeedId);
            if (slot < 0) return Reply("Missing seed / 缺少树种 · Forest 68–72, 6");
            if (session.Farm.Blocked("Farm", tile)) return Reply("Tile blocked / 位置被占用");
            result = await engine.ExecuteAsync(new PlantTree(session.Id, tile, slot, bag.Version, actor.MovementEpoch));
            success = $"Planted {seed.Key} / 已种植 · {x} {y}";
        }
        else
        {
            if (!session.Farm.Trees.TryGet(tile, out var seen) || seen.State.Kind != TreeKind.Wild)
                return Reply("No wild tree / 此处没有可采集的树");
            var tree = seen.State;
            if (!tree.IsMature) return Reply($"Not mature / 未长成 · {tree.Stage}/5");
            var action = verb == "!untap" ? TapAction.Remove : tree.Tap == null ? TapAction.Attach : TapAction.Collect;
            int days = tree.Tap?.Remaining(tree.SeedId, session.Farm.DayId) ?? 0;
            if (action == TapAction.Collect && days > 0) return Reply($"Ready in {days} nights / 还需 {days} 晚");
            if (action == TapAction.Remove && tree.Tap != null && days == 0)
                return Reply("Collect first / 请先用 !tap 收取产物");
            var species = Woodlot.Seeds[tree.SeedId];
            result = await engine.ExecuteAsync(new UseTapper(session.Id, tile, action, seen.Revision,
                bag.Version, actor.MovementEpoch, LobbyProtocol.SlotCount(bag)));
            success = action switch
            {
                TapAction.Attach => $"Attached / 已安装 · {species.Days} nights",
                TapAction.Collect => $"Collected / 已收取 · {species.Product}",
                _ => "Removed / 已取回采集器"
            };
        }
        if (result.Kind == ResultKind.Applied) checkpoints?.Request("wild tree");
        return Reply(result.Kind == ResultKind.Applied ? success :
            result.Error == ErrorCode.InsufficientItems ? "Missing tapper / 请先 !craft tapper" : $"Tree / 树木 · {result.Error}");
    }
}
