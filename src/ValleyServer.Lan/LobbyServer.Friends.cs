using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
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
        var profile = args.Length == 2 ? ResidentProfile.All.FirstOrDefault(
            r => r.Name.Equals(args[1], StringComparison.OrdinalIgnoreCase)) : null;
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
        if (!args[0].Equals("!friends", StringComparison.OrdinalIgnoreCase)) return false;
        if (await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is { } state)
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, LobbyProtocol.FriendStatus(state, args)));
        return true;
    }
}
