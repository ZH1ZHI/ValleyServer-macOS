using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    public static byte[] IntroducePeer(FarmhandPreview profile, OnlinePlayer actor, PublicLoadout? look = null) => Frame(PlayerIntroduction, w =>
    {
        // The client consumes the user name before passing the connection packet to NetFarmerRoot.
        w.Write(profile.Name);
        RootHeader(w);
        WritePreview(w, profile with { Facing = actor.Facing, Resume = null }, actor: actor, look: look);
    }, actor.PlayerId);

    internal static byte[] PeerItems(long playerId, uint tick, PublicLoadout previous, PublicLoadout current)
    {
        var version = new NetVersion(tick, 0);
        var changes = new NetChanges(NetSchema.Farmer);
        WriteLoadout(changes, previous, current, version);
        return Frame(0, w =>
        {
            w.Write(playerId);
            w.Root(version, changes.Write);
        }, playerId);
    }

    private static void WriteLoadout(NetChanges changes, PublicLoadout? previous, PublicLoadout current, NetVersion version)
    {
        if (previous == null || previous.Hand != current.Hand)
            changes.Add(41, w => ReplaceItem(w, current.Hand, version));
        foreach (EquipmentSlot slot in Enum.GetValues<EquipmentSlot>())
            if (previous == null || previous.Worn(slot) != current.Worn(slot))
                changes.Add(46 + (int)slot, w => ReplaceItem(w, current.Worn(slot), version));
    }

    public static byte[] PeerMovement(OnlinePlayer actor, uint tick, bool location = false,
        PublicLoadout? previous = null, PublicLoadout? current = null) =>
        Movement(actor, new(tick, 0), actor.PlayerId, location, previous, current);

    internal static byte[] PositionCorrection(OnlinePlayer actor, NetVersion clock, bool location = false) =>
        Movement(actor, clock, HostId, location);

    private static byte[] Movement(OnlinePlayer actor, NetVersion clock, long sender, bool location,
        PublicLoadout? previous = null, PublicLoadout? current = null) => Frame(0, w =>
    {
        w.Write(actor.PlayerId);
        var changes = new NetChanges(NetSchema.Farmer);
        AddPosition(changes, actor);
        if (location) changes.Add(7, fields =>
        {
            fields.Fields(NetSchema.LocationRef, 0, 1);
            Text(fields, actor.LocationId);
            fields.Write(actor.LocationId == "Cabin");
        });
        if (current != null) WriteLoadout(changes, previous, current, clock);
        w.Root(clock, changes.Write);
    }, sender);

    internal static void AddPosition(NetChanges changes, OnlinePlayer actor)
    {
        changes.Add(1, fields =>
        {
            fields.Fields(NetSchema.Position, 0, 2);
            WritePosition(fields, actor);
        });
        changes.Add(2, fields => fields.Write(actor.Facing));
    }

    private static void WritePosition(BinaryWriter w, OnlinePlayer? actor)
    {
        w.Write((float)((actor?.Position.X ?? 0) * 64));
        w.Write((float)((actor?.Position.Y ?? 0) * 64));
        w.Write(false);
    }

    private const byte Leave = 19;
    public static byte[] PeerLeft(long id) => Frame(Leave, _ => { }, id);

    // A return to title is an empty, uncompressed frame from the actor itself.
    public static bool IsDeparture(ReadOnlySpan<byte> packet, long actorId) =>
        packet is [Leave, ..] && NetReader.Frame(packet, Leave, actorId, out _).End;
}

// A peer only sees a single copy of the held item and worn equipment, without
// the original bag index, quantity, remaining charges, durability or instance ID.
internal sealed record PublicLoadout(ItemStack? Hand, ItemStack? Hat, ItemStack? Boots, ItemStack? Left, ItemStack? Right)
{
    public static PublicLoadout Empty { get; } = new(null, null, null, null, null);

    public ItemStack? Worn(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.Hat => Hat,
        EquipmentSlot.Boots => Boots,
        EquipmentSlot.LeftRing => Left,
        EquipmentSlot.RightRing => Right,
        _ => null
    };

    public static PublicLoadout From(PrivatePlayerState state)
    {
        static ItemStack? Display(ItemStack? stack) => stack == null || !LobbyProtocol.Mapped(stack) ? null :
            new(stack.DefinitionId, 1, stack.Quality, stack.Instance == null ? null : new(Guid.Empty, stack.Instance.UpgradeLevel));
        ItemStack? Worn(EquipmentSlot slot) => Display(state.Equipment.GetValueOrDefault(slot));
        var bag = state.Backpack;
        return new(bag.ActiveSlot is int i ? Display(bag.Slots[i]) : null, Worn(EquipmentSlot.Hat),
            Worn(EquipmentSlot.Boots), Worn(EquipmentSlot.LeftRing), Worn(EquipmentSlot.RightRing));
    }
}
