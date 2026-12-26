using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    internal static byte[] HouseEdit(BuildingState house, EntryMapSnapshot maps, NetEdit edit,
        NetVersion clock, NetVersion creation) => Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(clock, root =>
        {
            root.Fields(NetSchema.Farm, 39);
            root.Edit(edit, creation, key => key.Write(house.Id.ToByteArray()), value => WriteRanch(value, maps, house));
        });
    }, HostId);

    internal static byte[] DoorEdit(BuildingState house, NetVersion clock, NetVersion creation) => Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(clock, root =>
        {
            root.Fields(NetSchema.Farm, 39);
            root.Edit(NetEdit.Update, creation, k => k.Write(house.Id.ToByteArray()), entry =>
            {
                entry.Write(false);
                entry.Block(fields =>
                {
                    fields.Fields(NetSchema.Building, 16, 21);
                    fields.Write(house.AnimalDoorOpen);
                    fields.Write(house.AnimalDoorOpen ? 1f : 0f);
                });
            });
        });
    }, HostId);

    // Keep the live interior and its residents attached throughout an upgrade.
    internal static byte[] UpgradeEdit(BuildingState house, NetVersion clock, NetVersion creation) => Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(clock, root =>
        {
            root.Fields(NetSchema.Farm, 39);
            root.Edit(NetEdit.Update, creation, key => key.Write(house.Id.ToByteArray()), entry =>
            {
                entry.Write(false);
                entry.Block(fields =>
                {
                    fields.Fields(NetSchema.Building, 10, 24);
                    fields.Write(house.Project?.DaysLeft ?? 0);
                    if (house.Project != null) Text(fields, HouseName(house.Kind, house.Level + 1));
                    else fields.Write(false);
                });
            });
        });
    }, HostId);

    internal static string HouseName(BuildingKind kind, int level) =>
        (level switch { 2 => "Big ", 3 => "Deluxe ", _ => "" }) + (kind == BuildingKind.Coop ? "Coop" : "Barn");

    private static void WriteRanch(BinaryWriter w, EntryMapSnapshot snapshot, BuildingState house)
    {
        bool coop = house.Kind == BuildingKind.Coop;
        Reference(w, "StardewValley.Buildings.Building");
        w.Write(house.Id.ToByteArray());
        if (house.RoomId is { } room)
        {
            var (width, height) = Ranch.RoomSize(house.Kind, house.Level);
            WriteScene(w, new(room, width, height, false, house.Id) { BuildingId = house.Id }, snapshot, ranch: house);
        }
        else w.Write((short)0);
        w.Write(false); // no separate interior
        w.Write((int)house.Origin.X); w.Write((int)house.Origin.Y);
        w.Write(house.Plan.Width); w.Write(house.Plan.Height);
        w.Write(house.Capacity); w.Write(0);
        w.Write(house.Level == 0 ? house.Project!.DaysLeft : 0);
        w.Write(house.Level > 0 ? house.Project?.DaysLeft ?? 0 : 0);
        Text(w, HouseName(house.Kind, house.Level));
        w.Write(1); w.Write(house.Plan.Height - 1);
        w.Write(coop ? 2 : house.Level > 1 ? 4 : 3); w.Write(house.Plan.Height - 1);
        w.Write(false); w.Write(true); w.Write(house.AnimalDoorOpen); // magical, fade, animal door
        w.Write(0L); w.Write(0);
        WriteBuildingDecor(w);
        w.Write(house.AnimalDoorOpen ? 1f : 0f); w.Write(0);
        Text(w, "Farm");
        if (house is { Level: > 0, Project: not null }) Text(w, HouseName(house.Kind, house.Level + 1));
        else w.Write(false);
        w.Write(false); w.Write(0); // skin and mod data
    }
}
