using System.Globalization;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // Unflavored honey placed in a new cycle by the original client has
    // PreserveType.Honey with no flower. Reject a different parent or type.
    private static bool WildHoney(ref NetReader item)
    {
        item.Take(16);
        if (!item.Boolean() || item.String(5) != "Basic") return false;
        item.Take(54);
        if (!item.Boolean() || item.Int16() != 6 || !item.Boolean() || item.String(2) != "-1") return false;
        item.Take(6);
        return item.End;
    }

    private static void AddArtisanGoods()
    {
        foreach (var good in Workshop.Flavors.Values)
        {
            var raw = Objects[good.Source];
            string name = good.Kind == PreserveKind.Pickles ? "Pickled " + raw.Name : $"{raw.Name} {good.Kind}";
            int sprite = good.Kind switch
            {
                PreserveKind.Wine => 123, PreserveKind.Jelly => 130, PreserveKind.Pickles => 128, _ => 125
            };
            int food = good.Parent switch
            {
                "190" or "90" or "266" or "Carrot" => 30,
                "Powdermelon" or "Broccoli" or "SummerSquash" => 25,
                "256" or "272" or "248" => 8, "260" => 5, "271" or "889" => 1,
                "280" or "304" or "264" => 18, "284" or "274" => 12,
                "250" or "300" or "400" => 20, "254" => 45, "268" => 50, "832" => 55,
                "398" or "282" or "830" => 15, "454" or "252" or "276" or "262" => -300,
                _ => raw.Edibility > 0 ? raw.Edibility : 10
            };
            int edibility = food > 0
                ? (good.Kind is PreserveKind.Pickles or PreserveKind.Wine ? food * 7 / 4 : food * 2)
                : good.Kind switch
                {
                    PreserveKind.Wine => good.Value / 10, PreserveKind.Jelly => good.Value / 5,
                    PreserveKind.Pickles => good.Value / 4, _ => good.Value * 2 / 5
                };
            Objects.Add(good.ItemId, new(sprite, name, -26, good.Price, "Basic", edibility,
                good.Number.ToString(CultureInfo.InvariantCulture)));
        }
    }

    // Display only. Packed RGBA is never used to identify a product or determine its price.
    private static uint PreserveTint(string parent) => parent switch
    {
        "454" or "258" or "Powdermelon" or "889" => 0xffd78343,
        "406" or "398" or "272" or "266" or "284" => 0xff9a4789,
        "188" or "250" or "278" or "274" or "Broccoli" or "304" => 0xff53a541,
        "254" or "90" or "300" or "636" => 0xff9990ee,
        "613" or "400" or "282" or "638" or "637" or "252" or "256" or "260" or "264" => 0xff2229cf,
        "276" or "Carrot" or "634" or "635" or "280" or "834" => 0xff278bee,
        _ => 0xff22dcf8
    };

    private static string? ReadPreserve(ref NetReader item, int category, string name, string id)
    {
        if (category != -26) return null;
        // 1.6.15 Object fields 10..34, then the two fields which disambiguate
        // identical object IDs. Type, parent, internal name and ID must agree.
        item.Take(16);
        if (!item.Boolean() || item.String(5) != "Basic") return null;
        item.Take(54);
        if (!item.Boolean()) return null;
        int kind = item.Int16();
        if (kind is < 0 or > 3 || !item.Boolean()) return null;
        string parent = item.String(32);
        item.Take(11);
        if (!item.End) return null;
        string key = ((PreserveKind)kind).ToString().ToLowerInvariant() + "-" + parent;
        return Workshop.Flavors.ContainsKey(key) && Objects.TryGetValue(key, out var entry) &&
            entry.WireId == id && entry.Name == name ? key : null;
    }
}
