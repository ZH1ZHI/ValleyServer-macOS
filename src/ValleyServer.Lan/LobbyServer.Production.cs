using System.Globalization;
using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private static bool Number(string input, out int number) =>
        int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out number);

    private async Task<bool> ApplyProductionChatAsync(NetConnection connection, PeerSession session,
        OnlinePlayer actor, ChatInput chat)
    {
        if (chat.Recipient != 0 || !chat.Text.StartsWith('!')) return false;
        string[] args = chat.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string verb = args[0].ToLowerInvariant();
        if (verb is "!scythe" or "!axe" && args.Length == 1)
        {
            if (session.Private is not { } owner || !CanExchange(session) || session.Sale != null)
                return Reply("Finish your current transaction first.");
            int slots = LobbyProtocol.SlotCount(owner.Backpack);
            var issued = verb == "!axe"
                ? await engine.IssueAxeAsync(session.Id, actor.MovementEpoch, slots)
                : await engine.IssueScytheAsync(session.Id, actor.MovementEpoch, slots);
            if (issued.Error == ErrorCode.InvalidTool && verb == "!axe")
                return Reply("Update farm definitions / 旧档请先备份并执行 --extend-farm");
            if (issued.Kind == ResultKind.Applied) checkpoints?.Request("farm tool");
            return Reply(issued.Kind switch
            {
                ResultKind.Applied => verb == "!axe" ? "Issued axe / 已领取斧头" : "Issued scythe / 已领取镰刀",
                ResultKind.NoChange => verb == "!axe" ? "Already issued / 已领取过斧头" : "Already issued / 已领取过镰刀",
                _ when issued.Error == ErrorCode.InvalidLocation => "Visit the farm / 请前往农场",
                _ => verb == "!axe" ? $"Axe / 斧头 · {issued.Error}" : $"Scythe / 镰刀 · {issued.Error}"
            });
        }
        if (verb is "!plant" or "!tap" or "!untap")
            return await UseTreeAsync(connection, session, actor, args);
        if (verb is "!place" or "!load" or "!take" or "!machine" or "!pickup")
            return await UseWorkshopAsync(connection, session, actor, args);
        if (verb is not ("!craft" or "!trade" or "!harvest")) return false;
        if (session.Private is not { } state || !CanExchange(session) || session.Sale != null)
            return Reply("Finish your current transaction first.");
        int visible = LobbyProtocol.SlotCount(state.Backpack);
        if (verb == "!harvest")
        {
            if (args.Length != 3 || !Number(args[1], out int x) || !Number(args[2], out int y) ||
                session.Field(actor.LocationId) is not { } field || !field.Tiles.TryGet(new(x, y), out var tile))
                return Reply("Use !harvest X Y next to a planted tile.");
            var result = await engine.ExecuteAsync(new CultivateFarm(session.Id, actor.MovementEpoch,
                FarmOperation.Harvest, [new(new(x, y), tile.Revision)], visible));
            return Reply(result.Kind == ResultKind.Applied ? "Harvested." : $"Harvest declined. {result.Error}");
        }
        int count = 1;
        if (args.Length is < 2 or > 3 || args.Length == 3 && (!Number(args[2], out count) || count is < 1 or > 999))
            return Reply("Use !craft spring-seeds 1 or !trade 831 1.");
        string id = verb == "!trade" ? "trade-" + args[1] : args[1].ToLowerInvariant();
        var recipe = CraftingRecipes.All.FirstOrDefault(r => r.Id == id);
        // Do not expose synthetic recipes or allow a trade to bypass its station.
        if (recipe == null || (verb == "!trade" ? recipe.Station == null : recipe.Skill == null))
            return Reply("Unknown recipe or trade.");
        var crafted = await engine.ExecuteAsync(new CraftItem(session.Id, id, count, state.Backpack.Version)
            { VisibleSlots = visible });
        return Reply(crafted.Kind == ResultKind.Applied ? $"Received {recipe.Output.Quantity * count} x {recipe.Output.DefinitionId}."
            : $"Request declined. {crafted.Error}");

        bool Reply(string message)
        {
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, message));
            return true;
        }
    }
}
