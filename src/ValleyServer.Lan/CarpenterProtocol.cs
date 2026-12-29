using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// The lock, local cash prediction and completion event belong to Team.
// Currency is always a request. The engine prices the work independently.
internal sealed record CarpenterTeam(NetVersion Clock, bool Request, int Cost = 0, Guid ObjectId = default)
{
    public static CarpenterTeam? Read(ReadOnlySpan<byte> data, long player, WalletMode mode, NetVersion wallet)
    {
        var r = NetReader.Frame(data, 13, player, out _);
        var fields = r.Root(NetSchema.Team, out var clock);
        bool separate = mode == WalletMode.Separate;
        if (clock.Client == 0 || !fields.Has(9) || !fields.Only(9, separate ? 17 : 0, 21)) return null;
        int delta = fields.Has(0) ? r.Int32() : 0;
        var mutex = r.Fields(2);
        if (mutex.Has(1) && mutex.Only(1))
            return fields.Only(9) && r.Count(1) == 1 && r.UInt32() == 0 && r.Int64() == player && r.End
                ? new(clock, true) : null;
        if (!mutex.Has(0) || !mutex.Only(0) || r.Int64() != -1) return null;
        if (fields.Only(9) && r.End) return new(clock, false);
        if (separate && (!fields.Has(17) || !LobbyProtocol.ReadPersonalDebit(ref r, player, wallet, out delta)))
            return null;
        if (!fields.Has(21) || delta is >= 0 or int.MinValue || r.Count(1) != 1 || r.UInt32() != 0) return null;
        var e = r.Block();
        if (!r.End || !e.Match("Farm"u8) || e.Take(16) is not { Length: 16 } bytes ||
            e.Int64() != player || !e.End) return null;
        var id = new Guid(bytes);
        return id == Guid.Empty ? null : new(clock, false, -delta, id);
    }
}

internal sealed record ConstructionSite(NetVersion Clock, Guid Key, NetVersion Creation,
    Guid ObjectId, BuildingKind Kind, Position Tile)
{
    // If a locked peer selected another blueprint, repair its local preview
    // from a fresh baseline. Never consume the supplied replacement object.
    public static NetVersion? OtherPlacement(ReadOnlySpan<byte> data, long player)
    {
        var r = NetReader.Frame(data, 6, player, out _);
        if (r.Boolean() || !r.Match("Farm"u8)) return null;
        var fields = r.Root(NetSchema.Farm, out var clock);
        return fields.Has(39) && clock.Client > 0 ? clock : null;
    }

    // Read a bounded placement proposal. No client object is deserialized,
    // assigned a permanent identity or included in the farm snapshot.
    public static ConstructionSite? Read(ReadOnlySpan<byte> data, long player)
    {
        var r = NetReader.Frame(data, 6, player, out _);
        if (r.Boolean() || !r.Match("Farm"u8)) return null;
        var fields = r.Root(NetSchema.Farm, out var clock);
        if (clock.Client == 0 || !fields.Has(39) || !fields.Only(15, 22, 39)) return null;
        if (fields.Has(15)) r.Int32();
        if (fields.Has(22) && !LocationDelta.SkipAudio(ref r) ||
            !NetDictionary.Single(ref r, out var edit) || edit != NetEdit.Add ||
            r.Take(16) is not { Length: 16 } key) return null;
        var creation = r.Version();
        if (creation.Client == 0 || creation.Client > clock.Client || creation.Host > clock.Host ||
            r.Byte() != 0 || !r.Match("StardewValley.Buildings.Building"u8) ||
            r.Take(16) is not { Length: 16 } id || r.Int16() != 0 || r.Boolean()) return null;
        int x = r.Int32(), y = r.Int32(), width = r.Int32(), height = r.Int32();
        int occupants = r.Int32(), current = r.Int32(), days = r.Int32();
        if (x is < 0 or > 255 || y is < 0 or > 255 || current != 0 ||
            r.Int32() != 0 || !r.Boolean()) return null;
        string name = r.String(4);
        BuildingKind kind;
        switch (name)
        {
            case "Coop": kind = BuildingKind.Coop; break;
            case "Barn": kind = BuildingKind.LivestockBarn; break;
            case "Well": kind = BuildingKind.Well; break;
            default: return null;
        }
        bool well = kind == BuildingKind.Well;
        var plan = BuildingPlan.For(kind);
        int doorY = well ? -1 : height - 1;
        if (width != plan.Width || height != plan.Height || days != Ranch.Next(kind, 0)?.Nights ||
            occupants != (well ? LobbyProtocol.WellOccupantsField : 4) ||
            r.Int32() != (well ? -1 : 1) || r.Int32() != doorY ||
            r.Int32() != (well ? -1 : name == "Coop" ? 2 : 3) || r.Int32() != doorY ||
            r.Boolean() || !r.Boolean() || r.Boolean() || r.Int64() != player ||
            r.Int32() != 1000 || !LobbyProtocol.DefaultDecor(ref r) || r.Single() != 0 || r.Int32() != 0 ||
            !r.Boolean() || !r.Match("Farm"u8) || r.Boolean() || r.Boolean() || r.Int32() != 0) return null;

        // NetDictionary may include the initial animation and parent update
        // immediately after the structural add. It must name this exact entry.
        if (r.Count(1) == 1)
        {
            if (!r.Take(16).SequenceEqual(key) || r.Version() != creation) return null;
            var outer = r.Block();
            if (outer.Boolean()) return null;
            var inner = outer.Block();
            var mask = inner.Fields(NetSchema.Building);
            if (!outer.End || !mask.Only(18, 23) || !mask.Has(18) || !mask.Has(23) ||
                inner.Int32() != 1000 || !inner.Boolean() || !inner.Match("Farm"u8) || !inner.End) return null;
        }
        var proposal = new ConstructionSite(clock, new(key), creation, new(id), kind, new(x, y));
        return r.End && proposal.Key != Guid.Empty && proposal.ObjectId != Guid.Empty ? proposal : null;
    }
}

