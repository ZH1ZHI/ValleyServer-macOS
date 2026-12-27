using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private static readonly (string Key, ObjectiveKind Kind)[] TaskTypes = [
        ("wood", ObjectiveKind.Delivery), ("harvest", ObjectiveKind.Harvest),
        ("fish", ObjectiveKind.Fishing), ("hunt", ObjectiveKind.Monsters)
    ];

    private static string TaskStatus(TaskRow row)
    {
        string key = TaskTypes.Single(x => x.Kind == row.Kind).Key;
        string stage = row.Stage switch
        {
            QuestStage.Offered => "open",
            QuestStage.Completed => "ready",
            _ => row.Stage.ToString().ToLowerInvariant()
        };
        return $"{key} {row.Count}/{row.Target} {stage}" +
            (row.Stage == QuestStage.Active ? $" D{row.ThroughDay}" : "");
    }

    private async Task<bool> ApplyTaskChatAsync(NetConnection connection, PeerSession session,
        OnlinePlayer actor, ChatInput chat)
    {
        if (chat.Recipient != 0 || !chat.Text.StartsWith('!')) return false;
        var args = chat.Text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (args[0] is not ("!quest" or "!order")) return false;
        bool team = args[0] == "!order";
        string board = team ? "Farm / 团队" : "Personal / 个人";
        if (args.Length == 1)
        {
            var state = await engine.GetTaskBoardAsync(session.Id, team);
            if (state == null) return true;
            string rows = string.Join(" · ", state.Entries.Select(TaskStatus));
            return Reply($"{board} D{state.DayId} · {rows} · {args[0]} take wood · submit wood · claim <type>" +
                (team ? " · one shared reward / 奖励一份" : " · cancel <type>"));
        }

        TaskAction? action = args[1] switch
        {
            "take" => TaskAction.Take,
            "claim" => TaskAction.Claim,
            "submit" => TaskAction.Submit,
            "cancel" when !team => TaskAction.Cancel,
            _ => null
        };
        if (action == null || args.Length != 3 || !TaskTypes.Any(t => t.Key == args[2]) ||
            action == TaskAction.Submit && args[2] != "wood")
            return Reply($"Usage / 用法 · {args[0]} take|claim{(team ? "" : "|cancel")} wood|harvest|fish|hunt · {args[0]} submit wood");
        if (!CanExchange(session) || session.Sale != null || session.Construction != null || session.Livestock != null)
            return Reply("Finish your current transaction first / 请先结束当前交易。");

        var kind = TaskTypes.Single(t => t.Key == args[2]).Kind;
        // Two chat commands can arrive before the previous bag update has
        // reached the wire. Verify against the bound actor's current inventory.
        var current = await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId);
        if (current == null) return true;
        var bag = current.Backpack;
        var result = await engine.ExecuteAsync(new UseTaskBoard(session.Id, actor.MovementEpoch, session.Date.DayId,
            team, kind, action.Value, bag.Version, LobbyProtocol.SlotCount(bag)));
        if (result.Kind != ResultKind.Applied)
        {
            string hint = result.Error switch
            {
                ErrorCode.InventoryFull => "Make space and claim again / 腾出空位后再领取",
                ErrorCode.InsufficientItems => $"Need one stack of {(team ? 6 : 3)} wood / 木材放在同一格",
                ErrorCode.ResourceBusy => "Already taken / 已接取",
                _ => $"Check {args[0]} / 请检查进度"
            };
            return Reply($"{board} · {result.Error} · {hint}");
        }
        checkpoints?.Request("task board");
        if (action == TaskAction.Cancel) return Reply($"{board} · {args[2]} cancelled / 已取消");
        if (action == TaskAction.Claim)
            return Reply(team ? "Farm claimed · 2 Copper Ore / 团队已领取 2 铜矿石" :
                "Personal claimed · 1 Salmonberry / 已领取 1 美洲大树莓");
        var updated = await engine.GetTaskBoardAsync(session.Id, team);
        if (updated == null) return true;
        var row = updated.Entries.Single(t => t.Kind == kind);
        string next = row.Stage == QuestStage.Completed ? $" · {args[0]} claim {args[2]}" :
            kind == ObjectiveKind.Delivery && row.Stage == QuestStage.Active ? $" · {args[0]} submit wood" : "";
        return Reply($"{board} · {TaskStatus(row)}{next}");

        bool Reply(string text)
        {
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, text));
            return true;
        }
    }
}
