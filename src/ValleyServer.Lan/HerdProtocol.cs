using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    private static void WriteHerd(BinaryWriter w, AnimalState[] herd)
    {
        w.Write(herd.Length);
        foreach (var animal in herd)
        {
            w.Write(Ranch.NetworkId(animal.Id));
            w.Write((byte)0); // dictionary creation
            WriteAnimal(w, animal);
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

    private static void WriteAnimal(BinaryWriter w, AnimalState a)
    {
        var species = Ranch.Kinds[a.Kind];
        var position = Ranch.StallPosition(species.House, a.Stall!.Value);
        Reference(w, "StardewValley.FarmAnimal");
        WriteAnimalSprite(w, a);
        w.Write((float)position.X * 64); w.Write((float)position.Y * 64); w.Write(false);
        w.Write(2); w.Write(2); w.Write(0f);
        Text(w, a.Name ?? species.Name + " " + (a.Stall.Value + 1));
        w.Write(1f); Zeros(w, 4);
        w.Write(-1); w.Write(0); w.Write(false);
        Zeros(w, 9); w.Write(true); Zeros(w, 8);
        WriteCare(w, a);
        w.Write(false); w.Write(false); // auto-pet and reproduction
        Text(w, species.Name); Text(w, species.House == BuildingKind.Coop ? "Coop" : "Barn");
        w.Write(Ranch.NetworkId(a.Id)); w.Write(a.OwnerId!.Value); w.Write(-1L);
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
                        room.Edit(edit, created, k => k.Write(key), member =>
                        {
                            ArgumentNullException.ThrowIfNull(a);
                            if (edit == NetEdit.Add) { WriteAnimal(member, a); return; }
                            member.Write(false);
                            member.Block(animal =>
                            {
                                animal.Fields(NetSchema.FarmAnimal, 0, 21, 22, 23, 24, 25, 26, 27, 28, 29, 44);
                                animal.Write(false);
                                animal.Block(sprite => WriteAnimalSprite(sprite, a, delta: true));
                                WriteCare(animal, a);
                                animal.Write((int)Math.Min(int.MaxValue, a.Age));
                            });
                        });
                        if (edit != NetEdit.Update) WriteResidents(room, herd, home.Capacity, true);
                    });
                });
            });
        });
    }, HostId);
}
