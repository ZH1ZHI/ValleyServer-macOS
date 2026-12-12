using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // The supported outdoor maps share the client's Default weather context.
    // Select the region per viewer whenever the viewer changes maps.
    internal static WeatherRegion Region(string scene) =>
        ClientMap.Supported.TryGetValue(scene, out var map) ? map.Region : WeatherRegion.Farm;

    private static void WriteDate(BinaryWriter w, Calendar date)
    {
        w.Write(date.Year);
        w.Write((short)date.Season);
        w.Write(date.Day);
        w.Write(date.TimeOfDay);
        w.Write((int)Math.Min(int.MaxValue, date.DayId));
    }

    private static void WriteWeather(BinaryWriter w, RegionalWeather weather)
    {
        Text(w, WeatherName(weather.Forecast.Kind));
        Text(w, WeatherName(weather.Today.Kind));
        WriteWeatherFlags(w, weather.Today.Kind);
        w.Write(false); // green rain
        w.Write(0); // dry days
    }

    internal static byte[] WorldConditions(uint tick, RegionalWeather weather, Calendar? date = null) =>
        Frame(12, w => w.Root(new(tick, 0), fields =>
        {
            if (date != null)
            {
                fields.Fields(NetSchema.World, 9, 10, 11, 12, 13, 17, 18, 19, 20, 21, 22);
                WriteDate(fields, date);
            }
            else fields.Fields(NetSchema.World, 17, 18, 19, 20, 21, 22);
            fields.Edit(NetEdit.Update, default, key => key.Write("Default"), entry =>
            {
                entry.Write(false);
                entry.Block(v =>
                {
                    v.Fields(8, 0, 1, 2, 3, 4, 5, 6, 7);
                    WriteWeather(v, weather);
                });
            });
            WriteWeatherFlags(fields, weather.Today.Kind);
            Text(fields, WeatherName(weather.Forecast.Kind));
        }), HostId);

    // DaysPlayed in the synthetic host profile belongs to the XML portion
    // of its farmer root. Its version is independent of every playable farmer.
    internal static byte[] HostDay(uint tick, long day, bool centerIntroduced = false,
        RestorationState? hostProgress = null) => Frame(0, w =>
    {
        var revision = new NetVersion(tick, 0);
        w.Write(HostId);
        revision.Write(w, root: true);
        w.Write(true);
        w.Block(b => WritePreview(b, new(HostId, ServerName, "FarmHouse", 2),
            Math.Min(day, int.MaxValue), revision: revision, centerIntroduced: centerIntroduced,
            hostProgress: hostProgress));
    }, HostId);

    internal static byte[] TeamLuck(NetVersion version, decimal luck) =>
        Frame(13, w => w.Root(version, fields =>
        {
            fields.Fields(NetSchema.Team, 28);
            fields.Write((double)luck);
        }), HostId);
}
