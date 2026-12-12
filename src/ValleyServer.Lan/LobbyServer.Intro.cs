using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// The game on the joining Mac owns the event. Only its network identifier
// travels over LAN. An ordinary town warp isn't a completion signal.
internal static class CenterIntro
{
    internal const string Event = "611439";

    internal static bool Eligible(WorldSnapshot world) =>
        world.Calendar.DayId >= 5 && world.Calendar.TimeOfDay is >= 800 and <= 1300 &&
        world.Conditions.Regions[WeatherRegion.Town].Today.Kind is not (WeatherKind.Rain or WeatherKind.Storm) &&
        world.TeamFlags.GetValueOrDefault(TravelProgress.Center)?.Value != TravelProgress.Enabled &&
        world.TeamFlags.GetValueOrDefault(TravelProgress.Practice)?.Value != TravelProgress.Enabled;

    internal static byte[] Request() => LobbyProtocol.Frame(4, w =>
    {
        w.Write(Event);
        w.Write(true); // local farmer
        w.Write(true); // notify host on completion
        w.Write(2); w.Write(54);
        w.Write(false); w.Write("Town");
    }, LobbyProtocol.HostId);

    internal static bool Completed(ReadOnlySpan<byte> packet, long player)
    {
        var r = NetReader.Frame(packet, 33, player, out _);
        return r.Byte() == 0 && r.String(32) == "Town" && !r.Boolean() && r.String(32) == Event && r.End;
    }
}

internal sealed partial class LobbyServer
{
    private sealed record PendingIntro(Guid Session, long Epoch, long Day, long Version, long Expires, bool Interior = false);
    private PendingIntro? intro;

    private async Task<bool> OfferIntroAsync(NetConnection connection, OnlinePlayer before, OnlinePlayer after)
    {
        if (intro?.Session == before.SessionId && after.LocationId != "Town") intro = null;
        if (before.LocationId != "BusStop" || after.LocationId != "Town" || after.Position != new Position(2, 54.25)
            || before.Position.X < 40 || before.Position.Y is < 21 or > 27) return true;
        var world = (await engine.InspectAsync()).World;
        if (!world.Locations.Any(l => l.Id == "CommunityCenter") || !CenterIntro.Eligible(world) || intro is { } active && active.Day == world.Calendar.DayId &&
            active.Expires > Environment.TickCount64) return true;
        if (!Send(connection, CenterIntro.Request())) return false;
        intro = new(after.SessionId, after.MovementEpoch, world.Calendar.DayId,
            world.TeamFlags.GetValueOrDefault(TravelProgress.Center)?.Version ?? 0, Environment.TickCount64 + 300_000);
        Console.WriteLine($"Offered community center introduction to player {after.PlayerId}");
        return true;
    }

    private async Task<bool> ShowIntroInteriorAsync(NetConnection connection, OnlinePlayer actor,
        LocationDefinition destination, PendingIntro pending)
    {
        var snapshot = await engine.GetActiveMapsAsync(actor.SessionId, actor.PlayerId);
        if (snapshot == null) return false;
        intro = pending with { Interior = true };
        return Send(connection, LobbyProtocol.ActivateMap(snapshot with
        {
            ResumeLocationId = destination.Id,
            Locations = [destination]
        }));
    }

    private async Task CompleteIntroAsync(OnlinePlayer actor)
    {
        if (intro is not { } pending || pending.Session != actor.SessionId || pending.Epoch != actor.MovementEpoch ||
            actor.LocationId != "Town" || pending.Expires <= Environment.TickCount64) return;
        intro = null;
        var world = (await engine.InspectAsync()).World;
        if (pending.Day != world.Calendar.DayId) return;
        var result = await engine.SetWorldFlagAsync(new(FlagTarget.Team, TravelProgress.Center,
            TravelProgress.Enabled, pending.Version, "town-introduction"));
        if (result.Kind != ResultKind.Applied) return;
        checkpoints?.Request();
        foreach (var (target, peerSession) in sessions)
            if (peerSession.Actor != null)
                peerSession.Host.Send(tick => Send(target, LobbyProtocol.HostDay(tick, pending.Day,
                    centerIntroduced: true, hostProgress: peerSession.Private?.Restoration)));
        Console.WriteLine($"Community center introduction completed by player {actor.PlayerId}");
    }
}
