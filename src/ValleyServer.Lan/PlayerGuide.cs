using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Read-only replies use the sender's chat language and are sent only to that
// connection. Do not intercept direct messages, even when they start with !.
internal static partial class LobbyProtocol
{
    internal static string? PlayerGuide(OnlinePlayer actor, ChatInput chat)
    {
        if (chat.Recipient != 0 || !chat.Text.StartsWith('!')) return null;
        bool zh = chat.Language == "zh";
        if (chat.Text.Equals("!where", StringComparison.OrdinalIgnoreCase))
        {
            var (x, y) = actor.StandingTile();
            string axes = zh ? "向右 X 增大，向下 Y 增大" : "X grows right, Y grows down";
            return $"{actor.LocationId} · {x} {y} · {axes} · !help";
        }
        string[] args = chat.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (args.Length < 1 || !args[0].Equals("!help", StringComparison.OrdinalIgnoreCase)) return null;
        return (args.Length == 2 ? args[1].ToLowerInvariant() : "") switch
        {
            "day" => zh
                ? "!today 看天气、运气和生日 · !tomorrow 查明日预报 · !shops 查营业时间 · !shops tomorrow 查明日营业 · !me 查角色状态"
                : "!today for weather, luck and birthdays · !tomorrow for the forecast · !shops or !shops tomorrow for hours · !me for personal stats",
            "farm" => (zh ? "农场 · 用 !where 查脚下坐标" : "Farm · !where shows your tile") +
                " · !harvest X Y · !scythe · !plant oak X Y · !craft tapper · !tap X Y · !untap X Y",
            "ranch" => (zh ? "先用 !ranch 查建筑，进屋用 !animals 查编号" : "!ranch for sites · !animals indoors for IDs") +
                " · !build coop X Y · !build barn X Y · !build well X Y · !upgrade X Y · !animal chicken X Y · !door X Y open/close · !pet ID · !feed ID · !collect ID · !breed ID on/off · !help coop · !help layout",
            "coop" => zh
                ? "大型或豪华鸡舍 · 手持鸡蛋或鸭蛋使用孵化器，或靠近后用 !incubate 1 投入背包第 1 格的蛋。!incubate 查时间。到期腾出空位再进门，投蛋者用 !animals 查编号，靠近幼崽后用 !name 编号 名字。"
                : "Big or Deluxe Coop · Use a chicken or duck egg on the incubator or stand near it and type !incubate 1 for slot 1. Check !incubate for time. Re-enter with a free stall. The owner can use !animals then !name ID NAME near the chick.",
            "layout" => (zh ? "站在建筑旁，坐标取左上角，拆除需二次确认且不退款" :
                "Stand nearby. Use top-left tiles. Demolition needs confirmation and has no refund") +
                " · !ranch · !ranch move X Y NEW_X NEW_Y · !ranch demolish X Y",
            "machines" => (zh ? "背包从第 1 格开始" : "Slots start at 1") +
                " · !craft furnace · !place furnace X Y · !load X Y 1 · !machine X Y · !take X Y · !pickup X Y",
            "mine" => (zh ? "矿井里领工具，下层后查看目标和矿点" : "Get tools at the mine, check targets and ore below") +
                " · !sword · !pickaxe · !mine · !attack · !mine X Y",
            "smith" => zh
                ? "铁匠铺 09:00–16:00 · !smith 4 查看背包第 4 格报价 · !smith 4 copper 确认 · 两晚后 !smith take 取回"
                : "Smith 09:00–16:00 · !smith 4 for a quote on slot 4 · !smith 4 copper to order · !smith take after two nights",
            "shop" => (zh ? "在柜台输入物品号和数量" : "At the counter, use an item number and quantity") +
                " · !buy 472 1 · !sell 24 1 · " + (zh ? "姜岛南部" : "Island South") + " · !trade 831 1",
            "tasks" => (zh ? "个人 !quest · 团队 !order" : "Personal !quest · Team !order") +
                " · wood / harvest / fish / hunt · !quest take wood · !quest submit wood · !quest claim wood · !order take fish",
            "mail" => (zh ? "寄件立即扣物，次日送达" : "Sending spends items now for next-day delivery") +
                " · !mail · !mail players · !mail send 2 wood 1 · !mail read 1 · !mail claim 1",
            "friends" => zh
                ? "!find 皮埃尔 查居民和门口坐标 · !friends 查生日 · !friends list 查姓名 · !friends 皮埃尔 查好感与建议礼物。每日一份，通常每周两份。"
                : "!find Pierre for the current spot and entrance · !friends for birthdays · !friends list for names · !friends Pierre for hearts and a gift idea. One gift a day, usually two a week.",
            _ => (zh ? "帮助 · !where 查坐标 · 输入 !help farm 或替换最后一词" :
                "Guide · !where shows your tile · Try !help farm or pick a topic") +
                " · day / farm / ranch / coop / machines / mine / shop / smith / tasks / mail / friends"
        };
    }
}
