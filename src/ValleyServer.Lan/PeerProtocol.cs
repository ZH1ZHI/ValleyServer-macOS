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
        if (previous.Hand != current.Hand) changes.Add(41, w => ReplaceItem(w, current.Hand, version));
        foreach (EquipmentSlot slot in Enum.GetValues<EquipmentSlot>())
            if (previous.Worn(slot) != current.Worn(slot))
                changes.Add(46 + (int)slot, w => ReplaceItem(w, current.Worn(slot), version));
        return Frame(0, w =>
        {
            w.Write(playerId);
            w.Root(version, changes.Write);
        }, playerId);
    }

    public static byte[] PeerMovement(OnlinePlayer actor, uint tick, bool location = false) =>
        Movement(actor, new(tick, 0), actor.PlayerId, location);

    internal static byte[] PositionCorrection(OnlinePlayer actor, NetVersion clock) =>
        Movement(actor, clock, HostId, false);

    private static byte[] Movement(OnlinePlayer actor, NetVersion clock, long sender, bool location) => Frame(0, w =>
    {
        w.Write(actor.PlayerId);
        w.Root(clock, fields =>
        {
            fields.Fields(NetSchema.Farmer, location ? [1, 2, 7] : [1, 2]);
            fields.Fields(NetSchema.Position, 0, 2);
            WritePosition(fields, actor);
            fields.Write(actor.Facing);
            if (location)
            {
                fields.Fields(NetSchema.LocationRef, 0, 1);
                Text(fields, actor.LocationId);
                fields.Write(actor.LocationId == "Cabin");
            }
        });
    }, sender);

    private static void WritePosition(BinaryWriter w, OnlinePlayer? actor)
    {
        w.Write((float)((actor?.Position.X ?? 0) * 64));
        w.Write((float)((actor?.Position.Y ?? 0) * 64));
        w.Write(false);
    }

    public static byte[] PeerLeft(long id) => Frame(19, _ => { }, id);
}

// A peer only sees a single copy of the held item and worn equipment, without
// the original bag index, quantity, remaining charges, durability or instance ID.
internal sealed record PublicLoadout(ItemStack? Hand, ItemStack? Hat, ItemStack? Boots, ItemStack? Left, ItemStack? Right)
{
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
