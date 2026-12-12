using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class WorldProtocolTests
{
    public static byte[] Warp(long id, string location, int x, int y, byte flags)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write((byte)5); w.Write(id); w.Write(6 + location.Length);
        w.Write((short)x); w.Write((short)y); w.Write(location); w.Write(flags);
        return stream.ToArray();
    }

    public static void CheckWeather(byte[] frame, uint tick, RegionalWeather weather, Calendar? date = null)
    {
        var r = NetReader.Frame(frame, 12, LobbyProtocol.HostId, out _);
        var mask = r.Root(56, out var version);
        if (version != new NetVersion(tick, 0) || !mask.Only(9, 10, 11, 12, 13, 17, 18, 19, 20, 21, 22))
            throw new Exception("world version");
        for (int i = 9; i <= 13; i++) if (mask.Has(i) != (date != null)) throw new Exception("date field");
        if (date != null && (r.Int32() != date.Year || r.Int16() != date.Season || r.Int32() != date.Day ||
            r.Int32() != date.TimeOfDay || r.Int32() != date.DayId)) throw new Exception("calendar");
        for (int i = 17; i <= 22; i++) if (!mask.Has(i)) throw new Exception("weather mask");
        if (r.Byte() != 0 || r.Byte() != 1 || r.String(7) != "Default" || r.Byte() != 0)
            throw new Exception("location weather update");
        var entry = r.Block();
        if (entry.Boolean()) throw new Exception("weather reference replacement");
        var value = entry.Block();
        string name(WeatherKind kind) => kind == WeatherKind.Sunny ? "Sun" : kind.ToString();
        void Flags(ref NetReader reader)
        {
            if (reader.Boolean() != (weather.Today.Kind is WeatherKind.Rain or WeatherKind.Storm) ||
                reader.Boolean() != (weather.Today.Kind == WeatherKind.Snow) ||
                reader.Boolean() != (weather.Today.Kind == WeatherKind.Storm) ||
                reader.Boolean() != (weather.Today.Kind == WeatherKind.Wind)) throw new Exception("weather flags");
        }
        if (!entry.End || value.Byte() != 8 || value.Byte() != 255 || !value.Boolean() ||
            value.String(8) != name(weather.Forecast.Kind) || !value.Boolean() ||
            value.String(8) != name(weather.Today.Kind)) throw new Exception("weather object");
        Flags(ref value);
        Flags(ref r);
        if (value.Boolean() || value.Int32() != 0 || !value.End || !r.Boolean() ||
            r.String(8) != name(weather.Forecast.Kind) || !r.End) throw new Exception("forecast");
    }

    public static void CheckLuck(byte[] frame, uint tick, decimal luck)
    {
        var r = NetReader.Frame(frame, 13, LobbyProtocol.HostId, out _);
        var fields = r.Root(77, out var version);
        if (version.Host != tick || !fields.Has(28) || !fields.Only(28) ||
            BitConverter.Int64BitsToDouble(r.Int64()) != (double)luck || !r.End) throw new Exception("team luck");
    }

    public static async Task Conditions()
    {
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: LobbySnapshot.NewFarm());
        await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
        await engine.SetWeatherForecastAsync(new(WeatherRegion.Town, WeatherKind.Sunny, 1, 0));
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(2, Warp(2, "Town", 43, 60, 36));
        await lan.Expect(2, 3);
        var before = (await engine.InspectAsync()).World.Conditions;
        CheckWeather(await lan.Expect(2, 12), 1, before.Regions[WeatherRegion.Town]);
        await lan.Expect(1, 0, 2);
        await engine.SetWeatherForecastAsync(new(WeatherRegion.Town, WeatherKind.Wind, 1,
            before.Regions[WeatherRegion.Town].Forecast.Version));
        await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Storm, 1,
            before.Regions[WeatherRegion.Farm].Today.Version));
        var luck = before.Luck.Value == 0.033m ? -0.012m : 0.033m;
        await engine.SetDailyLuckAsync(new(luck, 1, before.Luck.Version));
        var after = (await engine.InspectAsync()).World.Conditions;
        CheckWeather(await lan.Expect(2, 12), 2, after.Regions[WeatherRegion.Town]);
        CheckWeather(await lan.Expect(1, 12), 1, after.Regions[WeatherRegion.Farm]);
        foreach (int id in new[] { 1, 2 }) CheckLuck(await lan.Expect(id, 13), 1, luck);
        lan.Send(2, Warp(2, "Farm", 61, 17, 32));
        CheckWeather(await lan.Expect(2, 12), 3, after.Regions[WeatherRegion.Farm]);
        Console.WriteLine("PASS independent regional forecasts and weather, shared luck and cached weather on return");
    }

    public static void Decode()
    {
        var town = Convert.FromHexString("0501000000000000000A0000002000370004546F776E24");
        if (WarpRequest.Read(town, 1) != new WarpRequest("Town", new Position(32, 55), 2, true) ||
            WarpRequest.Read(town, 2) != null ||
            WarpRequest.Read(Warp(1, "Farm", 60, 17, 32), 1) is not { NeedsMap: false } ||
            WarpRequest.Read(Warp(1, "Cabin", 4, 8, 33), 1) is not { Location: "Cabin" })
            throw new Exception("warp decoding");
        foreach (var invalid in new[] { town[..^1], Warp(1, "UnopenedInterior", 5, 5, 32), Warp(1, "Farm", -1, 3, 32),
            Warp(1, "Farm", 80, 0, 32), Warp(1, "Cabin", 5, 8, 32), Warp(1, "Town", 4, 8, 48) })
            if (WarpRequest.Read(invalid, 1) != null) throw new Exception("invalid warp");
        Console.WriteLine("PASS warp identity, length, map, flags and tile bounds");
    }
}
