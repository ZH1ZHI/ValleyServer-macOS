using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    private static readonly Dictionary<string, (string Name, string Room)> ResidentLabels = new()
    {
        ["Pierre"] = ("皮埃尔", "杂货店"), ["Emily"] = ("艾米丽", "酒吧"),
        ["Willy"] = ("威利", "鱼店"), ["Harvey"] = ("哈维", "诊所"),
        ["Marnie"] = ("玛妮", "牧场"), ["Shane"] = ("谢恩", "牧场"),
        ["Clint"] = ("克林特", "铁匠铺"), ["Robin"] = ("罗宾", "木匠店"),
        ["Demetrius"] = ("德米特里厄斯", "木匠店"), ["Sam"] = ("山姆", "山姆家"),
        ["Haley"] = ("海莉", "海莉家")
    };

    private static ResidentProfile? FindResident(string[] args) => args.Length == 2
        ? ResidentProfile.All.FirstOrDefault(r => r.Name.Equals(args[1], StringComparison.OrdinalIgnoreCase) ||
            ResidentLabels[r.Name].Name == args[1])
        : null;

    internal static string ResidentLocation(string[] args, bool zh, Calendar date, DailyConditions? weather,
        IReadOnlyDictionary<string, LocationDefinition> rooms)
    {
        if (FindResident(args) is not { } profile)
            return (zh ? "!find 皮埃尔 · " : "!find Pierre · ") + string.Join(", ", ResidentProfile.All.Select(r =>
                zh ? ResidentLabels[r.Name].Name : r.Name));
        if (weather == null) return zh ? "日程同步中，请稍后重试。" : "Waiting for the current schedule.";
        foreach (var room in rooms.Values)
        {
            var person = ResidentSchedule.ResidentsAt(room.Id, date, weather).FirstOrDefault(r => r.Name == profile.Name);
            if (person == null || !room.Contains(new(person.X, person.Y))) continue;
            var label = ResidentLabels[person.Name];
            var parts = new List<string> { zh ? label.Name + " · " + label.Room : person.Name,
                $"{room.Id} {person.X},{person.Y}" };
            var exit = Travel.FrontExit(room.Id);
            if (rooms.TryGetValue(exit.Destination, out var outside) && outside.Contains(new(exit.ToX, exit.ToY + .25)))
                parts.Add((zh ? "门外 " : "Outside ") + $"{exit.Destination} {exit.ToX},{exit.ToY}");
            if (person.Name is "Pierre" or "Willy" or "Marnie" or "Robin" or "Clint")
                parts.Add(RetailCatalog.CounterHours(room.Id, date.DayId) is { } hours
                    ? (zh ? "今日柜台 " : "Counter today ") + $"{Hour(hours.Opens)}–{Hour(hours.Closes)}"
                    : zh ? "今日柜台休息" : "Counter closed today");
            parts.Add("!where");
            return string.Join(" · ", parts);
        }
        return zh ? "此存档未找到该居民。" : "This resident is unavailable on this farm.";
    }

    internal static (string Id, string Name) SuggestedGift(ResidentProfile profile)
    {
        var item = Objects[profile.PreferredItem];
        return (Qualified(item), item.Name);
    }

    private static int Until(ResidentProfile resident, long day) =>
        (resident.Season * 28 + resident.Day - 1 - (int)((day - 1) % 112) + 112) % 112;

    private static string Birthday(ResidentProfile resident, long day) =>
        Until(resident, day) == 0 ? "Today 今日" : $"{resident.SeasonName} {resident.Day} (+{Until(resident, day)}d)";

    internal static string NearbyBirthdays(long day) => string.Join(" · ", ResidentProfile.All
        .OrderBy(r => Until(r, day)).Take(3).Select(r => $"{r.Name} {Birthday(r, day)}"));

    internal static string FriendStatus(PrivatePlayerState state, string[] args)
    {
        if (args.Length == 1)
            return $"Birthdays 生日 · {NearbyBirthdays(state.DayId)} · !friends Pierre";
        var profile = FindResident(args);
        if (profile == null) return "!friends Pierre · " + string.Join(", ", ResidentProfile.All.Select(r => r.Name));
        var bond = state.Friendships.FirstOrDefault(b => b.Name == profile.Name);
        int points = bond?.Points ?? 0;
        string today = bond?.Gifted == true ? "sent 已送" : $"{bond?.GiftsThisWeek ?? 0}/2";
        return $"{profile.Name} · {points}/100 ({profile.ClientPoints(points) / 250} hearts) · " +
            $"Gift 送礼 {today} · {SuggestedGift(profile).Name} · Birthday 生日 {Birthday(profile, state.DayId)}";
    }
}

internal sealed partial class LobbyServer
{
    private async Task<bool> ApplyFriendQueryAsync(NetConnection connection, PeerSession session,
        OnlinePlayer actor, ChatInput chat)
    {
        if (chat.Recipient != 0 || !chat.Text.StartsWith('!')) return false;
        var args = chat.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (args[0].Equals("!find", StringComparison.OrdinalIgnoreCase))
        {
            var found = LobbyProtocol.ResidentLocation(args, chat.Language == "zh", session.Date,
                session.Conditions, session.Destinations);
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, found));
            return true;
        }
        if (!args[0].Equals("!friends", StringComparison.OrdinalIgnoreCase)) return false;
        if (await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is { } state)
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, LobbyProtocol.FriendStatus(state, args)));
        return true;
    }
}
