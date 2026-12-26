using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    private const string ChestType = "StardewValley.Objects.Chest";

    private static void WriteBuilding(BinaryWriter w, EntryMapSnapshot snapshot, LocationDefinition? home, Position tile,
        bool greenhouse = false)
    {
        bool cabin = home != null;
        var id = (greenhouse ? FarmScene.BuildingId(snapshot.WorldId, "greenhouse") :
            FarmScene.BuildingId(snapshot.WorldId, cabin)).ToByteArray();
        w.Write(id);
        w.Write((byte)0);
        Reference(w, greenhouse ? "StardewValley.Buildings.GreenhouseBuilding" :
            cabin ? "StardewValley.Buildings.Building" : "StardewValley.Buildings.ShippingBin");
        w.Write(id);
        if (home != null) WriteScene(w, home, snapshot);
        else w.Write((short)0);
        if (greenhouse) Text(w, "Greenhouse"); else w.Write(false);
        w.Write((int)tile.X); w.Write((int)tile.Y);
        w.Write(greenhouse ? FarmScene.GlassWidth : cabin ? FarmScene.CabinWidth : 2);
        w.Write(greenhouse ? FarmScene.GlassHeight : cabin ? FarmScene.CabinHeight : 1);
        w.Write(20); w.Write(0); // capacity, occupants
        w.Write(0); w.Write(0); // construction and upgrade
        Text(w, greenhouse ? "Greenhouse" : cabin ? "Cabin" : "Shipping Bin");
        w.Write(greenhouse ? 3 : cabin ? FarmScene.DoorX : -1);
        w.Write(greenhouse ? 5 : cabin ? FarmScene.DoorY : -1);
        w.Write(-1); w.Write(-1); // animal door
        w.Write(false); w.Write(true); w.Write(false);
        w.Write(0L); w.Write(0); // owner, construction timer
        WriteBuildingDecor(w);
        Zeros(w, 8 + 3 + 4); // animal door, hay, parent, upgrade, skin and mod data
    }

    private static void WriteBuildingDecor(BinaryWriter w)
    {
        Reference(w, "StardewValley.BuildingPaintColor");
        w.Write(false); w.Write(true); w.Write(true); w.Write(true);
        Zeros(w, 9 * 4);
        ObjectList(w, ChestType);
    }

    // Only the visible container is replicated. Inventory contents require separate access.
    internal static void WriteChest(BinaryWriter w, MapChest? chest)
    {
        var position = chest?.Position ?? default;
        Reference(w, ChestType);
        w.Write(0); w.Write(-9); Text(w, "Chest");
        w.Write(130); w.Write(false); Text(w, "130");
        w.Write(1); w.Write(0); w.Write(false); w.Write(0); // stack, quality, recipe and mod data
        w.Write((float)position.X); w.Write((float)position.Y);
        w.Write(0L); Text(w, "Crafting");
        w.Write(true); w.Write(true); Zeros(w, 3); w.Write(true);
        w.Write(0); w.Write(0); w.Write(-300); w.Write(0);
        w.Write(true); w.Write(true); w.Write(true);
        Zeros(w, 4 + 2 + 2 + 1 + 4); // display, held objects and processing state
        w.Write((int)position.X * 64); w.Write((int)position.Y * 64);
        w.Write(chest == null ? 0 : 64); w.Write(chest == null ? 0 : 64);
        Zeros(w, 8); // preserve, display, light, order and sign fields
        w.Write(131); w.Write(-1);
        Inventory(w);
        int rgb = chest?.ColorRgb ?? 0;
        w.Write(0xffffffffu);
        w.Write((byte)(rgb >> 16)); w.Write((byte)(rgb >> 8)); w.Write((byte)rgb); w.Write((byte)255);
        w.Write(true); Zeros(w, 7); // player chest, fridge and gift flags
        w.Write(chest?.LockedBy ?? -1L); w.Write(5); w.Write(-1); // mutex and sprite
        Zeros(w, 8); // drop, open event, synchronization and special type
        w.Write(-1000f); w.Write(-1000f);
        w.Write(0); w.Write(false); // no wallet inventory or global inventory
    }
}
