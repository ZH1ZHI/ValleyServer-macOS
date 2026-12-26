using System.Text;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class DayGuideTests
{
    public static void Run()
    {
        var id = Guid.NewGuid();
        static string Query(Calendar date, string input, DailyConditions? weather = null, string language = "en") =>
            LobbyProtocol.DayGuide(new(0, language, input), date, weather)!;
        var winter = new Calendar(1, 3, 28, 2550);
        var weather = DailyConditions.Create(id, winter.DayId);
        weather = weather with
        {
            Regions = weather.Regions
                .SetItem(WeatherRegion.Farm, new(new(112, WeatherKind.Snow, 0), new(113, WeatherKind.Rain, 2)))
                .SetItem(WeatherRegion.Town, new(new(112, WeatherKind.Wind, 0), new(113, WeatherKind.Storm, 1))),
            Luck = new(112, -.019m, 1)
        };
        var today = Query(winter, "!today", weather);
        var forecast = Query(winter, "!Tomorrow", weather);
        Check(today.Contains("Y1 Winter 28 Sun 25:50") && today.Contains("Farm Snow") && today.Contains("Town Wind") &&
            today.Contains("Luck -0.019") && today.Contains("Cart") && !today.Contains("Rain"), "current conditions");
        Check(forecast.Contains("Y2 Spring 1 Mon") && forecast.Contains("Farm Rain") && forecast.Contains("Town Storm") &&
            !forecast.Contains("Luck") && !forecast.Contains("Cart"), "forecast and new year");
        var next = Query(winter.NextMorning(), "!today", DailyConditions.Create(id, 113, weather), "zh");
        Check(next.Contains("第2年 春1日 周一") && next.Contains("农场 雨") && next.Contains("小镇 雷雨"),
            "forecast not reflected in morning");
        Check(LobbyProtocol.DayGuide(new(2, "zh", "!today"), winter, weather) == null &&
            LobbyProtocol.DayGuide(new(0, "en", "!shopsX"), winter, weather) == null &&
            Query(winter, "!shops later").Contains("!shops tomorrow") &&
            Query(new(int.MaxValue, 3, 28, 600), "!tomorrow").Contains("limit"), "routing and calendar boundaries");

        foreach (var resident in ResidentProfile.All)
        {
            var birthday = new Calendar(2, resident.Season, resident.Day, 600);
            Check(Query(birthday, "!today").Contains("Birthday " + resident.Name), "missing birthday " + resident.Name);
        }

        string Hours(int time) => Query(new(2, 0, 5, time), "!shops");
        Check(Hours(600).Contains("*Cart") && !Hours(850).Contains("*Seeds") && Hours(900).Contains("*Ranch") &&
              Hours(1550).Contains("*Smith") && !Hours(1600).Contains("*Ranch") && !Hours(1600).Contains("*Smith") &&
              Hours(1650).Contains("*Carpenter") && !Hours(1700).Contains("*Carpenter") &&
              !Hours(2000).Contains("*Cart") && Hours(2340).Contains("*Oasis") && !Hours(2350).Contains("*Oasis") &&
              !Query(winter, "!shops tomorrow").Contains('*'), "counter clock boundaries");
        Calendar date = new(1, 0, 1, 600);
        for (int i = 1; i <= 224; i++, date = date.NextMorning())
        {
            var current = date with { TimeOfDay = 930 };
            string shops = Query(current, "!shops");
            foreach (var (name, map, product) in new[]
            {
                ("Carpenter", "ScienceHouse", "wood"), ("Ranch", "AnimalShop", "cc-178"),
                ("Strawberries", "Town", "seed-745")
            })
                Check(shops.Contains("*" + name) ==
                    (RetailCatalog.UnitPrice(map, product, false, ItemQuality.Normal, i) > 0), "counter schedule " + name);
            Check(shops.Contains("*Cart") == TravelingCart.Visits(i), "cart visit");
            foreach (string lang in new[] { "zh", "en" })
            {
                var readings = DailyConditions.Create(id, i);
                foreach (string cmd in new[] { "!today", "!tomorrow", "!shops", "!shops tomorrow" })
                {
                    string response = Query(current, cmd, readings, lang);
                    Check(response.Length <= 256 && Encoding.UTF8.GetByteCount(response) < 512, "notice too long");
                }
            }
        }
        Console.WriteLine("PASS two years of counter hours, regional forecasts, birthdays, language and private day queries");
    }
}
