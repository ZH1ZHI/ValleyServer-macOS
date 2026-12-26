using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;
using static RetailTests;

internal static class AnimalShopTests
{
    private static byte[] Proposal(Guid home, uint tick = 1, int count = 1, long player = 1, long temporary = 91,
        long? owner = null, long? roster = null, string name = "Pip", int age = 0,
        bool? repeatPosition = null, bool wrongHome = false, bool wrongTile = false)
    {
        var clock = new NetVersion(0, tick);
        void Text(BinaryWriter w, string value) { w.Write(true); w.Write(value); }
        void Location(BinaryWriter w) { Text(w, $"room-{home:N}"); w.Write(true); }
        void Animal(BinaryWriter w)
        {
            w.Write((byte)0); w.Write("StardewValley.FarmAnimal");
            w.Write((byte)0); w.Write("StardewValley.AnimatedSprite");
            Text(w, @"Animals\BabyWhite Chicken");
            w.Write(16); w.Write(16); w.Write(192f); w.Write(192f); w.Write(false);
            w.Write(2); w.Write(2); w.Write(0f); Text(w, name);
            w.Write(1f); Location(w); w.Write((short)0); w.Write(-1); w.Write(0); w.Write(false);
            w.Write(new byte[9]); w.Write(true); w.Write(new byte[8]);
            w.Write(false); w.Write(0); w.Write(age); w.Write(3); w.Write(0); w.Write(0);
            w.Write(255); w.Write(255); w.Write(false); w.Write(false); w.Write(true);
            Text(w, "White Chicken"); Text(w, "Coop");
            w.Write(temporary); w.Write(owner ?? player); w.Write(-1L);
            Location(w); w.Write(new byte[14]); w.Write(-1); w.Write((short)0);
        }
        return LobbyProtocol.Frame(6, w =>
        {
            w.Write(false); w.Write("Farm");
            w.Root(clock, root =>
            {
                root.Fields(NetSchema.Farm, 39);
                root.Edit(NetEdit.Update, default, k => k.Write(home.ToByteArray()), entry =>
                {
                    entry.Write(false);
                    entry.Block(building =>
                    {
                        building.Fields(NetSchema.Building, 1);
                        building.Write(false);
                        building.Block(room =>
                        {
                            room.Fields(NetSchema.AnimalHouse, 40, 45);
                            // The optional edit after insertion repeats the two home
                            // references. Only a dirty position is serialized again.
                            room.Write7BitEncodedInt(1);
                            room.Write(false); room.Write(temporary); clock.Write(room); Animal(room);
                            room.Write7BitEncodedInt(repeatPosition.HasValue ? 1 : 0);
                            if (repeatPosition.HasValue)
                            {
                                room.Write(temporary); clock.Write(room);
                                room.Block(change =>
                                {
                                    change.Write(false);
                                    change.Block(pet =>
                                    {
                                        pet.Fields(NetSchema.FarmAnimal, repeatPosition.Value ? [1, 7, 37] : [7, 37]);
                                        if (repeatPosition.Value)
                                        {
                                            pet.Fields(3, 0); pet.Write(192f); pet.Write(wrongTile ? 256f : 192f);
                                        }
                                        pet.Fields(2, 0, 1); Location(pet);
                                        pet.Fields(2, 0, 1);
                                        if (wrongHome) { Text(pet, "Farm"); pet.Write(false); }
                                        else Location(pet);
                                    });
                                });
                            }
                            room.Write(count); room.Write(false);
                            room.Block(list =>
                            {
                                list.Fields(10, count - 1);
                                list.Write(roster ?? temporary);
                            });
                        });
                    });
                });
            });
        }, player);
    }

    private static async Task ValidateBilling()
    {
        var home = new BuildingState(Guid.NewGuid(), BuildingKind.Coop, new(60, 40), 1, 1, null);
        var start = HerdTests.Setup(home);
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), start);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        await Enter(lan, 1, "AnimalShop", 12, 16);
        await Enter(lan, 2, "AnimalShop", 13, 16);

        async Task AssertEmpty()
        {
            foreach (var player in new[] { 1L, 2L }) await Order(lan, player, "!ranch");
            var current = (await engine.InspectAsync()).World;
            Check(current.Wallet == start.Wallet && current.Entities!.Animals.IsEmpty, "invalid order charged");
        }

        lan.Send(1, Proposal(home.Id, 1, name: "[1]"));
        lan.Send(1, Credit(-800, 1));
        await AssertEmpty();
        await lan.Drop(1);
        await lan.Expect(2, 19, 1, true);
        await lan.Join(1, scenes: 2);
        lan.Send(1, Credit(-799, 1));
        lan.Send(1, Proposal(home.Id, 1));
        await AssertEmpty();
        lan.Send(1, Proposal(home.Id, 2, count: 2));
        await AssertEmpty();
        lan.Send(1, Credit(-800, 2));
        lan.Send(2, Proposal(home.Id, 1, player: 2));
        await AssertEmpty();
        await lan.Drop(2);
        lan.Send(1, Proposal(home.Id, 3));
        lan.Send(1, Proposal(home.Id, 3));
        lan.Send(1, Credit(-800, 2));
        await Order(lan, 1, "!ranch");
        var end = (await engine.InspectAsync()).World;
        var animal = end.Entities!.Animals.Single();
        Check(animal is { Name: "Pip", Stall: 0, OwnerId: 1 } && Ranch.NetworkId(animal.Id) != 91 &&
            end.Wallet.Balance(1) == start.Wallet.Balance(1) - 800 && end.Wallet.Version == start.Wallet.Version + 1,
            "one order may not transfer a client identity or produce two debits");
        InitialWorld.Validate(end);
    }

    public static async Task Run()
    {
        var house = Guid.NewGuid();
        var packet = Proposal(house);
        Check(AnimalPurchase.Read(packet, 1) is { Name: "Pip", Species.Kind: AnimalKind.WhiteChicken },
            "purchase proposal");
        for (int n = 0; n < packet.Length; n++)
            Check(AnimalPurchase.Read(packet.AsSpan(0, n), 1) == null, "truncated purchase");
        Check(AnimalPurchase.Read(packet, 2) == null && AnimalPurchase.Read(Proposal(house, owner: 2), 1) == null &&
            AnimalPurchase.Read(Proposal(house, age: 3), 1) == null &&
            AnimalPurchase.Read(Proposal(house, roster: 9), 1) == null, "inconsistent animal metadata");
        foreach (bool repeats in new[] { true, false })
        {
            var edit = Proposal(house, repeatPosition: repeats);
            Check(AnimalPurchase.Read(edit, 1)?.TemporaryId == 91, $"keyed edit, repeated position={repeats}");
            Check(AnimalPurchase.Read(Proposal(house, repeatPosition: repeats, wrongHome: true), 1) == null,
                "invalid home reference");
            for (int n = 0; n < edit.Length; n++)
                Check(AnimalPurchase.Read(edit.AsSpan(0, n), 1) == null, "truncated keyed edit");
        }
        Check(AnimalPurchase.Read(Proposal(house, repeatPosition: true, wrongTile: true), 1) == null,
            "contradictory tile");
        await ValidateBilling();
        Console.WriteLine("PASS livestock proposal, authority, cost, peer isolation, stale list, disconnect and replay");
    }
}
