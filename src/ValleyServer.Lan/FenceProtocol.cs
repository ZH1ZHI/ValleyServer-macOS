using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    private const int OpenGate = 88;

    // A placed fence is a Fence, while the same item in a bag is an Object.
    // Client health and random visual orientation do not carry authority.
    internal static string? ReadNewFence(ref NetReader r, Position tile)
    {
        if (r.Int32() != 0 || r.Int32() != -8 || !r.Boolean()) return null;
        string name = r.String(16);
        int index = r.Int32();
        if (index is not (322 or 325) || r.Boolean() || !r.Boolean() ||
            r.String(3) != (index == 322 ? "322" : "325") || name != (index == 322 ? "Wood Fence" : "Gate") ||
            r.Int32() != 1 || r.Int32() != 0 || r.Boolean() || r.Int32() != 0 ||
            r.Single() != tile.X || r.Single() != tile.Y || r.Int64() != 0 || !r.Boolean() || !r.Match("Crafting"u8) ||
            !r.Boolean() || !r.Boolean() || r.Boolean() || r.Boolean() || r.Boolean() || !r.Boolean() ||
            r.Int32() != 0 || r.Int32() != 1 || r.Int32() != -300 || r.Int32() != 0 ||
            r.Int32() != 0 || r.Boolean()) return null;
        r.Boolean(); // flipped
        if (r.Boolean() || r.Int16() != 0 || r.Int16() != 0 || r.Boolean() || r.Int32() != 0 ||
            r.Int32() != tile.X * 64 || r.Int32() != tile.Y * 64 || r.Int32() != 64 || r.Int32() != 64 ||
            r.Int64() != 0) return null;
        float health = r.Single(), maximum = r.Single();
        if (health <= 0 || maximum <= 0 || health > 2 * maximum || r.Int32() != 0) return null;
        bool gate = r.Boolean();
        if (r.Boolean() || !r.Valid || !gate && index != 322) return null;
        return gate ? "gate" : "fence";
    }

    internal static ObjectAction? ReadFenceAction(ref NetReader body)
    {
        var fields = body.Fields(NetSchema.Fence);
        if (fields.Has(44) && fields.Only(44))
            return body.Int32() switch { 0 => ObjectAction.CloseGate, OpenGate => ObjectAction.OpenGate, _ => null };
        if (fields.Has(46) && fields.Only(46) && body.Boolean()) return ObjectAction.Repair;
        return null;
    }

    private static void WriteFence(BinaryWriter w, WorldObjectState obj, FixtureState fixture)
    {
        bool gate = fixture.Kind == FixtureKind.Gate;
        var item = Objects[gate ? "gate" : "fence"];
        w.Write((byte)0);
        ItemHeader(w, obj.ReturnItem, "Fence", item.Category, item.Name, item.Index, gate ? "325" : "322");
        w.Write((float)obj.Position.X); w.Write((float)obj.Position.Y);
        w.Write(0L); Text(w, "Crafting");
        w.Write(true); w.Write(true); Zeros(w, 3); w.Write(true);
        w.Write(0); w.Write(1); w.Write(-300); w.Write(0);
        Zeros(w, 16); // rendering flags, empty machine fields and timer
        w.Write((int)obj.Position.X * 64); w.Write((int)obj.Position.Y * 64); w.Write(64); w.Write(64);
        Zeros(w, 8);
        WriteFenceState(w, fixture);
    }

    private static void WriteFenceState(BinaryWriter w, FixtureState fixture)
    {
        w.Write((float)fixture.Durability);
        w.Write((float)FixtureState.Life);
        w.Write(fixture.Open ? OpenGate : 0);
        w.Write(fixture.Kind == FixtureKind.Gate);
        w.Write(false);
    }
}