internal static partial class LobbyProtocol
{
    private static readonly byte[] BlankDecor = BuildingDefaults();
    private static byte[] BuildingDefaults()
    {
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        WriteBuildingDecor(writer);
        return memory.ToArray();
    }
    internal static bool DefaultDecor(ref NetReader r) => r.Take(BlankDecor.Length).SequenceEqual(BlankDecor);

    internal static bool ReadPersonalDebit(ref NetReader r, long player, NetVersion wallet, out int amount)
    {
        amount = 0;
        if (!NetDictionary.Single(ref r, out var op) || op != NetEdit.Update ||
            r.Int64() != player || r.Version() != wallet) return false;
        var entry = r.Block();
        if (entry.Boolean()) return false;
        var value = entry.Block();
        amount = value.Int32();
        return entry.End && value.End;
    }

    internal static byte[] BuildLock(NetVersion clock, long owner) => Frame(13, w => w.Root(clock, body =>
    {
        body.Fields(NetSchema.Team, 9);
        body.Fields(2, 0);
        body.Write(owner);
    }), HostId);

    internal static byte[] UndoPlacement(ConstructionSite proposal, NetVersion clock) => Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(clock, body =>
        {
            body.Fields(NetSchema.Farm, 39);
            body.Edit(NetEdit.Remove, proposal.Creation, key => key.Write(proposal.Key.ToByteArray()));
        });
    }, HostId);
}

// An upgrade is an edit of an existing reference. Unlike new placements,
// the original menu does not acquire buildLock or send a creation event.
internal sealed record UpgradeProposal(RanchTarget Target, string Name, int Nights)
{
    public static UpgradeProposal? Read(ReadOnlySpan<byte> data, long player)
    {
        if (!RanchTarget.Read(data, player, out var target, out var house)) return null;
        var mask = house.Fields(NetSchema.Building);
        if (!mask.Only(10, 24) || !mask.Has(10) || !mask.Has(24)) return null;
        int days = house.Int32();
        if (!house.Boolean()) return null;
        string name = house.String(16);
        return house.End && days == 2 && name is "Big Coop" or "Big Barn" or "Deluxe Coop" or "Deluxe Barn"
            ? new(target, name, days) : null;
    }

    public RanchCost? Price(BuildingState house) =>
        house.Id == Target.Home && house.Project == null && house.Level > 0 &&
        Ranch.Next(house.Kind, house.Level) is { } cost && cost.Nights == Nights &&
        Name == LobbyProtocol.HouseName(house.Kind, house.Level + 1) ? cost : null;
}
