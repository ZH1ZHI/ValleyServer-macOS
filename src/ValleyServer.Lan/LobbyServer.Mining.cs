using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task<bool> ApplySwingAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        MineSite site, MineVeinDelta swing)
    {
        if (!session.Outdoors.TryGetValue(site.LocationId, out var scene) ||
            !scene.Clock.Accept(swing.Clock.Client, swing.Clock.Host)) return true;
        session.CorrectPlayer = true;
        if (scene.Forage.TryGet(swing.Tile, out var rock) && rock.Creation == swing.Creation &&
            rock.State.Vein != null && CanExchange(session) && session.Sale == null &&
            (await engine.BreakVeinAsync(session.Id, actor.MovementEpoch, site, swing.Tile, rock.Revision)).Kind == ResultKind.Applied)
            checkpoints?.Request("mine vein");

        // Replace just this peer's shaft root to erase predicted loot and
        // restore the authoritative ladder even when another miner won.
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        return maps != null && ReplaceOutdoorMap(connection, session, maps, activate: false);
    }

    private async Task<bool> ApplyMiningChatAsync(NetConnection connection, PeerSession session,
        OnlinePlayer actor, string text)
    {
        bool issue = text.Equals("!pickaxe", StringComparison.OrdinalIgnoreCase);
        bool here = actor.LocationId == "Mine" || actor.LocationId == "Blacksmith";
        if (!issue && !text.StartsWith("!mine ", StringComparison.OrdinalIgnoreCase))
        {
            if (!here || !text.Equals("!mine", StringComparison.OrdinalIgnoreCase)) return false;
            Send(connection, LobbyProtocol.Notice(actor.PlayerId,
                $"Deepest / 最深 {session.WorldMineDepth} · !pickaxe · !mine X Y · !attack"));
            return true;
        }
        bool Reply(string message) => Send(connection, LobbyProtocol.Notice(actor.PlayerId, message));
        if (!CanExchange(session) || session.Sale != null) return Reply("Finish your transaction first.");
        if (issue)
        {
            var result = await engine.IssuePickaxeAsync(session.Id, actor.MovementEpoch,
                LobbyProtocol.SlotCount(session.Private!.Backpack));
            if (result.Kind == ResultKind.Applied) checkpoints?.Request("pickaxe");
            return Reply(result.Kind switch
            {
                ResultKind.Applied => "Issued pickaxe / 已领取十字镐 · !mine",
                ResultKind.NoChange => "Already issued / 已领过十字镐",
                _ when result.Error == ErrorCode.InvalidLocation => "Visit the mine or blacksmith / 请前往矿洞或铁匠铺",
                _ => $"Pickaxe / 十字镐 {result.Error}"
            });
        }

        var args = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (args.Length != 3 || !Number(args[1], out int x) || !Number(args[2], out int y) ||
            MineSite.At(actor.LocationId) is not { } site) return Reply("Use !mine X Y on a mine floor.");
        var tile = new Position(x, y);
        if (!session.Outdoors.TryGetValue(site.LocationId, out var scene) ||
            !scene.Forage.TryGet(tile, out var seen) || seen.State.Vein == null)
            return Reply("No vein or already depleted / 此处没有矿脉或已采完");
        var mine = await engine.BreakVeinAsync(session.Id, actor.MovementEpoch, site, tile, seen.Revision);
        if (mine.Kind != ResultKind.Applied)
            return Reply(mine.Error switch
            {
                ErrorCode.InvalidTool => "Equip pickaxe / 请选中十字镐",
                ErrorCode.InvalidResource or ErrorCode.StaleEntity => "No vein or already depleted / 此处没有矿脉或已采完",
                ErrorCode.OutOfReach => "Move closer / 请靠近矿脉",
                ErrorCode.InsufficientStamina => "Not enough energy / 体力不足",
                _ => $"Mining / 采矿 {mine.Error}"
            });
        checkpoints?.Request("mine vein");
        return Reply("Mined · collect the drop / 已采矿，请拾取");
    }
}
