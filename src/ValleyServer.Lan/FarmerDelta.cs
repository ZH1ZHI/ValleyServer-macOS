using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Unknown fields may have arbitrary widths. A decoded client value is an input hint,
// never a replacement for an authoritative farmer, inventory, skill or balance.
internal sealed record FarmerDelta(uint Tick, Position? Tile, int? Facing, uint Acknowledged = 0,
    int? Slot = null, bool CheckState = false, bool? InBed = null, InventoryDelta? Items = null, string? Scene = null,
    string? Emote = null, int? RefillSlot = null, ItemHint? Meal = null,
    bool PersonalBinChanged = false, ShippingDelta? Shipment = null, CraftDelta? Craft = null, ResidentDelta? Resident = null,
    bool SawScroll = false, bool LearnedScript = false, RodDelta? Rod = null, FishRecordDelta? FishRecord = null,
    bool InvalidItems = false, int? RefillCapacity = null, SmithDelta? Smith = null, string? OpenedLetter = null)
{
    public static FarmerDelta? Read(ReadOnlySpan<byte> packet, long playerId)
        => ReadFrame(LobbyProtocol.Unpack(packet), playerId);

    // Saving recreates the client's Farmer reference. Only acknowledge its
    // version, never deserialize or import the client-supplied save data.
    internal static NetVersion? ReadSaveVersion(ReadOnlySpan<byte> data, long playerId)
    {
        var r = NetReader.Frame(data, 0, playerId, out _);
        if (r.Int64() != playerId) return null;
        var clock = r.Version(root: true);
        if (!r.Boolean()) return null;
        var payload = r.Block();
        if (!r.End || clock.Host == 0 || payload.Version() != clock) return null;
        var xml = payload.Block();
        if (!xml.Valid || xml.Left == 0 || !payload.Valid || payload.Left == 0) return null;
        return clock;
    }

    // Vanilla can refresh the empty BuffManager string list alongside a
    // forage prediction. Consume just this representation without applying
    // client-authored buffs or ignoring other fields in the same Farmer root.
    private static bool ReadEmptyBuffList(ref NetReader r, NetVersion clock)
    {
        var fields = r.Fields(2);
        if (!fields.Has(0) || !fields.Only(0) || r.Int32() != 0 || !r.Boolean()) return false;
        var list = r.Block();
        return clock.Host != 0 && list.Version(root: true) == clock &&
            list.Match("Netcode.NetArray`2"u8) && list.Match("System.String"u8) &&
            list.Match("Netcode.NetString"u8) && list.Int32() == 10 &&
            list.Take(10).IndexOfAnyExcept((byte)0) < 0 && list.End;
    }

    // A local pickup can cross a skill threshold. The client's pending
    // level-up list shares a frame with the predicted item and XP. Consume
    // only edits to the ten-point array installed by the lobby. All awards
    // come from an accepted action on the host.
    private static bool ReadLevelHints(ref NetReader r)
    {
        const int capacity = 10;
        int count = r.Int32();
        if (count is < 0 or > capacity || r.Boolean()) return false;
        var points = r.Block();
        var changed = points.Fields(capacity);
        for (int i = 0; i < capacity; i++)
        {
            if (!changed.Has(i)) continue;
            int skill = points.Int32(), level = points.Int32();
            if (i >= count ? skill != 0 || level != 0 : skill is < 0 or > 5 || level is < 1 or > 10)
                return false;
        }
        return points.End;
    }

    internal static FarmerDelta? ReadFrame(ReadOnlySpan<byte> data, long playerId, uint sent = 0)
    {
        var r = NetReader.Frame(data, 0, playerId, out _);
        if (r.Int64() != playerId) return null;
        var fields = r.Root(NetSchema.Farmer, out var clock);
        if (clock.Client > sent || !fields.Only(1, 2, 3, 4, 7, 25, 39, 40, 42, 43, 44, 45, 46, 47, 48, 49,
                50, 51, 52, 58, 59, 60, 61, 62, 63, 74, 76, 78, 81, 84, 85, 88, 89, 94, 95, 96, 97, 98, 99, 100, 101, 102, 104, 105, 106, 107, 109, 114,
                124, 131, 132, 134, 137, 143, 150, 151, 152, 153, 154, 155)) return null;
        Position? tile = null;
        if (fields.Has(1))
        {
            var position = r.Fields(NetSchema.Position);
            if (!position.Only(0, 1, 2)) return null;
            if (position.Has(0)) tile = new Position(r.Single() / 64d, r.Single() / 64d);
            if (position.Has(1))
            {
                int events = r.Count(32);
                for (int i = 0; i < events; i++) { r.UInt32(); r.Boolean(); }
            }
            if (position.Has(2)) r.Boolean();
        }
        int? facing = fields.Has(2) ? r.Int32() : null;
        // Local movement speeds, open menus and tool animations may be batched
        // with real input. They never grant speed, power, stamina or a tool use.
        if (fields.Has(3)) r.Int32();
        if (fields.Has(4)) r.Single();
        string? scene = null;
        if (fields.Has(7))
        {
            var reference = r.Fields(NetSchema.LocationRef);
            if (!reference.Has(0) || !r.Boolean()) return null;
            scene = r.String(64);
            if (!ClientMap.Supported.ContainsKey(scene) && !Ranch.IsRoom(scene) ||
                reference.Has(1) && r.Boolean() != (scene == "Cabin" || Ranch.IsRoom(scene))) return null;
        }
        if (fields.Has(25)) r.Boolean();
        var items = new InventoryDelta();
        bool unsupported = fields.Has(39) && !items.ReadItems(ref r, clock);
        int? slot = fields.Has(40) ? r.Int32() : null;
        if (fields.Has(42))
        {
            if (!InventoryDelta.ReadRef(ref r, clock, out var cursor)) unsupported = true;
            items.CursorChanged = true;
            items.Cursor = cursor;
        }
        for (int i = 43; i <= 45; i++)
            if (fields.Has(i) && r.Int32() is < 0 or > 8) return null;
        for (int i = 46; i <= 49; i++)
        {
            if (!fields.Has(i)) continue;
            if (!InventoryDelta.ReadRef(ref r, clock, out var worn)) unsupported = true;
            items.Worn.Add((EquipmentSlot)(i - 46), worn);
        }
        bool check = unsupported || items.RefillSlot.HasValue;
        if (items.RefillSlot != null && !items.Empty) unsupported = true;
        if (fields.Has(50)) r.Boolean();
        if (fields.Has(51)) r.Boolean();
        bool? bed = fields.Has(52) ? r.Boolean() : null;
        // Local mail and trigger bookkeeping can accompany the wake-up step.
        // Consume the bounded set edits without importing client-authored progress.
        bool scroll = false, learned = false;
        string? opened = null;
        foreach (int index in (ReadOnlySpan<int>)[58, 59, 60, 61, 62, 63])
        {
            if (!fields.Has(index)) continue;
            if (index == 60)
            {
                // One mailbox activation removes the sole string from slot 0
                // and adds the same key to mailReceived in this farmer frame.
                if (opened == null || !fields.Only(1, 2, 3, 4, 7, 25, 40, 58, 60) ||
                    r.Int32() != 0 || r.Boolean()) return null;
                var slots = r.Block();
                var changed = slots.Fields(10);
                if (!changed.Has(0) || !changed.Only(0) || slots.Boolean() || !slots.End) return null;
                check = true;
                continue;
            }
            int count = r.Count(32);
            for (int i = 0; i < count; i++)
            {
                bool removal = r.Boolean();
                if (!r.Boolean()) return null;
                string key = r.String(256);
                if (removal) continue;
                if (index == 58 && fields.Has(60) && count == 1 &&
                    key.StartsWith(LobbyProtocol.MailPrefix, StringComparison.Ordinal)) opened = key;
                if (index == 58 && key == "seenJunimoNote") scroll = true;
                if (index == 58 && key == "canReadJunimoText" || index == 62 && key == "112") learned = true;
            }
        }
        if (fields.Has(74)) r.Int64();
        ResidentDelta? resident = null;
        if (fields.Has(76))
        {
            if (unsupported || items.RefillSlot != null || fields.Has(78) || fields.Has(88) || fields.Has(114) ||
                (resident = ResidentDelta.Read(ref r, clock)) == null) return null;
            check = true;
        }
        ItemHint? meal = null;
        if (fields.Has(78))
        {
            if (r.Count(1) != 1 || r.UInt32() != 0 || !LobbyProtocol.ReadInlineObject(ref r, out meal)) return null;
            check = true;
            if (items.RefillSlot != null) unsupported = true;
        }
        string? emote = null;
        if (fields.Has(81))
        {
            if (r.Count(1) != 1 || r.UInt32() != 0 || !r.Boolean()) return null;
            string cue = r.String(24);
            if (LobbyProtocol.KnownEmote(cue)) emote = cue;
        }
        if (fields.Has(84))
        {
            if (!ReadLevelHints(ref r)) return null;
            check = true;
        }
        if (fields.Has(85))
        {
            var xp = r.Fields(6);
            for (int i = 0; i < 6; i++) if (xp.Has(i)) r.Int32();
            check = true;
        }
        CraftDelta? craft = null;
        if (fields.Has(88))
        {
            craft = CraftDelta.Read(ref r, clock);
            check = true;
            if (craft == null || items.RefillSlot != null || meal != null || fields.Has(114)) unsupported = true;
        }
        string? fishTimer = null;
        if (fields.Has(89))
        {
            // A map visit or a first catch can add a local dialogue timer.
            // It has no bearing on any authoritative story or quest state.
            if (!NetDictionary.Single(ref r, out var operation) || operation != NetEdit.Add) return null;
            string key = r.String(32);
            if (key.StartsWith("fishCaught_", StringComparison.Ordinal)) fishTimer = key;
            else if (scene == null || key != "firstVisit_" + scene) return null;
            var created = r.Version();
            if (created.Host > clock.Host || created.Client > clock.Client || created == default ||
                r.Int32() != 4 || r.Count(0) != 0) return null;
        }
        for (int i = 94; i <= 102; i++)
        {
            if (!fields.Has(i)) continue;
            if (i == 101) r.Single(); else r.Int32();
            check = true;
        }
        SmithDelta? smith = null;
        if (fields.Has(104) || fields.Has(105))
        {
            ItemHint? tool = null;
            if (fields.Has(104) && !InventoryDelta.ReadRef(ref r, clock, out tool)) unsupported = true;
            smith = new(fields.Has(104), tool, fields.Has(105) ? r.Int32() : null);
        }
        if (fields.Has(106)) { r.Boolean(); check = true; }
        // A local depth prediction can share a frame with the first step.
        // Only a committed visit advances progress; reassert the owner's value.
        if (fields.Has(107)) { r.Int32(); check = true; }
        if (fields.Has(109)) r.Boolean();
        bool personalBin = fields.Has(114);
        ShippingDelta? shipment = null;
        if (personalBin)
        {
            shipment = ShippingDelta.ReadBin(ref r, clock);
            check = true;
            if (items.RefillSlot.HasValue || meal != null) unsupported = true;
        }
        FishRecordDelta? fishRecord = null;
        if (fields.Has(124))
        {
            fishRecord = FishRecordDelta.Read(ref r, clock);
            if (fishRecord == null) return null;
            check = true;
        }
        if (fishTimer != null && (fishRecord is not { Edit: NetEdit.Add } ||
            fishTimer != FormattableString.Invariant($"fishCaught_{fishRecord.Number}"))) return null;
        // Local sleep metadata, pause preferences and rendering hints.
        if (fields.Has(131) && r.Boolean()) r.String(64);
        if (fields.Has(132)) { r.Int32(); r.Int32(); }
        if (fields.Has(134)) r.Int32();
        if (fields.Has(137)) r.Boolean();
        if (fields.Has(143) && !ReadEmptyBuffList(ref r, clock)) return null;
        if (fields.Has(150) && r.Boolean()) r.String(128);
        if (fields.Has(151)) r.Take(16);
        for (int i = 152; i <= 154; i++) if (fields.Has(i)) r.Int32();
        if (fields.Has(155)) r.Boolean();
        return r.End && facing is not (< 0 or > 3) && slot is not (< -1 or >= 36) &&
            (tile != null || facing != null || slot != null || check || bed != null || fields.Has(39) || !items.Empty || emote != null || scroll || learned || smith != null)
            ? new(clock.Host, tile, facing, clock.Client, unsupported ? null : slot, check, bed,
                unsupported || items.Empty ? null : items, scene, emote,
                unsupported ? null : items.RefillSlot, unsupported ? null : meal, personalBin, unsupported ? null : shipment,
                unsupported ? null : craft, resident, scroll, learned, unsupported ? null : items.Rod,
                fishRecord, unsupported, unsupported ? null : items.RefillCapacity, smith, opened) : null;
    }
}
