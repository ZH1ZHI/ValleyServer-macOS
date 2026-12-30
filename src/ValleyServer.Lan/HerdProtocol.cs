using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    private static void WriteHerd(BinaryWriter w, AnimalState[] herd, IReadOnlyDictionary<Guid, Position> outside)
    {
        w.Write(herd.Length);
        foreach (var animal in herd)
        {
            w.Write(Ranch.NetworkId(animal.Id));
            w.Write((byte)0); // dictionary creation
            WriteAnimal(w, animal, outside.TryGetValue(animal.Id, out var point) ? point : null);
        }
    }

    private static void WriteResidents(BinaryWriter w, AnimalState[] herd, int capacity, bool delta)
    {
        // A new house always reserves enough list slots for its tier. There
        // is no client-side resize race when two farmhands buy animals.
        int size = Math.Max(10, capacity);
        w.Write(herd.Length);
        if (delta)
        {
            w.Write(false);
            w.Block(values =>
            {
                values.Fields(size, Enumerable.Range(0, size).ToArray());
                Items(values);
            });
        }
        else
        {
            Reference(w, "Netcode.NetArray`2");
            w.Write("System.Int64"); w.Write("Netcode.NetLong");
            w.Write(size);
            Items(w);
        }

        void Items(BinaryWriter values)
        {
            foreach (var animal in herd) values.Write(Ranch.NetworkId(animal.Id));
            Zeros(values, (size - herd.Length) * sizeof(long));
        }
    }

    private static void WriteAnimal(BinaryWriter w, AnimalState a, Position? tile = null)
    {
        var species = Ranch.Kinds[a.Kind];
        var position = tile ?? Ranch.StallPosition(species.House, a.Stall!.Value);
        Reference(w, "StardewValley.FarmAnimal");
        WriteAnimalSprite(w, a);
        w.Write((float)position.X * 64); w.Write((float)position.Y * 64); w.Write(false);
        w.Write(2); w.Write(2); w.Write(0f);
        Text(w, a.Name ?? species.Name + " " + (a.Stall!.Value + 1));
        w.Write(1f); Zeros(w, 4);
        w.Write(-1); w.Write(0); w.Write(false);
        Zeros(w, 9); w.Write(true); Zeros(w, 8);
        WriteCare(w, a);
        w.Write(false); w.Write(a.AllowReproduction); // auto-pet and reproduction
        Text(w, species.Name); Text(w, species.House == BuildingKind.Coop ? "Coop" : "Barn");
        w.Write(Ranch.NetworkId(a.Id)); w.Write(a.OwnerId!.Value);
        w.Write(a.ParentId is Guid parent ? Ranch.NetworkId(parent) : -1L);
        Zeros(w, 16); // home reference, mood, eating and events
        w.Write((int)Math.Min(int.MaxValue, a.Age)); w.Write(false); w.Write(false);
    }

    private static void WriteAnimalSprite(BinaryWriter w, AnimalState a, bool delta = false)
    {
        var species = Ranch.Kinds[a.Kind];
        int size = species.House == BuildingKind.Coop ? 16 : 32;
        string name = !a.Adult ? "Baby" + (a.Kind == AnimalKind.Duck ? "White Chicken" : species.Name)
            : a.Kind == AnimalKind.Sheep && a.Produce == null ? "ShearedSheep" : species.Name;
        if (delta) w.Fields(3, 0, 1, 2);
        else Reference(w, "StardewValley.AnimatedSprite");
        Text(w, @"Animals\" + name);
        w.Write(size); w.Write(size);
    }

    private static void WriteCare(BinaryWriter w, AnimalState a)
    {
        if (a.Produce is { } p) Text(w, p.Item.DefinitionId[3..]);
        else w.Write(false);
        w.Write(a.Friendship * 10);
        w.Write((int)Math.Min(int.MaxValue, a.Age));
        w.Write(3);
        w.Write(a.Produce?.Item.Quality switch { ItemQuality.Iridium => 4, ItemQuality.Gold => 2,
            ItemQuality.Silver => 1, _ => 0 });
        w.Write((int)Math.Min(int.MaxValue, a.DayId - (a.LastProducedDayId ?? a.BornDayId)));
        w.Write(a.Mood * 255 / 100); w.Write(a.Fed ? 255 : 0); w.Write(a.Petted);
    }

    internal static byte[] HerdEdit(BuildingState home, NetVersion building, AnimalState[] herd,
        AnimalState a, NetEdit edit, NetVersion clock, NetVersion created) =>
        HerdChange(home, building, herd, Ranch.NetworkId(a.Id), a, edit, clock, created);

    internal static byte[] UndoAnimal(BuildingState home, AnimalState[] residents, AnimalPurchase proposal, NetVersion clock) =>
        HerdChange(home, proposal.Target.Creation, residents, proposal.TemporaryId, null, NetEdit.Remove, clock, proposal.Creation);

    private static byte[] HerdChange(BuildingState home, NetVersion building, AnimalState[] herd, long key,
        AnimalState? a, NetEdit edit, NetVersion clock, NetVersion created) => Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(clock, farm =>
        {
            farm.Fields(NetSchema.Farm, 39);
            farm.Edit(NetEdit.Update, building, k => k.Write(home.Id.ToByteArray()), entry =>
            {
                entry.Write(false);
                entry.Block(house =>
                {
                    house.Fields(NetSchema.Building, 1);
                    house.Write(false);
                    house.Block(room =>
                    {
                        if (edit == NetEdit.Update) room.Fields(NetSchema.AnimalHouse, 40);
                        else room.Fields(NetSchema.AnimalHouse, 40, 45);
                        WriteMember(room, key, a, edit, created);
                        if (edit != NetEdit.Update) WriteResidents(room, herd, home.Capacity, true);
                    });
                });
            });
        });
    }, HostId);

    internal static byte[] PastureEdit(AnimalState animal, Position tile, NetEdit edit, NetVersion clock,
        NetVersion created, bool care = true) => Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(clock, farm =>
        {
            farm.Fields(NetSchema.Farm, 40);
            WriteMember(farm, Ranch.NetworkId(animal.Id), animal, edit, created, tile, care);
        });
    }, HostId);

    private static void WriteMember(BinaryWriter target, long key, AnimalState? a, NetEdit edit,
        NetVersion created, Position? tile = null, bool care = true)
    {
        target.Edit(edit, created, k => k.Write(key), member =>
        {
            ArgumentNullException.ThrowIfNull(a);
            if (edit == NetEdit.Add) { WriteAnimal(member, a, tile); return; }
            member.Write(false);
            member.Block(animal =>
            {
                bool named = (a.ParentId.HasValue || a.HatchedFrom.HasValue) && a.Name != null;
                int[] nameField = named ? [5] : [];
                animal.Fields(NetSchema.FarmAnimal, !care ? [1] :
                    tile.HasValue ? [0, 1, ..nameField, 21, 22, 23, 24, 25, 26, 27, 28, 29, 31, 44] :
                    [0, ..nameField, 21, 22, 23, 24, 25, 26, 27, 28, 29, 31, 44]);
                if (care)
                {
                    animal.Write(false);
                    animal.Block(sprite => WriteAnimalSprite(sprite, a, delta: true));
                }
                if (tile is Position point)
                {
                    animal.Fields(3, 0);
                    animal.Write((float)point.X * 64);
                    animal.Write((float)point.Y * 64);
                }
                if (!care) return;
                if (named) Text(animal, a.Name!);
                WriteCare(animal, a);
                animal.Write(a.AllowReproduction);
                animal.Write((int)Math.Min(int.MaxValue, a.Age));
            });
        });
    }

    private static void WriteGrass(BinaryWriter w, ResourceNode patch)
    {
        Reference(w, "StardewValley.TerrainFeatures.Grass");
        w.Write(0); w.Write((byte)1); w.Write(4 - patch.GrassCuts); w.Write(0);
    }

    internal static byte[] GrassEdit(ResourceNode patch, NetEdit edit, NetVersion clock, NetVersion created) =>
        FarmTerrain(clock.Host, clock.Client, patch.Position, edit, created, writer =>
        {
            if (edit == NetEdit.Add) { WriteGrass(writer, patch); return; }
            writer.Write(false);
            writer.Block(fields => { fields.Fields(4, 2); fields.Write(4 - patch.GrassCuts); });
        });
}
