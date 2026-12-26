using ValleyServer.Standalone;
using static System.FormattableString;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    private static readonly (string Id, string English, string Chinese)[] Counters =
    [
        ("SeedShop", "Seeds", "杂货店"), ("FishShop", "Fish", "鱼店"),
        ("ScienceHouse", "Carpenter", "木匠店"), ("AnimalShop", "Ranch", "牧场"),
        ("Blacksmith", "Smith", "铁匠铺"), ("SandyHouse", "Oasis", "绿洲"),
        ("Forest", "Cart", "旅行货车"), ("Town", "Strawberries", "草莓摊")
    ];
    private static readonly string[] Weekdays = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    private static readonly string[] Seasons = ["Spring", "Summer", "Fall", "Winter"];

    private static string Hour(int clock) => Invariant($"{clock / 100:D2}:{clock % 100:D2}");

    private static string Shops(Calendar date, bool forecast, bool zh)
    {
        string heading = forecast ? zh ? "明日营业" : "Tomorrow" : zh ? "今日营业 · *营业中" : "Today · *open now";
        var names = new List<string> { heading };
        foreach (var (id, english, chinese) in Counters)
        {
            if (RetailCatalog.CounterHours(id, date.DayId) is not { } slot) continue;
            bool open = !forecast && date.TimeOfDay >= slot.Opens && date.TimeOfDay < slot.Closes;
            names.Add((open ? "*" : "") + (zh ? chinese : english) + $" {Hour(slot.Opens)}–{Hour(slot.Closes)}");
        }
        return string.Join(" · ", names);
    }

    private static string WeatherName(WeatherKind kind, bool zh) => !zh ? kind.ToString() : kind switch
    {
        WeatherKind.Rain => "雨", WeatherKind.Storm => "雷雨", WeatherKind.Wind => "风",
        WeatherKind.Snow => "雪", _ => "晴"
    };

    internal static string? DayGuide(ChatInput input, Calendar date, DailyConditions? conditions)
    {
        if (input.Recipient != 0 || !input.Text.StartsWith('!')) return null;
        var words = input.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string query = words[0].ToLowerInvariant();
        if (query is not ("!today" or "!tomorrow" or "!shops")) return null;
        bool zh = input.Language == "zh";
        if (words.Length > 1 && !(query == "!shops" && words.Length == 2 &&
            words[1].Equals("tomorrow", StringComparison.OrdinalIgnoreCase)))
            return "!today · !tomorrow · !shops · !shops tomorrow";
        bool tomorrow = query == "!tomorrow" || words.Length == 2;
        if (tomorrow)
        {
            if (date is { Year: int.MaxValue, Season: 3, Day: 28 }) return zh ? "已到日历上限" : "Calendar limit reached";
            date = date.NextMorning();
        }
        if (query == "!shops") return Shops(date, tomorrow, zh);

        int weekday = (int)((date.DayId - 1) % 7);
        string label = zh ? $"第{date.Year}年 {"春夏秋冬"[date.Season]}{date.Day}日 周{"一二三四五六日"[weekday]}"
            : $"Y{date.Year} {Seasons[date.Season]} {date.Day} {Weekdays[weekday]}";
        var fields = new List<string> { tomorrow ? (zh ? "明日 " : "Tomorrow ") + label : $"{label} {Hour(date.TimeOfDay)}" };
        // These are the same readings as the latest synchronized world. A
        // modified forecast must not change today's weather or reveal future luck.
        if (conditions != null)
        {
            foreach (var region in new[] { WeatherRegion.Farm, WeatherRegion.Town })
            {
                var info = conditions.Regions[region];
                var reading = tomorrow ? info.Forecast : info.Today;
                if (reading.DayId != date.DayId) continue;
                string where = !zh ? region.ToString() : region == WeatherRegion.Farm ? "农场" : "小镇";
                fields.Add(where + " " + WeatherName(reading.Kind, zh));
            }
            if (!tomorrow && conditions.Luck.DayId == date.DayId)
                fields.Add((zh ? "运气 " : "Luck ") + Invariant($"{conditions.Luck.Value:+0.000;-0.000;0.000}"));
        }
        foreach (var person in ResidentProfile.All.Where(p => p.IsBirthday(date)))
            fields.Add((zh ? "生日 " : "Birthday ") + person.Name);
        if (RetailCatalog.CounterHours("Forest", date.DayId) != null) fields.Add(zh ? "旅行货车" : "Cart");
        if (RetailCatalog.CounterHours("Town", date.DayId) != null) fields.Add(zh ? "草莓摊" : "Strawberry stall");
        fields.Add(tomorrow ? "!shops tomorrow" : "!shops");
        return string.Join(" · ", fields);
    }

    internal static string PersonalStats(PrivatePlayerState player, bool zh)
    {
        var vitals = player.Vitals;
        string wallet = player.WalletMode == WalletMode.Shared ? zh ? "共享" : "Shared" : zh ? "个人" : "Personal";
        string skillNames = zh ? "耕种/采矿/战斗/采集/钓鱼" : "Farm/Mine/Combat/Forage/Fish";
        string levels = string.Join("/", Levels.Select(skill => player.Skills[skill].Level));
        return $"#{player.PlayerId} · HP {vitals.Health}/{vitals.MaxHealth} · " + (zh ? "体力 " : "Energy ") +
            Invariant($"{vitals.Stamina:0.##}/{vitals.MaxStamina:0.##} · {wallet} {player.Gold}g · ") +
            $"{skillNames} {levels} · " + (zh ? "最深矿层 " : "Deepest floor ") + player.DeepestMineFloor;
    }
}
