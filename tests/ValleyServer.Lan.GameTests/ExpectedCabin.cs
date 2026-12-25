using Microsoft.Xna.Framework;

// Independent observations of the client-facing layout. This assembly has no
// reference to the server project or to its placement calculations.
internal static class ExpectedCabin
{
    private static readonly Point[] Four = { new(5, 5), new(9, 5), new(5, 9), new(9, 9) };
    private static readonly Point[] Eight =
        { new(5, 5), new(10, 5), new(5, 9), new(10, 9), new(2, 5), new(7, 5), new(2, 9), new(7, 9) };

    internal static Point[] Beds(int count) => count == 4 ? Four : Eight;

    internal static Vector2 Wake(int count, long role)
    {
        var bed = Beds(count)[role - 1];
        int x = bed.X switch { 2 => 2, 5 => 4, 7 => 7, 9 => 8, 10 => 9, _ => -1 };
        return new Vector2(x, bed.Y + .5f) * 64;
    }
}
