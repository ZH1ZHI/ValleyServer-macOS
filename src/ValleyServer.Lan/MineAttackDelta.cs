using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// A farmhand predicts a one-point hit or removes the target locally. Contact
// damage is local too. Only an impact hint is returned. The engine checks the
// actual actor, position, equipped tool, cooldown, target and remaining HP.
internal sealed record MineAttackDelta(NetVersion Clock, bool Attack, bool Contact, bool Removed, Position? Cue)
{
    internal static MineAttackDelta? Read(ReadOnlySpan<byte> data, long player, string location, Guid target)
    {
        if (MineSite.At(location)?.Enemy is not { } enemy ||
            target == default || data.Length > 32768) return null;
        var r = NetReader.Frame(data, 6, player, out _);
        if (r.Boolean() || r.String(32) != location) return null;
        var mask = r.Root(66, out var clock);
        if (clock.Client == 0 || !mask.Only(20, 21, 22, 23)) return null;
        bool attack = mask.Has(20), removed = false;
        if (attack)
        {
            if (!NetDictionary.Single(ref r, out var op) || op == NetEdit.Add ||
                r.Take(16) is not { Length: 16 } key || new Guid(key) != target ||
                r.Version() != default) return null;
            removed = op == NetEdit.Remove;
            if (removed)
            {
                if (r.Count(0) != 0) return null;
            }
            else
            {
                var entry = r.Block();
                if (entry.Boolean()) return null;
                var change = entry.Block();
                var fields = change.Fields(77);
                if (!entry.End || !fields.Has(56) || !fields.Only(56, 72) || change.Int32() != -1)
                    return null;
                if (fields.Has(72))
                {
                    if (change.Count(1) != 1) return null;
                    change.UInt32();
                    change.Single(); change.Single(); // local knockback
                }
                if (!change.End) return null;
            }
        }
        bool redNumber = false;
        if (mask.Has(21) && !Effects(ref r, clock, out redNumber, maxContact: enemy.Damage)) return null;
        Position? cue = null;
        if (mask.Has(22))
        {
            var audio = r.Fields(2);
            if (!audio.Only(0) || !audio.Has(0)) return null;
            int count = r.Count(32);
            for (int i = 0; i < count; ++i)
            {
                r.UInt32();
                var sound = r.Block();
                string name = sound.String(64);
                var position = new Position(sound.Single(), sound.Single());
                sound.Int32(); sound.Int32();
                if (!sound.End) return null;
                if (name == "ow") cue = position;
            }
        }
        if (mask.Has(23))
        {
            int count = r.Count(16); // expired temporary sprites
            for (int i = 0; i < count; ++i) { r.UInt32(); r.Int32(); }
        }
        // A single location update may include both a strike and a collision.
        bool contact = redNumber && cue != null;
        if (!r.End || !attack && !contact) return null;
        return new(clock, attack, contact, removed, cue);
    }

    // Damage digits and impact particles share the debris collection with
    // drops. Never treat a visual effect as a grant or accept a client item.
    internal static bool Effects(ref NetReader r, NetVersion clock, out bool redNumber, bool mining = false, int maxContact = 0)
    {
        redNumber = false;
        int edits = r.Count(64);
        for (int i = 0; i < edits; ++i)
        {
            bool remove = r.Boolean();
            r.Take(16);
            var version = r.Version();
            if (!r.Valid || version.Host > clock.Host || version.Client > clock.Client) return false;
            if (remove) continue;
            if (r.Version() != default || !r.Match("StardewValley.Debris"u8)) return false;
            int chunks = r.Int32();
            if (chunks < (mining ? 0 : 1) || chunks > 32) return false;
            for (int j = 0; j < chunks; ++j)
            {
                if (r.Version() != default || !r.Match("StardewValley.Chunk"u8)) return false;
                r.Single(); r.Single(); r.Boolean(); r.Single(); r.Single();
                r.Take(16); r.Single(); r.Single(); r.Boolean();
            }
            int number = r.Int32();
            r.Take(16); r.Single(); r.Boolean();
            int kind = r.Int16();
            if (kind is not (5 or 7) && !(mining && kind is 0 or 4)) return false;
            r.Boolean();
            if (r.Boolean()) r.String(128);
            uint color = r.UInt32();
            redNumber |= kind == 7 && number > 0 && number <= maxContact && color == 0xff0000ffU;
            r.UInt32();
            if (r.Boolean()) r.String(128);
            if (r.Version() != default || !r.Match(""u8)) return false;
            r.Boolean(); r.Int64(); r.Int64(); r.Boolean();
            // A rock swing may locally predict a resource by qualified ID.
            // Discard it. Only the server's vein definition chooses a reward.
            if (r.Boolean() && (!mining || kind != 4 || !r.String(96).StartsWith("(O)", StringComparison.Ordinal)))
                return false;
        }
        int updates = r.Count(64);
        for (int i = 0; i < updates; ++i)
        {
            r.Take(16);
            var version = r.Version();
            if (!r.Valid || version.Host > clock.Host || version.Client > clock.Client) return false;
            var entry = r.Block();
            if (entry.Boolean()) return false;
            var animation = entry.Block();
            if (!entry.End || !animation.Fields(19).Only(0, 4, 11, 16, 17)) return false;
            // The remaining length-bounded bytes describe local motion only.
        }
        return r.Valid;
    }
}
