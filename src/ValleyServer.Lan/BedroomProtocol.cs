using System.Security.Cryptography;
using System.Text;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // A bed occupies 2x3 tiles. The engine stores its interaction tile.
    internal static List<Position> VisibleBeds(EntryMapSnapshot snapshot)
    {
        var beds = new List<Position>();
        foreach (var spot in snapshot.CabinBeds)
        {
            if (spot.X is < 2 or > 10 || spot.Y is < 5 or > 9 ||
                spot.X != Math.Truncate(spot.X) || spot.Y != Math.Truncate(spot.Y)) continue;
            if (beds.Any(b => Math.Abs(b.X - spot.X) < 2 && Math.Abs(b.Y - spot.Y) < 3) ||
                snapshot.Chests.Any(c => c.LocationId == "Cabin" && c.Position.X >= spot.X - 1 &&
                    c.Position.X <= spot.X && Math.Abs(c.Position.Y - spot.Y) <= 1)) continue;
            beds.Add(spot);
        }
        return beds;
    }

    private static void WriteBeds(BinaryWriter w, EntryMapSnapshot snapshot)
    {
        var beds = VisibleBeds(snapshot);
        w.Write(beds.Count);
        foreach (var spot in beds)
        {
            int x = (int)spot.X - 1, y = (int)spot.Y - 1;
            var key = FormattableString.Invariant($"{snapshot.WorldId:N}/cabin/bed/{x}/{y}");
            w.Write(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
            w.Write((byte)0);
            Reference(w, "StardewValley.Objects.BedFurniture");
            w.Write(0); w.Write(0); Text(w, "Bed");
            w.Write(2048); w.Write(false); Text(w, "2048");
            w.Write(1); w.Write(0); w.Write(false); w.Write(0);
            w.Write((float)x); w.Write((float)y);
            w.Write(0L); w.Write(false); w.Write(false); w.Write(true); Zeros(w, 4);
            w.Write(0); w.Write(5000); w.Write(-300); w.Write(0);
            Zeros(w, 7 + 2 + 2 + 1 + 4);
            Bounds();
            Zeros(w, 8);
            w.Write(15); w.Write(1); w.Write(0); w.Write(0);
            w.Write(x * 64f); w.Write((y - 1) * 64f);
            // Rectangles refer to the installed client's furniture sheet.
            for (int i = 0; i < 2; i++) { w.Write(0); w.Write(1024); w.Write(32); w.Write(64); }
            Bounds();
            w.Write(false); w.Write(0); w.Write((short)-1); w.Write(-1L);

            void Bounds() { w.Write(x * 64); w.Write(y * 64); w.Write(128); w.Write(192); }
        }
    }
}
