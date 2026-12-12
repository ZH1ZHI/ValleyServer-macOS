using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ValleyServer.Standalone;

var dataDirectory = Path.Combine(Environment.CurrentDirectory, "standalone-data");
bool manual = false;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--manual-time") manual = true;
    else if (args[i] == "--data" && i + 1 < args.Length) dataDirectory = args[++i];
    else { Console.Error.WriteLine("Usage: ValleyServer.Standalone [--data DIRECTORY] [--manual-time]"); return 2; }
}

try
{
    await using var engine = await ServerEngine.CreateAsync(new FileSnapshotStore(dataDirectory));
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
    var sessions = new Dictionary<string, Guid>(StringComparer.Ordinal);
    var recovery = await engine.AdvanceClockAsync(TimeSpan.Zero);
    if (recovery.Kind == ResultKind.Rejected) Print(recovery);
    Task timer = manual ? Task.CompletedTask : RunClock(engine, cancellation.Token);
    long eventCursor = 0;
    Console.WriteLine($"Standalone server. Data: {Path.GetFullPath(dataDirectory)}");
    Console.WriteLine("No game assemblies or network listener. Coordinates are synthetic tile units.");
    Help();
    try
    {
        while (!cancellation.IsCancellationRequested)
        {
            Console.Write("> ");
            string? line = await Console.In.ReadLineAsync(cancellation.Token);
            if (line is null) break;
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            try
            {
                if (parts[0] is "quit" or "stop") break;
                switch (parts[0])
                {
                    case "machines":
                        Print(new { Recipes = MachineRecipe.All, Machines = (await engine.InspectAsync()).World.Entities!.Objects.Where(o => o.Machine != null) });
                        break;
                    case "machine-power" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new SetMachineEnabled(Session(parts[1]), parts[2], bool.Parse(parts[3]),
                            long.Parse(parts[4], CultureInfo.InvariantCulture))));
                        break;
                    case "machine-in" when parts.Length == 6:
                    case "machine-out" or "machine-cancel" when parts.Length == 7:
                        var machineSession = Session(parts[1]);
                        int machineSlot = int.Parse(parts[3], CultureInfo.InvariantCulture);
                        long machineBag = long.Parse(parts[4], CultureInfo.InvariantCulture);
                        long machineVersion = long.Parse(parts[5], CultureInfo.InvariantCulture);
                        MachineCommand machineCommand = parts[0] switch
                        {
                            "machine-in" => new InsertMachineInput(machineSession, parts[2], machineSlot, machineBag, machineVersion),
                            "machine-out" => new CollectMachineOutput(machineSession, parts[2], machineSlot, machineBag, machineVersion, Guid.Parse(parts[6])),
                            _ => new CancelProcessing(machineSession, parts[2], machineSlot, machineBag, machineVersion, Guid.Parse(parts[6]))
                        };
                        Print(await engine.ExecuteAsync(machineCommand));
                        break;
                    case "wallet":
                        Print((await engine.InspectAsync()).World.Wallet);
                        break;
                    case "wallet-mode" when parts.Length == 3:
                        Print(await engine.SetWalletModeAsync(new(Enum.Parse<WalletMode>(parts[1], true),
                            long.Parse(parts[2], CultureInfo.InvariantCulture))));
                        break;
                    case "currency" when parts.Length == 6:
                        Print(await engine.AdjustCurrencyAsync(new(long.Parse(parts[1], CultureInfo.InvariantCulture),
                            Enum.Parse<CurrencyKind>(parts[2], true), long.Parse(parts[3], CultureInfo.InvariantCulture),
                            long.Parse(parts[4], CultureInfo.InvariantCulture), parts[5])));
                        break;
                    case "pay" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new TransferMoney(Session(parts[1]), long.Parse(parts[2], CultureInfo.InvariantCulture),
                            long.Parse(parts[3], CultureInfo.InvariantCulture), long.Parse(parts[4], CultureInfo.InvariantCulture))));
                        break;
                    case "shipping":
                        var shippingWorld = (await engine.InspectAsync()).World;
                        Print(new { shippingWorld.Shipping, Last = shippingWorld.LastSettlement?.Economy });
                        break;
                    case "ship" when parts.Length == 8:
                        Print(await engine.ExecuteAsync(new DepositShippingItem(Session(parts[1]), Int(parts[2]), Int(parts[3]),
                            Num(parts[4]), Num(parts[5]), Num(parts[6]), Num(parts[7]))));
                        break;
                    case "unship" when parts.Length == 8:
                        Print(await engine.ExecuteAsync(new WithdrawShippingItem(Session(parts[1]), Guid.Parse(parts[2]), Int(parts[3]),
                            Num(parts[4]), Num(parts[5]), Num(parts[6]), Num(parts[7]))));
                        break;
                    case "shop":
                        var shopWorld = (await engine.InspectAsync()).World;
                        var definitions = shopWorld.Entities!.ItemDefinitions.ToDictionary(d => d.Id);
                        Print(new { shopWorld.Shop, Offers = ShopOffer.Catalog.Where(o => o.Available(definitions))
                            .Select(o => new { Offer = o, Remaining = shopWorld.Shop.Remaining(o) }) });
                        break;
                    case "buy" or "barter" when parts.Length == 10:
                        Print(await engine.ExecuteAsync(parts[0] == "buy"
                            ? new BuyItem(Session(parts[1]), parts[2], Int(parts[3]), Int(parts[4]), Num(parts[5]), Num(parts[6]),
                                Num(parts[7]), Num(parts[8]), Num(parts[9]))
                            : new BarterItems(Session(parts[1]), parts[2], Int(parts[3]), Int(parts[4]), Num(parts[5]), Num(parts[6]),
                                Num(parts[7]), Num(parts[8]), Int(parts[9]))));
                        break;
                    case "sell" when parts.Length == 7:
                        Print(await engine.ExecuteAsync(new SellItem(Session(parts[1]), Int(parts[2]), Int(parts[3]),
                            Num(parts[4]), Num(parts[5]), Num(parts[6]))));
                        break;
                    case "expand-bag" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new PurchaseService(Session(parts[1]), ServiceKind.BackpackExpansion,
                            Num(parts[2]), Num(parts[3]), Num(parts[4]))));
                        break;
                    case "tool-upgrade" when parts.Length == 6:
                        Print(await engine.ExecuteAsync(new StartToolUpgrade(Session(parts[1]), Int(parts[2]),
                            Num(parts[3]), Num(parts[4]), Num(parts[5]))));
                        break;
                    case "tool-collect" when parts.Length == 6:
                        Print(await engine.ExecuteAsync(new CollectToolUpgrade(Session(parts[1]), Guid.Parse(parts[2]), Int(parts[3]),
                            Num(parts[4]), Num(parts[5]))));
                        break;
                    case "player-add" when parts.Length == 7:
                        Print(await engine.CreatePlayerAsync(new(Num(parts[1]), parts[2], parts[3], Point(parts[4], parts[5]), Num(parts[6]))));
                        break;
                    case "player-style" when parts.Length == 5:
                        Print(await engine.CustomizePlayerAsync(new(Num(parts[1]), parts[2], Int(parts[3]), Num(parts[4]))));
                        break;
                    case "assign-cabin" when parts.Length == 6:
                        Print(await engine.AssignCabinAsync(new(Num(parts[1]), parts[2], Point(parts[3], parts[4]), Num(parts[5]))));
                        break;
                    case "player-delete" when parts.Length == 4:
                        Print(await engine.DeletePlayerAsync(new(Num(parts[1]), Num(parts[2]), Num(parts[3]))));
                        break;
                    case "buildings":
                        Print(new { BuildingPlan.Plans, (await engine.InspectAsync()).World.Entities!.Buildings });
                        break;
                    case "build" when parts.Length == 7:
                        Print(await engine.ExecuteAsync(new StartBuildingConstruction(Session(parts[1]), Enum.Parse<BuildingKind>(parts[2], true),
                            Point(parts[3], parts[4]), Num(parts[5]), Num(parts[6]))));
                        break;
                    case "building-move" when parts.Length == 7:
                    case "building-color" or "building-upgrade" when parts.Length == 6:
                    case "demolish" when parts.Length == 5:
                        var builder = Session(parts[1]);
                        var site = Guid.Parse(parts[2]);
                        long siteVersion = Num(parts[3]), siteEpoch = Num(parts[4]);
                        BuildingCommand operationAtSite = parts[0] switch
                        {
                            "building-move" => new MoveBuilding(builder, site, siteVersion, siteEpoch, Point(parts[5], parts[6])),
                            "building-color" => new ChangeBuildingAppearance(builder, site, siteVersion, siteEpoch,
                                parts[5] == "-" ? null : Int(parts[5])),
                            "building-upgrade" => new UpgradeBuilding(builder, site, siteVersion, siteEpoch, Num(parts[5])),
                            _ => new DemolishBuilding(builder, site, siteVersion, siteEpoch)
                        };
                        Print(await engine.ExecuteAsync(operationAtSite));
                        break;
                    case "renovate" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new RenovateHouse(Session(parts[1]), Num(parts[2]), Num(parts[3]), Num(parts[4]))));
                        break;
                    case "decorate" when parts.Length == 6:
                        Print(await engine.ExecuteAsync(new ChangeDecoration(Session(parts[1]), Int(parts[2]), Int(parts[3]),
                            Num(parts[4]), Num(parts[5]))));
                        break;
                    case "furniture-move" when parts.Length == 8:
                        Print(await engine.ExecuteAsync(new MoveFurniture(Session(parts[1]), parts[2], Num(parts[3]),
                            Num(parts[4]), Point(parts[5], parts[6]), Int(parts[7]))));
                        break;
                    case "gate" when parts.Length == 6:
                        Print(await engine.ExecuteAsync(new ToggleGate(Session(parts[1]), parts[2], Num(parts[3]),
                            Num(parts[4]), bool.Parse(parts[5]))));
                        break;
                    case "fence-repair" when parts.Length == 7:
                        Print(await engine.ExecuteAsync(new RepairFence(Session(parts[1]), parts[2], Num(parts[3]),
                            Num(parts[4]), Int(parts[5]), Num(parts[6]))));
                        break;
                    case "link-inventory" when parts.Length == 5:
                        Print(await engine.LinkGlobalInventoryAsync(new(parts[1], parts[2], Enum.Parse<SharedContainerKind>(parts[3], true),
                            Num(parts[4]))));
                        break;
                    case "cook" when parts.Length == 5:
                        var cook = await Player(parts[1]);
                        var kitchen = await engine.InspectAsync();
                        var fridge = kitchen.World.Entities!.Chests.FirstOrDefault(c => c.Id == parts[2])
                            ?? throw new ArgumentException("Unknown fridge.");
                        var kitchenLease = kitchen.ChestAccess.FirstOrDefault(l => l.SessionId == cook.SessionId && l.ChestId == fridge.Id);
                        var bags = kitchen.World.Entities.Inventories;
                        Print(await engine.ExecuteAsync(new CookMeal(cook.SessionId, parts[3], fridge.Id, kitchenLease?.LeaseId ?? Guid.Empty,
                            Int(parts[4]), bags.Single(i => i.Id == InventoryModel.BackpackId(cook.PlayerId)).Version,
                            bags.Single(i => i.Id == fridge.InventoryId).Version, cook.MovementEpoch)));
                        break;
                    case "animals":
                        var herd = await engine.InspectAsync();
                        Print(new { herd.World.Entities!.Animals, herd.AnimalPositions });
                        break;
                    case "animal-move" when parts.Length == 6:
                        Print(await engine.MoveAnimalAsync(new(Guid.Parse(parts[1]), Guid.Parse(parts[2]), parts[3], Point(parts[4], parts[5]))));
                        break;
                    case "animal-birth" when parts.Length == 4:
                        Print(await engine.RegisterAnimalBirthAsync(new(Guid.Parse(parts[1]), Num(parts[2]), Num(parts[3]))));
                        break;
                    case "animal-remove" when parts.Length == 4:
                        Print(await engine.RemoveAnimalAsync(new(Guid.Parse(parts[1]), Num(parts[2]), parts[3])));
                        break;
                    case "animal-buy" or "animal-hatch" or "animal-feed" or "animal-collect" or "animal-home" when parts.Length == 7:
                    case "animal-door" or "animal-sell" when parts.Length == 6:
                    case "animal-pet" when parts.Length == 5:
                        var keeper = Session(parts[1]);
                        var animalKey = Guid.Parse(parts[2]);
                        long animalVersion = Num(parts[3]), animalEpoch = Num(parts[4]);
                        ServerCommand livestock = parts[0] switch
                        {
                            "animal-buy" => new BuyAnimal(keeper, animalKey, animalVersion, animalEpoch, Enum.Parse<AnimalKind>(parts[5], true), Num(parts[6])),
                            "animal-hatch" => new HatchAnimal(keeper, animalKey, animalVersion, animalEpoch, Int(parts[5]), Num(parts[6])),
                            "animal-door" => new SetAnimalDoor(keeper, animalKey, animalVersion, animalEpoch, bool.Parse(parts[5])),
                            "animal-sell" => new SellAnimal(keeper, animalKey, animalVersion, animalEpoch, Num(parts[5])),
                            "animal-home" => new ChangeAnimalHome(keeper, animalKey, animalVersion, animalEpoch, Guid.Parse(parts[5]), Num(parts[6])),
                            "animal-feed" => new FeedAnimal(keeper, animalKey, animalVersion, animalEpoch, Int(parts[5]), Num(parts[6])),
                            "animal-collect" => new CollectAnimalProduce(keeper, animalKey, animalVersion, animalEpoch, Int(parts[5]), Num(parts[6])),
                            _ => new PetAnimal(keeper, animalKey, animalVersion, animalEpoch)
                        };
                        Print(await engine.ExecuteAsync(livestock));
                        break;
                    case "adopt" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new AdoptPet(Session(parts[1]), Enum.Parse<PetKind>(parts[2], true), parts[3], Num(parts[4]))));
                        break;
                    case "pet-water" when parts.Length == 7:
                        Print(await engine.ExecuteAsync(new FillPetBowl(Session(parts[1]), Guid.Parse(parts[2]), Num(parts[3]), Num(parts[4]),
                            Num(parts[5]), Num(parts[6]))));
                        break;
                    case "assign-horse" when parts.Length == 4:
                        Print(await engine.AssignHorseAsync(new(Guid.Parse(parts[1]), parts[2] == "-" ? null : Num(parts[2]), Num(parts[3]))));
                        break;
                    case "mount" when parts.Length == 6:
                        Print(await engine.ExecuteAsync(new MountHorse(Session(parts[1]), Guid.Parse(parts[2]), Num(parts[3]),
                            Num(parts[4]), Num(parts[5]))));
                        break;
                    case "dismount" when parts.Length == 4:
                        Print(await engine.ExecuteAsync(new DismountHorse(Session(parts[1]), Guid.Parse(parts[2]), Num(parts[3]))));
                        break;
                    case "pond-stock" or "pond-collect" or "pond-remove" when parts.Length == 7:
                    case "pond-submit" when parts.Length == 8:
                        var angler = Session(parts[1]);
                        var pondId = Guid.Parse(parts[2]);
                        long pondVersion = Num(parts[3]), pondEpoch = Num(parts[4]), pondBag = Num(parts[6]);
                        int pondSlot = Int(parts[5]);
                        PondCommand pondAction = parts[0] switch
                        {
                            "pond-stock" => new StockFishPond(angler, pondId, pondVersion, pondEpoch, pondSlot, pondBag),
                            "pond-submit" => new SubmitFishPondItem(angler, pondId, pondVersion, pondEpoch, pondSlot, pondBag, Int(parts[7])),
                            "pond-remove" => new RemovePondFish(angler, pondId, pondVersion, pondEpoch, pondSlot, pondBag),
                            _ => new CollectPondProduce(angler, pondId, pondVersion, pondEpoch, pondSlot, pondBag)
                        };
                        Print(await engine.ExecuteAsync(pondAction));
                        break;
                    case "cast" when parts.Length == 7:
                        Print(await engine.ExecuteAsync(new BeginFishing(Session(parts[1]), Point(parts[2], parts[3]),
                            parts[4] == "-" ? null : Int(parts[4]), Num(parts[5]), Num(parts[6]))));
                        break;
                    case "reel" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new ResolveFishingAttempt(Session(parts[1]), Guid.Parse(parts[2]), Int(parts[3]), Num(parts[4]))));
                        break;
                    case "fish-cancel" when parts.Length == 3:
                        Print(await engine.ExecuteAsync(new CancelFishing(Session(parts[1]), Guid.Parse(parts[2]))));
                        break;
                    case "pot-bait" or "pot-collect" when parts.Length == 7:
                        Print(await engine.ExecuteAsync(parts[0] == "pot-bait"
                            ? new BaitCrabPot(Session(parts[1]), parts[2], Int(parts[3]), Num(parts[4]), Num(parts[5]), Num(parts[6]))
                            : new CollectCrabPot(Session(parts[1]), parts[2], Int(parts[3]), Num(parts[4]), Num(parts[5]), Num(parts[6]))));
                        break;
                    case "levels":
                        var dungeonView = await engine.InspectAsync();
                        Print(new { dungeonView.World.Dungeon, dungeonView.DungeonLevels });
                        break;
                    case "mine" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new EnterDungeonLevel(Session(parts[1]), Int(parts[2]), Num(parts[3]), Num(parts[4]))));
                        break;
                    case "level-generate" when parts.Length == 3:
                        Print(await engine.GenerateDungeonLevelAsync(new(Int(parts[1]), Num(parts[2]))));
                        break;
                    case "level-retire" when parts.Length == 3:
                        Print(await engine.RetireDungeonLevelAsync(new(Guid.Parse(parts[1]), Num(parts[2]))));
                        break;
                    case "mine-difficulty" when parts.Length == 3:
                        Print(await engine.ChangeDungeonDifficultyAsync(new(Enum.Parse<DungeonDifficulty>(parts[1], true), Num(parts[2]))));
                        break;
                    case "ladder" or "shaft" when parts.Length == 5:
                    case "mine-switch" when parts.Length == 6:
                    case "mine-reward" or "bridge" when parts.Length == 8:
                        var miner = Session(parts[1]);
                        var levelId = Guid.Parse(parts[2]);
                        long levelVersion = Num(parts[3]), levelEpoch = Num(parts[4]);
                        DungeonCommand mineCommand = parts[0] switch
                        {
                            "mine-switch" => new ActivateDungeonSwitch(miner, levelId, levelVersion, levelEpoch, Int(parts[5])),
                            "ladder" => new UseLadder(miner, levelId, levelVersion, levelEpoch),
                            "shaft" => new UseShaft(miner, levelId, levelVersion, levelEpoch),
                            "bridge" => new RestoreVolcanoBridge(miner, levelId, levelVersion, levelEpoch, Int(parts[5]), Num(parts[6]), Num(parts[7])),
                            _ => new ClaimDungeonReward(miner, levelId, levelVersion, levelEpoch, Int(parts[5]), Num(parts[6]), Num(parts[7]))
                        };
                        Print(await engine.ExecuteAsync(mineCommand));
                        break;
                    case "forge" or "unforge" when parts.Length == 6:
                        Print(await engine.ExecuteAsync(parts[0] == "forge"
                            ? new ForgeItem(Session(parts[1]), Int(parts[2]), Int(parts[3]), Num(parts[4]), Num(parts[5]))
                            : new UnforgeItem(Session(parts[1]), Int(parts[2]), Int(parts[3]), Num(parts[4]), Num(parts[5]))));
                        break;
                    case "recover-item" when parts.Length == 6:
                        Print(await engine.ExecuteAsync(new RecoverLostItems(Session(parts[1]), Guid.Parse(parts[2]), Int(parts[3]),
                            Num(parts[4]), Num(parts[5]))));
                        break;
                    case "monster-add" when parts.Length == 6:
                        Print(await engine.SpawnMonsterAsync(new(Guid.Parse(parts[1]), Num(parts[2]), Enum.Parse<MonsterKind>(parts[3], true),
                            Point(parts[4], parts[5]))));
                        break;
                    case "monster-move" when parts.Length == 6:
                        Print(await engine.UpdateMonsterAsync(new(Guid.Parse(parts[1]), Num(parts[2]), Guid.Parse(parts[3]), Point(parts[4], parts[5]))));
                        break;
                    case "monster-contact" when parts.Length == 7:
                        Print(await engine.ResolveMonsterContactAsync(new(Guid.Parse(parts[1]), Num(parts[2]), Guid.Parse(parts[3]), Session(parts[4]),
                            Num(parts[5]), Num(parts[6]))));
                        break;
                    case "spell" when parts.Length == 8:
                        Print(await engine.ExecuteAsync(new PerformAttack(Session(parts[1]), Guid.Parse(parts[2]), Num(parts[3]),
                            Num(parts[4]), Guid.Parse(parts[5]), Enum.Parse<Spell>(parts[6], true), Num(parts[7]))));
                        break;
                    case "npcs": Print((await engine.InspectAsync()).World.Entities!.Npcs); break;
                    case "npc-add" when parts.Length == 6:
                        Print(await engine.SpawnNpcAsync(new(parts[1], parts[2], Point(parts[3], parts[4]), Num(parts[5]))));
                        break;
                    case "npc-home" when parts.Length == 6:
                        Print(await engine.ChangeNpcHomeAsync(new(Guid.Parse(parts[1]), parts[2], Point(parts[3], parts[4]), Num(parts[5]))));
                        break;
                    case "npc-move" when parts.Length == 7:
                        Print(await engine.MoveNpcAsync(new(Guid.Parse(parts[1]), parts[2], Point(parts[3], parts[4]),
                            Enum.Parse<NpcActivity>(parts[5], true), Num(parts[6]))));
                        break;
                    case "npc-schedule" when parts.Length >= 3 && (parts.Length - 3) % 5 == 0:
                        var stops = System.Collections.Immutable.ImmutableArray.CreateBuilder<NpcStop>();
                        for (int i = 3; i < parts.Length; i += 5)
                            stops.Add(new(Int(parts[i]), parts[i + 1], Point(parts[i + 2], parts[i + 3]), Enum.Parse<NpcActivity>(parts[i + 4], true)));
                        Print(await engine.AssignNpcScheduleAsync(new(Guid.Parse(parts[1]), stops.ToImmutable(), Num(parts[2]))));
                        break;
                    case "npc-remove" when parts.Length == 3:
                        Print(await engine.RemoveNpcAsync(new(Guid.Parse(parts[1]), Num(parts[2]))));
                        break;
                    case "talk" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new TalkToNpc(Session(parts[1]), Guid.Parse(parts[2]), Num(parts[3]), Num(parts[4]))));
                        break;
                    case "answer" when parts.Length == 4:
                        Print(await engine.ExecuteAsync(new ChooseDialogueOutcome(Session(parts[1]), Guid.Parse(parts[2]), Enum.Parse<DialogueChoice>(parts[3], true))));
                        break;
                    case "quests":
                        var questWorld = (await engine.InspectAsync()).World;
                        Print(new { questWorld.Orders, Players = questWorld.Players.Select(p => new { p.Id, p.Quests }) });
                        break;
                    case "quest-accept" when parts.Length == 4:
                        Print(await engine.ExecuteAsync(new AcceptQuest(Session(parts[1]), Enum.Parse<ObjectiveKind>(parts[2], true), Num(parts[3]))));
                        break;
                    case "order-offer" when parts.Length == 3:
                        Print(await engine.OfferSpecialOrderAsync(new(Enum.Parse<ObjectiveKind>(parts[1], true), Num(parts[2]))));
                        break;
                    case "order-accept" or "quest-cancel" when parts.Length == 4:
                    case "quest-submit" or "quest-claim" when parts.Length == 6:
                        var questSession = Session(parts[1]);
                        var questId = Guid.Parse(parts[2]);
                        long questVersion = Num(parts[3]);
                        ObjectiveCommand questAction = parts[0] switch
                        {
                            "order-accept" => new AcceptSpecialOrder(questSession, questId, questVersion),
                            "quest-cancel" => new CancelQuest(questSession, questId, questVersion),
                            "quest-submit" => new SubmitQuestItem(questSession, questId, questVersion, Int(parts[4]), Num(parts[5])),
                            _ => new ClaimQuestReward(questSession, questId, questVersion, Int(parts[4]), Num(parts[5]))
                        };
                        Print(await engine.ExecuteAsync(questAction));
                        break;
                    case "mail":
                        Print((await engine.InspectAsync()).World.Players.Select(p => new { p.Id, p.Mail }));
                        break;
                    case "mail-add" when parts.Length is 5 or 7:
                        Print(await engine.ScheduleMailAsync(new(Guid.Parse(parts[1]), Num(parts[2]), parts[3], Num(parts[4]),
                            parts.Length == 7 ? new(parts[5], Int(parts[6])) : null)));
                        break;
                    case "mail-read" when parts.Length == 3:
                        Print(await engine.ExecuteAsync(new ReadMail(Session(parts[1]), Guid.Parse(parts[2]))));
                        break;
                    case "mail-claim" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new ClaimMailAttachment(Session(parts[1]), Guid.Parse(parts[2]), Int(parts[3]), Num(parts[4]))));
                        break;
                    case "social":
                        var social = await engine.InspectAsync();
                        Print(new { social.World.Bonds, social.Invitations, Families = social.World.Players.Select(p => new { p.Id, p.Children }) });
                        break;
                    case "friendship" when parts.Length == 6:
                        Print(await engine.ApplyFriendshipChangeAsync(new(Num(parts[1]), PartnerId(parts[2]), Int(parts[3]), Num(parts[4]), parts[5])));
                        break;
                    case "gift" when parts.Length == 8:
                        Print(await engine.ExecuteAsync(new GiveGift(Session(parts[1]), Guid.Parse(parts[2]), Num(parts[3]),
                            Num(parts[4]), Int(parts[5]), Num(parts[6]), Num(parts[7]))));
                        break;
                    case "player-gift" when parts.Length == 7:
                        Print(await engine.ExecuteAsync(new TransferGiftToPlayer(Session(parts[1]), Num(parts[2]), Num(parts[3]),
                            Int(parts[4]), Num(parts[5]), Num(parts[6]))));
                        break;
                    case "date" or "propose" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(parts[0] == "date"
                            ? new ProposeRelationship(Session(parts[1]), PartnerId(parts[2]), Num(parts[3]), Num(parts[4]))
                            : new ProposeMarriage(Session(parts[1]), PartnerId(parts[2]), Num(parts[3]), Num(parts[4]))));
                        break;
                    case "respond" when parts.Length == 4:
                        Print(await engine.ExecuteAsync(new RespondToProposal(Session(parts[1]), Guid.Parse(parts[2]), bool.Parse(parts[3]))));
                        break;
                    case "divorce" when parts.Length == 3:
                        Print(await engine.ExecuteAsync(new RequestDivorce(Session(parts[1]), Num(parts[2]))));
                        break;
                    case "adopt-child" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new ChooseFamilyOutcome(Session(parts[1]), parts[2], Num(parts[3]), Num(parts[4]))));
                        break;
                    case "community": Print((await engine.InspectAsync()).World.Community); break;
                    case "ferry" when parts.Length == 3:
                        Print(await engine.UpdateRouteAsync(new(bool.Parse(parts[1]), Num(parts[2]))));
                        break;
                    case "membership" or "town-upgrade" or "museum-claim" when parts.Length == 6:
                    case "bundle" or "bundle-claim" or "donate" or "museum-move" when parts.Length == 7:
                        var patron = Session(parts[1]);
                        long townVersion = Num(parts[2]), townBag = Num(parts[3]), townEpoch = Num(parts[4]);
                        CommunityCommand project = parts[0] switch
                        {
                            "membership" => new BuyJojaMembership(patron, townVersion, townBag, townEpoch, Num(parts[5])),
                            "town-upgrade" => new PurchaseCommunityUpgrade(patron, townVersion, townBag, townEpoch, Num(parts[5])),
                            "bundle" => new ContributeBundle(patron, townVersion, townBag, townEpoch, Enum.Parse<BundleKind>(parts[5], true), Int(parts[6])),
                            "bundle-claim" => new ClaimBundleReward(patron, townVersion, townBag, townEpoch, Enum.Parse<BundleKind>(parts[5], true), Int(parts[6])),
                            "donate" => new DonateMuseumItem(patron, townVersion, townBag, townEpoch, Int(parts[5]), Int(parts[6])),
                            "museum-move" => new RearrangeMuseum(patron, townVersion, townBag, townEpoch, Int(parts[5]), Int(parts[6])),
                            _ => new ClaimMuseumReward(patron, townVersion, townBag, townEpoch, Int(parts[5]))
                        };
                        Print(await engine.ExecuteAsync(project));
                        break;
                    case "island": Print((await engine.InspectAsync()).World.Island); break;
                    case "walnut" when parts.Length == 4:
                        Print(await engine.RecordWalnutAsync(new(Num(parts[1]), Enum.Parse<WalnutSource>(parts[2], true), Num(parts[3]))));
                        break;
                    case "visitors" when parts.Length == 3:
                        Print(await engine.ScheduleIslandVisitorsAsync(new(Num(parts[1]), Num(parts[2]))));
                        break;
                    case "island-buy" or "resort" or "puzzle" when parts.Length == 5:
                    case "raccoon" when parts.Length == 6:
                        var visitor = Session(parts[1]);
                        long islandVersion = Num(parts[2]), islandEpoch = Num(parts[3]);
                        IslandCommand islandRequest = parts[0] switch
                        {
                            "resort" => new SetResortState(visitor, islandVersion, islandEpoch, bool.Parse(parts[4])),
                            "puzzle" => new SolveIslandPuzzle(visitor, islandVersion, islandEpoch, parts[4]),
                            "island-buy" => new PurchaseIslandUpgrade(visitor, islandVersion, islandEpoch, Enum.Parse<IslandUpgrade>(parts[4], true)),
                            _ => new SubmitRaccoonRequest(visitor, islandVersion, islandEpoch, Int(parts[4]), Num(parts[5]))
                        };
                        Print(await engine.ExecuteAsync(islandRequest));
                        break;
                    case "evaluate" when parts.Length == 3:
                        Print(await engine.EvaluateAchievementAsync(new(Num(parts[1]), Num(parts[2]))));
                        break;
                    case "book" or "note" or "mastery" or "treasure" when parts.Length == 5:
                        var reader = Session(parts[1]);
                        int readSlot = Int(parts[2]);
                        long readVersion = Num(parts[3]), readEpoch = Num(parts[4]);
                        DiscoveryCommand discovery = parts[0] switch
                        {
                            "book" => new ReadBook(reader, readSlot, readVersion, readEpoch),
                            "note" => new ReadSecretNote(reader, readSlot, readVersion, readEpoch),
                            "mastery" => new ClaimMasteryReward(reader, readSlot, readVersion, readEpoch),
                            _ => new ResolveTreasure(reader, readSlot, readVersion, readEpoch)
                        };
                        Print(await engine.ExecuteAsync(discovery));
                        break;
                    case "festivals": Print((await engine.InspectAsync()).World.Festivals); break;
                    case "fair-plan" when parts.Length == 3:
                        Print(await engine.ScheduleFestivalAsync(new(Num(parts[1]), Num(parts[2]))));
                        break;
                    case "fair-start" or "fair-next" or "fair-end" when parts.Length == 3:
                        Guid fairId = Guid.Parse(parts[1]);
                        long fairVersion = Num(parts[2]);
                        Print(await (parts[0] switch
                        {
                            "fair-start" => engine.StartFestivalAsync(new(fairId, fairVersion)),
                            "fair-next" => engine.AdvanceFestivalPhaseAsync(new(fairId, fairVersion)),
                            _ => engine.EndFestivalAsync(new(fairId, fairVersion))
                        }));
                        break;
                    case "fair-join" when parts.Length == 5:
                    case "fair-ready" when parts.Length == 6:
                    case "fair-enter" or "fair-claim" when parts.Length == 7:
                        var entrant = Session(parts[1]);
                        var fair = Guid.Parse(parts[2]);
                        long fairVer = Num(parts[3]), fairEpoch = Num(parts[4]);
                        FestivalCommand fairRequest = parts[0] switch
                        {
                            "fair-join" => new JoinFestival(entrant, fair, fairVer, fairEpoch),
                            "fair-ready" => new SetFestivalReady(entrant, fair, fairVer, fairEpoch, bool.Parse(parts[5])),
                            "fair-enter" => new SubmitFestivalAction(entrant, fair, fairVer, fairEpoch, Int(parts[5]), Num(parts[6])),
                            _ => new ClaimFestivalReward(entrant, fair, fairVer, fairEpoch, Int(parts[5]), Num(parts[6]))
                        };
                        Print(await engine.ExecuteAsync(fairRequest));
                        break;
                    case "story-start" when parts.Length == 3:
                        Print(await engine.StartStoryEventAsync(new(Num(parts[1]), Num(parts[2]))));
                        break;
                    case "story-complete" when parts.Length == 3:
                        Print(await engine.CompleteStoryEventAsync(new(Num(parts[1]), Guid.Parse(parts[2]))));
                        break;
                    case "story-choose" when parts.Length == 4:
                        Print(await engine.ExecuteAsync(new ChooseStoryOption(Session(parts[1]), Guid.Parse(parts[2]), Enum.Parse<StoryOption>(parts[3], true))));
                        break;
                    case "story-skip" when parts.Length == 3:
                        Print(await engine.ExecuteAsync(new SkipStoryEvent(Session(parts[1]), Guid.Parse(parts[2]))));
                        break;
                    case "arcade" when parts.Length == 3:
                        Print(await engine.ExecuteAsync(new StartMinigame(Session(parts[1]), Num(parts[2]))));
                        break;
                    case "signal" when parts.Length == 7:
                        Print(await engine.ExecuteAsync(new SubmitMinigameAction(Session(parts[1]), Guid.Parse(parts[2]), Int(parts[3]),
                            Enum.Parse<SignalColor>(parts[4], true), Int(parts[5]), Num(parts[6]))));
                        break;
                    case "arcade-end" when parts.Length == 3:
                        Print(await engine.EndMinigameAsync(new(Num(parts[1]), Guid.Parse(parts[2]))));
                        break;
                    case "mist" when parts.Length == 4:
                        Print(await engine.StartSpecialWeatherAsync(new(Num(parts[1]), Num(parts[2]), Int(parts[3]))));
                        break;
                    case "mist-end" when parts.Length == 2:
                        Print(await engine.EndSpecialWeatherAsync(new(Guid.Parse(parts[1]))));
                        break;
                    case "lightning" when parts.Length == 6:
                        Print(await engine.ResolveLightningAsync(new(Num(parts[1]), Point(parts[2], parts[3]), Guid.Parse(parts[4]), Num(parts[5]))));
                        break;
                    case "resync" when parts.Length == 3:
                        Print(await engine.ExecuteAsync(new RequestResync(Session(parts[1]), Num(parts[2]))));
                        break;
                    case "permit" when parts.Length == 4:
                        Print(await engine.SetPlayerPermissionAsync(new(Num(parts[1]), Enum.Parse<PlayerPermissions>(parts[2], true), Num(parts[3]))));
                        break;
                    case "ban" when parts.Length == 4:
                        Print(await engine.SetPlayerBanAsync(new(Num(parts[1]), bool.Parse(parts[2]), Num(parts[3]))));
                        break;
                    case "emote" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new SendEmote(Session(parts[1]), Num(parts[2]), Num(parts[3]), parts[4])));
                        break;
                    case "chat" when parts.Length >= 5:
                        var channel = Enum.Parse<ChatScope>(parts[3], true);
                        Print(await engine.ExecuteAsync(new SendChat(Session(parts[1]), Num(parts[2]), channel,
                            string.Join(" ", parts.Skip(channel == ChatScope.Private ? 5 : 4)), channel == ChatScope.Private ? Num(parts[4]) : null)));
                        break;
                    case "announce" when parts.Length >= 3:
                        Print(await engine.PublishAnnouncementAsync(new(Guid.Parse(parts[1]), string.Join(" ", parts.Skip(2)))));
                        break;
                    case "notify" when parts.Length >= 4:
                        Print(await engine.IssueNotificationAsync(new(Guid.Parse(parts[1]), Num(parts[2]), string.Join(" ", parts.Skip(3)))));
                        break;
                    case "help": Help(); break;
                    case "open" when parts.Length == 2:
                        var sessionId = Guid.NewGuid();
                        if (sessions.ContainsKey(parts[1])) throw new ArgumentException("Alias exists; use a new alias for reconnect.");
                        Print(await engine.ExecuteAsync(new OpenSession(sessionId)));
                        sessions.Add(parts[1], sessionId);
                        break;
                    case "join" when parts.Length == 3:
                        Print(await engine.ExecuteAsync(new JoinPlayer(Session(parts[1]), long.Parse(parts[2], CultureInfo.InvariantCulture))));
                        break;
                    case "leave" when parts.Length == 2:
                        Print(await engine.ExecuteAsync(new LeavePlayer(Session(parts[1])))); break;
                    case "move" when parts.Length == 4:
                        var moving = await Player(parts[1]);
                        Print(await engine.ExecuteAsync(new ApplyPlayerMovement(moving.SessionId, Point(parts[2], parts[3]),
                            moving.Facing, moving.LastMovementSequence + 1, moving.MovementEpoch)));
                        break;
                    case "warp" when parts.Length == 5:
                        var warping = await Player(parts[1]);
                        Print(await engine.ExecuteAsync(new ChangePlayerLocation(warping.SessionId, parts[2], Point(parts[3], parts[4]),
                            warping.Facing, warping.MovementEpoch)));
                        break;
                    case "ready-check":
                        var readyView = await engine.InspectAsync();
                        Print(new { readyView.ReadyCheck, Players = readyView.OnlinePlayers.Select(p =>
                            new { p.PlayerId, State = p.Sleep.ToString(), p.SleepVersion, p.SleepCheckId }) });
                        break;
                    case "begin-ready" when parts.Length == 1:
                        Print(await engine.BeginReadyCheckAsync(new((await engine.InspectAsync()).World.Calendar.DayId)));
                        break;
                    case "cancel-ready" when parts.Length == 1:
                        var pending = (await engine.InspectAsync()).ReadyCheck ?? throw new ArgumentException("No ready check.");
                        Print(await engine.CancelReadyCheckAsync(new(pending.Id)));
                        break;
                    case "enter-bed" when parts.Length == 2:
                        var sleeper = await Player(parts[1]);
                        Print(await engine.ExecuteAsync(new EnterBed(sleeper.SessionId,
                            (await engine.InspectAsync()).World.Calendar.DayId, sleeper.SleepVersion)));
                        break;
                    case "leave-bed" when parts.Length == 2:
                    case "ready" when parts.Length == 3:
                        var inBed = await Player(parts[1]);
                        var checkId = inBed.SleepCheckId ?? throw new ArgumentException("Enter bed first.");
                        Print(await engine.ExecuteAsync(parts[0] == "leave-bed"
                            ? new LeaveBed(inBed.SessionId, checkId, inBed.SleepVersion)
                            : new SetReady(inBed.SessionId, checkId, bool.Parse(parts[2]), inBed.SleepVersion)));
                        break;
                    case "weather" when parts.Length == 1:
                        Print((await engine.InspectAsync()).World.Conditions);
                        break;
                    case "set-weather" or "set-forecast" when parts.Length == 5:
                        var region = Enum.Parse<WeatherRegion>(parts[1], true);
                        var kind = Enum.Parse<WeatherKind>(parts[2], true);
                        long weatherDay = long.Parse(parts[3], CultureInfo.InvariantCulture);
                        long weatherVersion = long.Parse(parts[4], CultureInfo.InvariantCulture);
                        Print(parts[0] == "set-weather"
                            ? await engine.SetLocationWeatherAsync(new(region, kind, weatherDay, weatherVersion))
                            : await engine.SetWeatherForecastAsync(new(region, kind, weatherDay, weatherVersion)));
                        break;
                    case "set-luck" when parts.Length == 4:
                        Print(await engine.SetDailyLuckAsync(new(decimal.Parse(parts[1], CultureInfo.InvariantCulture),
                            long.Parse(parts[2], CultureInfo.InvariantCulture), long.Parse(parts[3], CultureInfo.InvariantCulture))));
                        break;
                    case "end-day" when parts.Length == 2:
                        Print(await engine.BeginDayTransitionAsync(new(long.Parse(parts[1], CultureInfo.InvariantCulture))));
                        break;
                    case "retry-day" when parts.Length == 2:
                        Print(await engine.RetryDayTransitionAsync(new(Guid.Parse(parts[1]))));
                        break;
                    case "tick" when parts.Length == 2:
                        if (!manual) throw new ArgumentException("Use --manual-time for explicit ticks.");
                        Print(await engine.AdvanceClockAsync(TimeSpan.FromMilliseconds(double.Parse(parts[1], CultureInfo.InvariantCulture))));
                        break;
                    case "power" when parts.Length == 2:
                        var user = await Player(parts[1]);
                        Print(new { user.Power, user.PowerVersion, user.MovementEpoch });
                        break;
                    case "charge" when parts.Length == 4:
                        Print(await engine.ExecuteAsync(new BeginToolCharge(Session(parts[1]),
                            long.Parse(parts[2], CultureInfo.InvariantCulture), long.Parse(parts[3], CultureInfo.InvariantCulture))));
                        break;
                    case "cancel-charge" when parts.Length == 3:
                        Print(await engine.ExecuteAsync(new CancelToolCharge(Session(parts[1]), long.Parse(parts[2], CultureInfo.InvariantCulture))));
                        break;
                    case "refill" when parts.Length == 7:
                        Print(await engine.ExecuteAsync(new RefillTool(Session(parts[1]), Point(parts[2], parts[3]),
                            long.Parse(parts[4], CultureInfo.InvariantCulture), long.Parse(parts[5], CultureInfo.InvariantCulture),
                            long.Parse(parts[6], CultureInfo.InvariantCulture))));
                        break;
                    case "spawn-forage" when parts.Length == 6:
                        Print(await engine.GenerateForageAsync(new(parts[1], Point(parts[2], parts[3]),
                            Enum.Parse<ResourceNodeKind>(parts[4], true), long.Parse(parts[5], CultureInfo.InvariantCulture))));
                        break;
                    case "collect" or "search-trash" or "pan" when parts.Length == 8:
                        var gatheringSession = Session(parts[1]);
                        var gatherTarget = Point(parts[2], parts[3]);
                        int gatherSlot = int.Parse(parts[4], CultureInfo.InvariantCulture);
                        long gatherBag = long.Parse(parts[5], CultureInfo.InvariantCulture);
                        long gatherEpoch = long.Parse(parts[6], CultureInfo.InvariantCulture);
                        long expected = long.Parse(parts[7], CultureInfo.InvariantCulture);
                        GatherCommand gather = parts[0] switch
                        {
                            "collect" => new CollectForage(gatheringSession, gatherTarget, gatherSlot, gatherBag, gatherEpoch, expected),
                            "pan" => new PanForResources(gatheringSession, gatherTarget, gatherSlot, gatherBag, gatherEpoch, expected),
                            _ => new SearchGarbageCan(gatheringSession, gatherTarget, gatherSlot, gatherBag, gatherEpoch, expected)
                        };
                        Print(await engine.ExecuteAsync(gather));
                        break;
                    case "resources":
                        var terrain = (await engine.InspectAsync()).World;
                        Print(new { terrain.Revision, terrain.Entities!.Resources });
                        break;
                    case "spread-grass" when parts.Length == 5:
                        Print(await engine.SpreadGrassAsync(new(parts[1], Point(parts[2], parts[3]),
                            long.Parse(parts[4], CultureInfo.InvariantCulture))));
                        break;
                    case "debris" when parts.Length == 6:
                        Print(await engine.GenerateDebrisAsync(new(parts[1], Point(parts[2], parts[3]),
                            Enum.Parse<ResourceNodeKind>(parts[4], true), long.Parse(parts[5], CultureInfo.InvariantCulture))));
                        break;
                    case "trees":
                        Print((await engine.InspectAsync()).World.Entities!.Trees);
                        break;
                    case "plant-tree" when parts.Length == 7:
                        Print(await engine.ExecuteAsync(new PlantTree(Session(parts[1]), Point(parts[2], parts[3]),
                            int.Parse(parts[4], CultureInfo.InvariantCulture), long.Parse(parts[5], CultureInfo.InvariantCulture),
                            long.Parse(parts[6], CultureInfo.InvariantCulture))));
                        break;
                    case "shake-tree" when parts.Length == 8:
                        Print(await engine.ExecuteAsync(new ShakeTree(Session(parts[1]), Point(parts[2], parts[3]),
                            int.Parse(parts[4], CultureInfo.InvariantCulture), long.Parse(parts[5], CultureInfo.InvariantCulture),
                            long.Parse(parts[6], CultureInfo.InvariantCulture), long.Parse(parts[7], CultureInfo.InvariantCulture))));
                        break;
                    case "seeds":
                        Print((await engine.InspectAsync()).World.Entities!.ItemDefinitions.Where(d => d.Crop is not null));
                        break;
                    case "harvest" when parts.Length == 8:
                        Print(await engine.ExecuteAsync(new HarvestCrop(Session(parts[1]), Point(parts[2], parts[3]),
                            int.Parse(parts[4], CultureInfo.InvariantCulture), long.Parse(parts[5], CultureInfo.InvariantCulture),
                            long.Parse(parts[6], CultureInfo.InvariantCulture), long.Parse(parts[7], CultureInfo.InvariantCulture))));
                        break;
                    case "plant" when parts.Length == 8:
                        Print(await engine.ExecuteAsync(new PlantCrop(Session(parts[1]), Point(parts[2], parts[3]),
                            int.Parse(parts[4], CultureInfo.InvariantCulture), long.Parse(parts[5], CultureInfo.InvariantCulture),
                            long.Parse(parts[6], CultureInfo.InvariantCulture), long.Parse(parts[7], CultureInfo.InvariantCulture))));
                        break;
                    case "fertilize" when parts.Length == 8:
                        Print(await engine.ExecuteAsync(new ApplyFertilizer(Session(parts[1]), Point(parts[2], parts[3]),
                            int.Parse(parts[4], CultureInfo.InvariantCulture), long.Parse(parts[5], CultureInfo.InvariantCulture),
                            long.Parse(parts[6], CultureInfo.InvariantCulture), long.Parse(parts[7], CultureInfo.InvariantCulture))));
                        break;
                    case "remove-crop" when parts.Length == 6:
                        Print(await engine.ExecuteAsync(new RemoveCrop(Session(parts[1]), Point(parts[2], parts[3]),
                            long.Parse(parts[4], CultureInfo.InvariantCulture), long.Parse(parts[5], CultureInfo.InvariantCulture))));
                        break;
                    case "remove-fertilizer" when parts.Length == 6:
                        Print(await engine.ExecuteAsync(new RemoveFertilizer(Session(parts[1]), Point(parts[2], parts[3]),
                            long.Parse(parts[4], CultureInfo.InvariantCulture), long.Parse(parts[5], CultureInfo.InvariantCulture))));
                        break;
                    case "crop-eaten" when parts.Length == 8:
                        Print(await engine.ResolveCropDamageAsync(new(parts[1], Point(parts[2], parts[3]),
                            long.Parse(parts[4], CultureInfo.InvariantCulture), long.Parse(parts[5], CultureInfo.InvariantCulture),
                            Guid.Parse(parts[6]), parts[7])));
                        break;
                    case "soil":
                        Print((await engine.InspectAsync()).World.Entities!.Soil);
                        break;
                    case "till" or "use-tool" when parts.Length == 8:
                    case "water" or "remove-soil" or "chop-tree" or "cut-grass" or "break-node" or "dig" when parts.Length == 9:
                        var toolSession = Session(parts[1]);
                        var tile = Point(parts[2], parts[3]);
                        long toolBag = long.Parse(parts[4], CultureInfo.InvariantCulture);
                        long toolVitals = long.Parse(parts[5], CultureInfo.InvariantCulture);
                        long toolPower = long.Parse(parts[6], CultureInfo.InvariantCulture);
                        long toolEpoch = long.Parse(parts[7], CultureInfo.InvariantCulture);
                        TargetedToolCommand use = parts[0] switch
                        {
                            "till" => new TillSoil(toolSession, tile, toolBag, toolVitals, toolPower, toolEpoch),
                            "dig" => new DigArtifactSpot(toolSession, tile, toolBag, toolVitals, toolPower, toolEpoch,
                                long.Parse(parts[8], CultureInfo.InvariantCulture)),
                            "cut-grass" => new CutGrass(toolSession, tile, toolBag, toolVitals, toolPower, toolEpoch,
                                long.Parse(parts[8], CultureInfo.InvariantCulture)),
                            "break-node" => new BreakResourceNode(toolSession, tile, toolBag, toolVitals, toolPower, toolEpoch,
                                long.Parse(parts[8], CultureInfo.InvariantCulture)),
                            "chop-tree" => new ChopTree(toolSession, tile, toolBag, toolVitals, toolPower, toolEpoch,
                                long.Parse(parts[8], CultureInfo.InvariantCulture)),
                            "remove-soil" => new RemoveSoil(toolSession, tile, toolBag, toolVitals, toolPower, toolEpoch,
                                long.Parse(parts[8], CultureInfo.InvariantCulture)),
                            "water" => new WaterSoil(toolSession, tile, toolBag, toolVitals, toolPower, toolEpoch,
                                long.Parse(parts[8], CultureInfo.InvariantCulture)),
                            _ => new UseTool(toolSession, tile, toolBag, toolVitals, toolPower, toolEpoch)
                        };
                        Print(await engine.ExecuteAsync(use));
                        break;
                    case "foods":
                        Print((await engine.InspectAsync()).World.Entities!.ItemDefinitions.Where(d => d.Food is not null));
                        break;
                    case "eat" when parts.Length == 6:
                        Print(await engine.ExecuteAsync(new ConsumeFood(Session(parts[1]), int.Parse(parts[2], CultureInfo.InvariantCulture),
                            long.Parse(parts[3], CultureInfo.InvariantCulture), long.Parse(parts[4], CultureInfo.InvariantCulture),
                            long.Parse(parts[5], CultureInfo.InvariantCulture))));
                        break;
                    case "sound" or "effect" when parts.Length is 6 or 7:
                        var scene = (await engine.InspectAsync()).World.Locations.FirstOrDefault(l => l.Id == parts[1])
                            ?? throw new ArgumentException("Unknown location.");
                        var origin = new PresentationOrigin(scene.Id, Point(parts[2], parts[3]), scene.InstanceId);
                        double? radius = parts.Length == 7 ? double.Parse(parts[6], CultureInfo.InvariantCulture) : null;
                        Print(parts[0] == "sound"
                            ? await engine.TriggerSharedSoundAsync(new(Guid.NewGuid(), origin, parts[4],
                                double.Parse(parts[5], CultureInfo.InvariantCulture), radius))
                            : await engine.TriggerSharedVisualEffectAsync(new(Guid.NewGuid(), origin, parts[4],
                                int.Parse(parts[5], CultureInfo.InvariantCulture), radius)));
                        break;
                    case "action" when parts.Length is 4 or 5:
                        var performer = await Player(parts[1]);
                        Print(await engine.TriggerPlayerActionPresentationAsync(new(Guid.NewGuid(), performer.SessionId,
                            performer.MovementEpoch, parts[2], int.Parse(parts[3], CultureInfo.InvariantCulture),
                            parts.Length == 5 ? double.Parse(parts[4], CultureInfo.InvariantCulture) : null)));
                        break;
                    case "flags" when parts.Length == 2:
                        var flagTarget = ParseFlagTarget(parts[1]);
                        var flagWorld = (await engine.InspectAsync()).World;
                        Print(flagTarget.PlayerId is long ownerId
                            ? flagWorld.Players.FirstOrDefault(p => p.Id == ownerId)?.PersonalFlags
                                ?? throw new ArgumentException("Unknown player.")
                            : flagWorld.TeamFlags);
                        break;
                    case "set-flag" when parts.Length == 6:
                        Print(await engine.SetWorldFlagAsync(new(ParseFlagTarget(parts[1]), parts[2], parts[3],
                            long.Parse(parts[4], CultureInfo.InvariantCulture), parts[5])));
                        break;
                    case "clear-flag" when parts.Length == 5:
                        Print(await engine.ClearWorldFlagAsync(new(ParseFlagTarget(parts[1]), parts[2],
                            long.Parse(parts[3], CultureInfo.InvariantCulture), parts[4])));
                        break;
                    case "activity" when parts.Length == 2:
                        long activityId = long.Parse(parts[1], CultureInfo.InvariantCulture);
                        var activityPlayer = (await engine.InspectAsync()).World.Players.FirstOrDefault(p => p.Id == activityId)
                            ?? throw new ArgumentException("Unknown player.");
                        Print(activityPlayer.Activity);
                        break;
                    case "add-stat" when parts.Length == 6:
                        Print(await engine.IncrementStatAsync(new(long.Parse(parts[1], CultureInfo.InvariantCulture),
                            Enum.Parse<PlayerStat>(parts[2], true), long.Parse(parts[3], CultureInfo.InvariantCulture),
                            long.Parse(parts[4], CultureInfo.InvariantCulture), parts[5])));
                        break;
                    case "record-entry" when parts.Length == 8:
                        Print(await engine.RecordCollectionEntryAsync(new(long.Parse(parts[1], CultureInfo.InvariantCulture),
                            Enum.Parse<CollectionKind>(parts[2], true), parts[3], long.Parse(parts[4], CultureInfo.InvariantCulture),
                            Enum.Parse<ItemQuality>(parts[5], true), long.Parse(parts[6], CultureInfo.InvariantCulture), parts[7])));
                        break;
                    case "professions" when parts.Length == 3:
                        var actorId = (await Player(parts[1])).PlayerId;
                        var professionPlayer = (await engine.InspectAsync()).World.Players.Single(p => p.Id == actorId);
                        var professionSkill = Enum.Parse<SkillKind>(parts[2], true);
                        Print(new { Skill = professionPlayer.Skills[professionSkill], State = professionPlayer.Professions[professionSkill],
                            Branches = Professions.All.Where(d => d.Skill == professionSkill) });
                        break;
                    case "choose-profession" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new ChooseProfession(Session(parts[1]), Enum.Parse<SkillKind>(parts[2], true),
                            parts[3], long.Parse(parts[4], CultureInfo.InvariantCulture))));
                        break;
                    case "reset-profession" when parts.Length == 4:
                        Print(await engine.ExecuteAsync(new ResetProfession(Session(parts[1]), Enum.Parse<SkillKind>(parts[2], true),
                            long.Parse(parts[3], CultureInfo.InvariantCulture))));
                        break;
                    case "skills" when parts.Length == 2:
                        long skillPlayerId = long.Parse(parts[1], CultureInfo.InvariantCulture);
                        var skillPlayer = (await engine.InspectAsync()).World.Players.FirstOrDefault(p => p.Id == skillPlayerId)
                            ?? throw new ArgumentException("Unknown player.");
                        Print(skillPlayer.Skills);
                        break;
                    case "grant-xp" when parts.Length == 6:
                        Print(await engine.GrantSkillExperienceAsync(new(long.Parse(parts[1], CultureInfo.InvariantCulture),
                            Enum.Parse<SkillKind>(parts[2], true), int.Parse(parts[3], CultureInfo.InvariantCulture),
                            long.Parse(parts[4], CultureInfo.InvariantCulture), parts[5])));
                        break;
                    case "recipes" when parts.Length == 2:
                        var crafter = await Player(parts[1]);
                        var craftWorld = (await engine.InspectAsync()).World;
                        var craftDefinitions = craftWorld.Entities!.ItemDefinitions.ToDictionary(d => d.Id);
                        Print(new { craftWorld.Players.Single(p => p.Id == crafter.PlayerId).KnownRecipes,
                            Available = CraftingRecipes.All.Where(r => CraftingRecipes.Find(r.Id, craftDefinitions) is not null) });
                        break;
                    case "learn-recipe" when parts.Length == 4:
                        Print(await engine.LearnRecipeAsync(new(long.Parse(parts[1], CultureInfo.InvariantCulture), parts[2], parts[3])));
                        break;
                    case "craft" when parts.Length == 5:
                        Print(await engine.ExecuteAsync(new CraftItem(Session(parts[1]), parts[2],
                            int.Parse(parts[3], CultureInfo.InvariantCulture), long.Parse(parts[4], CultureInfo.InvariantCulture))));
                        break;
                    case "gear" when parts.Length == 2:
                        var wearer = await Player(parts[1]);
                        var gearWorld = (await engine.InspectAsync()).World;
                        var gearBag = gearWorld.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(wearer.PlayerId));
                        Print(new { gearWorld.Players.Single(p => p.Id == wearer.PlayerId).Equipment, gearBag.ActiveSlot, gearBag.Version });
                        break;
                    case "equip" or "unequip" when parts.Length == 5:
                        var gearSession = Session(parts[1]);
                        int bagSlot = int.Parse(parts[2], CultureInfo.InvariantCulture);
                        var gearSlot = Enum.Parse<EquipmentSlot>(parts[3], true);
                        long gearVersion = long.Parse(parts[4], CultureInfo.InvariantCulture);
                        Print(parts[0] == "equip"
                            ? await engine.ExecuteAsync(new EquipItem(gearSession, bagSlot, gearSlot, gearVersion))
                            : await engine.ExecuteAsync(new UnequipItem(gearSession, gearSlot, bagSlot, gearVersion)));
                        break;
                    case "hold" when parts.Length == 4:
                        Print(await engine.ExecuteAsync(new SelectActiveItem(Session(parts[1]),
                            parts[2] == "none" ? null : int.Parse(parts[2], CultureInfo.InvariantCulture),
                            long.Parse(parts[3], CultureInfo.InvariantCulture))));
                        break;
                    case "attributes" when parts.Length is 5 or 7:
                        Print(await engine.ChangeItemAttributesAsync(new(parts[1], int.Parse(parts[2], CultureInfo.InvariantCulture),
                            long.Parse(parts[3], CultureInfo.InvariantCulture), Enum.Parse<ItemQuality>(parts[4], true),
                            parts.Length == 7 ? int.Parse(parts[5], CultureInfo.InvariantCulture) : null,
                            parts.Length == 7 ? int.Parse(parts[6], CultureInfo.InvariantCulture) : null)));
                        break;
                    case "buffs" when parts.Length == 2:
                        var buffOwner = await Player(parts[1]);
                        Print(new { buffOwner.PlayerId, buffOwner.BuffVersion, buffOwner.Buffs });
                        break;
                    case "buff-apply" or "buff-refresh" when parts.Length == 7:
                        var buffSession = Session(parts[1]);
                        int strength = int.Parse(parts[3], CultureInfo.InvariantCulture);
                        int duration = int.Parse(parts[4], CultureInfo.InvariantCulture);
                        long buffVersion = long.Parse(parts[5], CultureInfo.InvariantCulture);
                        Print(parts[0] == "buff-apply"
                            ? await engine.ApplyBuffAsync(new(buffSession, parts[2], strength, duration, parts[6], buffVersion))
                            : await engine.RefreshBuffAsync(new(buffSession, parts[2], strength, duration, parts[6], buffVersion)));
                        break;
                    case "buff-remove" when parts.Length == 5:
                        Print(await engine.RemoveBuffAsync(new(Session(parts[1]), parts[2], parts[4],
                            long.Parse(parts[3], CultureInfo.InvariantCulture))));
                        break;
                    case "vitals" when parts.Length == 2:
                        var subject = await Player(parts[1]);
                        var record = (await engine.InspectAsync()).World.Players.Single(p => p.Id == subject.PlayerId);
                        var vitals = record.Vitals!;
                        Print(new { subject.PlayerId, vitals.Health, vitals.MaxHealth, vitals.Stamina,
                            vitals.MaxStamina, vitals.Exhausted, vitals.Version, record.Passout });
                        break;
                    case "passout" when parts.Length == 4:
                        Print(await engine.ResolvePassoutAsync(new((await Player(parts[1])).PlayerId,
                            long.Parse(parts[2], CultureInfo.InvariantCulture), long.Parse(parts[3], CultureInfo.InvariantCulture))));
                        break;
                    case "rescue" when parts.Length == 3:
                        Print(await engine.RescuePlayerAsync(new(long.Parse(parts[1], CultureInfo.InvariantCulture), Guid.Parse(parts[2]))));
                        break;
                    case "damage" or "heal" or "stamina" when parts.Length == 5:
                        var affected = await Player(parts[1]);
                        long expectedVitals = long.Parse(parts[3], CultureInfo.InvariantCulture);
                        if (parts[0] == "stamina")
                        {
                            decimal delta = decimal.Parse(parts[2], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                                CultureInfo.InvariantCulture);
                            Print(await engine.ChangeStaminaAsync(new(affected.PlayerId, delta, expectedVitals, parts[4])));
                        }
                        else
                        {
                            int amount = int.Parse(parts[2], CultureInfo.InvariantCulture);
                            Print(parts[0] == "damage"
                                ? await engine.ApplyDamageAsync(new(affected.PlayerId, amount, expectedVitals, parts[4]))
                                : await engine.ApplyHealingAsync(new(affected.PlayerId, amount, expectedVitals, parts[4])));
                        }
                        break;
                    case "status": Print(await engine.InspectAsync()); break;
                    case "drops": Print((await engine.InspectAsync()).World.Entities!.Drops); break;
                    case "drop" when parts.Length == 4:
                        var dropper = await Player(parts[1]);
                        var dropBag = (await engine.InspectAsync()).World.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(dropper.PlayerId));
                        Print(await engine.ExecuteAsync(new DropItems(dropper.SessionId, int.Parse(parts[2], CultureInfo.InvariantCulture),
                            int.Parse(parts[3], CultureInfo.InvariantCulture), dropBag.Version)));
                        break;
                    case "claim" or "release" when parts.Length == 3:
                        var claimDrop = (await engine.InspectAsync()).World.Entities!.Drops.FirstOrDefault(d => d.Id == parts[2])
                            ?? throw new ArgumentException("Unknown drop.");
                        Print(await engine.ExecuteAsync(new SetDropClaim(Session(parts[1]), claimDrop.Id, claimDrop.Version, parts[0] == "claim")));
                        break;
                    case "move-drop" when parts.Length == 5:
                        Print(await engine.MoveWorldDropAsync(new(parts[1], Point(parts[2], parts[3]),
                            long.Parse(parts[4], CultureInfo.InvariantCulture))));
                        break;
                    case "chest-color" when parts.Length == 4:
                        var painter = Session(parts[1]);
                        var paintView = await engine.InspectAsync();
                        var painted = paintView.World.Entities!.Chests.FirstOrDefault(c => c.Id == parts[2])
                            ?? throw new ArgumentException("Unknown chest.");
                        var paintLease = paintView.ChestAccess.FirstOrDefault(l => l.SessionId == painter && l.ChestId == painted.Id);
                        int? rgb = null;
                        if (parts[3] != "default")
                        {
                            if (parts[3].Length != 6 || !int.TryParse(parts[3], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int color))
                                throw new ArgumentException("Use RRGGBB or default.");
                            rgb = color;
                        }
                        Print(await engine.ExecuteAsync(new ChangeChestAppearance(painter, painted.Id, rgb, painted.Version, paintLease?.LeaseId)));
                        break;
                    case "cleanup-drop" when parts.Length == 3:
                        Print(await engine.CleanupDropAsync(new CleanupDrop(parts[1], long.Parse(parts[2], CultureInfo.InvariantCulture))));
                        break;
                    case "pickup" when parts.Length == 5:
                        var picker = await Player(parts[1]);
                        var pickupWorld = (await engine.InspectAsync()).World.Entities!;
                        var drop = pickupWorld.Drops.FirstOrDefault(d => d.Id == parts[2]) ?? throw new ArgumentException("Unknown drop.");
                        var pickupBag = pickupWorld.Inventories.Single(i => i.Id == InventoryModel.BackpackId(picker.PlayerId));
                        Print(await engine.ExecuteAsync(new PickUpDrop(picker.SessionId, drop.Id, int.Parse(parts[3], CultureInfo.InvariantCulture),
                            int.Parse(parts[4], CultureInfo.InvariantCulture), drop.Version, pickupBag.Version)));
                        break;
                    case "locations": Print((await engine.InspectAsync()).Locations); break;
                    case "location-create" when parts.Length is 4 or 5:
                        Print(await engine.CreateLocationAsync(new(parts[1], int.Parse(parts[2], CultureInfo.InvariantCulture),
                            int.Parse(parts[3], CultureInfo.InvariantCulture),
                            parts.Length == 5 ? Enum.Parse<WeatherRegion>(parts[4], true) : null)));
                        break;
                    case "location-activate" or "location-deactivate" when parts.Length is 2 or 3:
                        Guid? instance = parts.Length == 3 ? Guid.Parse(parts[2]) : null;
                        Print(parts[0] == "location-activate"
                            ? await engine.ActivateLocationAsync(new(parts[1], instance))
                            : await engine.DeactivateLocationAsync(new(parts[1], instance)));
                        break;
                    case "location-remove" when parts.Length == 3:
                        Print(await engine.RetireLocationAsync(new(parts[1], Guid.Parse(parts[2]))));
                        break;
                    case "locks":
                        Print((await engine.InspectAsync()).ResourceLocks);
                        break;
                    case "lock" when parts.Length == 4:
                        Print(await engine.AcquireResourceLockAsync(new(Session(parts[1]),
                            new(Enum.Parse<ResourceKind>(parts[2], true), parts[3]))));
                        break;
                    case "unlock" when parts.Length == 5:
                        Print(await engine.ReleaseResourceLockAsync(new(Session(parts[1]),
                            new(Enum.Parse<ResourceKind>(parts[2], true), parts[3]), Guid.Parse(parts[4]))));
                        break;
                    case "objects": Print((await engine.InspectAsync()).World.Entities!.Objects); break;
                    case "object-place" when parts.Length == 5:
                    case "object-remove" when parts.Length == 4:
                        var actor = await Player(parts[1]);
                        var entities = (await engine.InspectAsync()).World.Entities!;
                        var bag = entities.Inventories.Single(i => i.Id == InventoryModel.BackpackId(actor.PlayerId));
                        if (parts[0] == "object-place")
                            Print(await engine.ExecuteAsync(new PlaceObject(actor.SessionId, int.Parse(parts[2], CultureInfo.InvariantCulture),
                                Point(parts[3], parts[4]), bag.Version)));
                        else
                        {
                            var obj = entities.Objects.FirstOrDefault(o => o.Id == parts[2]) ?? throw new ArgumentException("Unknown object.");
                            Print(await engine.ExecuteAsync(new RemoveObject(actor.SessionId, obj.Id, int.Parse(parts[3], CultureInfo.InvariantCulture),
                                obj.Version, bag.Version)));
                        }
                        break;
                    case "chests": Print((await engine.InspectAsync()).World.Entities!.Chests); break;
                    case "chest-place" when parts.Length == 5:
                        var placer = await Player(parts[1]);
                        var placingBackpack = (await engine.InspectAsync()).World.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(placer.PlayerId));
                        Print(await engine.ExecuteAsync(new PlaceChest(placer.SessionId, int.Parse(parts[2], CultureInfo.InvariantCulture),
                            Point(parts[3], parts[4]), placingBackpack.Version)));
                        break;
                    case "chest-move" when parts.Length == 5:
                        var movingChest = (await engine.InspectAsync()).World.Entities!.Chests.FirstOrDefault(c => c.Id == parts[2])
                            ?? throw new ArgumentException("Unknown chest.");
                        Print(await engine.ExecuteAsync(new MoveChest(Session(parts[1]), movingChest.Id, Point(parts[3], parts[4]), movingChest.Version)));
                        break;
                    case "chest-remove" when parts.Length == 4:
                        var remover = await Player(parts[1]);
                        var removalState = await engine.InspectAsync();
                        var removingChest = removalState.World.Entities!.Chests.FirstOrDefault(c => c.Id == parts[2])
                            ?? throw new ArgumentException("Unknown chest.");
                        Print(await engine.ExecuteAsync(new RemoveChest(remover.SessionId, removingChest.Id, int.Parse(parts[3], CultureInfo.InvariantCulture),
                            removingChest.Version, removalState.World.Entities.Inventories.Single(i => i.Id == removingChest.InventoryId).Version,
                            removalState.World.Entities.Inventories.Single(i => i.Id == InventoryModel.BackpackId(remover.PlayerId)).Version)));
                        break;
                    case "inventory" when parts.Length == 2:
                        var holder = await Player(parts[1]);
                        var state = await engine.InspectAsync();
                        var heldChest = state.ChestAccess.FirstOrDefault(l => l.SessionId == holder.SessionId);
                        string? chestInventory = heldChest is null ? null
                            : state.World.Entities!.Chests.Single(c => c.Id == heldChest.ChestId).InventoryId;
                        Print(state.World.Entities!.Inventories.Where(i => i.Id == InventoryModel.BackpackId(holder.PlayerId) || i.Id == chestInventory));
                        break;
                    case "chest-open" when parts.Length == 3:
                        Print(await engine.ExecuteAsync(new OpenChest(Session(parts[1]), parts[2]))); break;
                    case "chest-close" when parts.Length == 3:
                        var lease = (await engine.InspectAsync()).ChestAccess.FirstOrDefault(l => l.SessionId == Session(parts[1]) && l.ChestId == parts[2]);
                        Print(await engine.ExecuteAsync(new CloseChest(Session(parts[1]), parts[2], lease?.LeaseId ?? Guid.Empty))); break;
                    case "transfer" when parts.Length == 7:
                        var transferState = await engine.InspectAsync();
                        var source = transferState.World.Entities!.Inventories.FirstOrDefault(i => i.Id == parts[2])
                            ?? throw new ArgumentException("Unknown source inventory.");
                        var target = transferState.World.Entities.Inventories.FirstOrDefault(i => i.Id == parts[4])
                            ?? throw new ArgumentException("Unknown target inventory.");
                        var transferLease = transferState.ChestAccess.FirstOrDefault(l => l.SessionId == Session(parts[1]));
                        Print(await engine.ExecuteAsync(new TransferItems(Session(parts[1]), source.Id, int.Parse(parts[3], CultureInfo.InvariantCulture),
                            target.Id, int.Parse(parts[5], CultureInfo.InvariantCulture), int.Parse(parts[6], CultureInfo.InvariantCulture),
                            source.Version, target.Version, transferLease?.LeaseId))); break;
                    case "events":
                        foreach (var ev in await engine.EventsAsync(eventCursor))
                        {
                            Console.WriteLine($"#{ev.Sequence} rev={ev.WorldRevision} {ev.Payload}");
                            eventCursor = ev.Sequence;
                        }
                        break;
                    case "outbox" when parts.Length == 2:
                        foreach (var output in await engine.DrainOutboundAsync(Session(parts[1])))
                            Console.WriteLine($"#{output.Sequence} rev={output.WorldRevision} {output.Payload}");
                        break;
                    case "resize-bag" when parts.Length == 4:
                        Print(await engine.ResizeInventoryAsync(new(long.Parse(parts[1], CultureInfo.InvariantCulture),
                            int.Parse(parts[2], CultureInfo.InvariantCulture), long.Parse(parts[3], CultureInfo.InvariantCulture))));
                        break;
                    case "resize-chest" when parts.Length == 5:
                        Print(await engine.ResizeContainerAsync(new(parts[1], int.Parse(parts[2], CultureInfo.InvariantCulture),
                            long.Parse(parts[3], CultureInfo.InvariantCulture), long.Parse(parts[4], CultureInfo.InvariantCulture))));
                        break;
                    case "sort" when parts.Length == 3:
                        var sorter = Session(parts[1]);
                        var sortView = await engine.InspectAsync();
                        var sortInventory = sortView.World.Entities!.Inventories.FirstOrDefault(i => i.Id == parts[2])
                            ?? throw new ArgumentException("Unknown inventory.");
                        var sortLease = sortView.ChestAccess.FirstOrDefault(l => l.SessionId == sorter);
                        Print(await engine.ExecuteAsync(new SortInventory(sorter, sortInventory.Id, sortInventory.Version, sortLease?.LeaseId)));
                        break;
                    case "item-flows":
                        Print((await engine.InspectAsync()).World.ItemFlows); break;
                    case "grant" or "consume" when parts.Length == 9:
                        var operation = Guid.Parse(parts[1]);
                        int slot = int.Parse(parts[3], CultureInfo.InvariantCulture);
                        var item = new ItemStack(parts[4], int.Parse(parts[5], CultureInfo.InvariantCulture),
                            Enum.Parse<ItemQuality>(parts[6], ignoreCase: true));
                        long version = long.Parse(parts[7], CultureInfo.InvariantCulture);
                        Print(parts[0] == "grant"
                            ? await engine.GrantItemsAsync(new(operation, parts[2], slot, item, version, parts[8]))
                            : await engine.ConsumeItemsAsync(new(operation, parts[2], slot, item, version, parts[8])));
                        break;
                    case "save": Print(await engine.SaveAsync()); break;
                    default: Help(); break;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or KeyNotFoundException or IOException)
            { Console.Error.WriteLine(ex.Message); }
        }
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    finally
    {
        cancellation.Cancel();
        await timer;
    }
    var receipt = await engine.ShutdownAsync();
    Console.WriteLine($"Stopped. Saved revision {receipt.Revision}.");
    return 0;

    Guid Session(string name) => sessions.TryGetValue(name, out var id) ? id : throw new ArgumentException("Unknown session alias.");
    async Task<OnlinePlayer> Player(string name) => (await engine.InspectAsync()).OnlinePlayers.FirstOrDefault(p => p.SessionId == Session(name))
        ?? throw new ArgumentException("Session has no active player.");
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Server failed: {ex.Message}");
    return 1;
}

static FlagTarget ParseFlagTarget(string text) => text == "team" ? FlagTarget.Team
    : FlagTarget.Personal(long.Parse(text, CultureInfo.InvariantCulture));
static Position Point(string x, string y) => new(double.Parse(x, CultureInfo.InvariantCulture), double.Parse(y, CultureInfo.InvariantCulture));
static void Print<T>(T value) => Console.WriteLine(JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
static Partner PartnerId(string value) => Guid.TryParse(value, out var id) ? Partner.Npc(id) : Partner.Player(Num(value));
static int Int(string value) => int.Parse(value, CultureInfo.InvariantCulture);
static long Num(string value) => long.Parse(value, CultureInfo.InvariantCulture);
static void Help() => Console.WriteLine("""
    [Session and administration]
    open <alias> | join <alias> <player> | move <alias> <x> <y> | warp <alias> <location> <x> <y>
    leave <alias> | tick <milliseconds> | status | events | outbox <alias> | save | quit
    resync <alias> <lastRevision>
    permit <player> <Chat,Emote,Construction,Containers|All|None> <ver> | ban <player> <bool> <ver> | chat <alias> <seq> <Team|Location|Private> [recipient] <text> | emote <alias> <seq> <epoch> <cue> | announce <id> <text> | notify <id> <player> <text>

    [Inventories, locations and objects]
    chests | inventory <alias> | chest-open <alias> <chest> | chest-close <alias> <chest>
    transfer <alias> <source inventory> <source slot> <target inventory> <target slot> <quantity>
    chest-place <alias> <source slot> <x> <y> | chest-move <alias> <chest> <x> <y> | chest-remove <alias> <chest> <target slot>
    chest-color <alias> <chest> <RRGGBB|default> | move-drop <drop id> <x> <y> <expected version>
    objects | object-place <alias> <source slot> <x> <y> | object-remove <alias> <object id> <target slot>
    drops | claim <alias> <drop id> | release <alias> <drop id> | cleanup-drop <drop id> <expected version>
    drop <alias> <source slot> <quantity> | pickup <alias> <drop id> <target slot> <quantity>
    resize-bag <player id> <capacity> <inventory version> | resize-chest <chest id> <capacity> <chest version> <inventory version> | sort <alias> <inventory>
    item-flows | grant/consume <operation guid> <inventory> <slot> <item> <quantity> <quality> <expected version> <rule ref>
    locations | location-create <id> <width> <height> [region] | location-activate <id> [instance] | location-deactivate <id> [instance] | location-remove <id> <instance>
    locks | lock <alias> <Rule|Chest|Object|Building> <id> | unlock <alias> <kind> <id> <lease guid>

    [Player, tools and progression]
    vitals <alias> | damage/heal <alias> <amount> <vitals version> <source> | stamina <alias> <signed delta> <vitals version> <source>
    buffs <alias> | buff-apply/buff-refresh <alias> <id> <strength> <steps> <version> <source> | buff-remove <alias> <id> <version> <reason>
    attributes <inventory> <slot> <version> <quality> [level durability]
    gear <alias> | equip/unequip <alias> <bag slot> <equipment slot> <version> | hold <alias> <slot|none> <version>
    recipes <alias> | learn-recipe <player id> <recipe> <source> | craft <alias> <recipe> <count> <bag version>
    foods | eat <alias> <slot> <bag version> <vitals version> <buff version>
    power <alias> | charge <alias> <bag version> <power version> | cancel-charge <alias> <power version>
    refill <alias> <x> <y> <bag version> <power version> <movement epoch>
    skills <player id> | grant-xp <player id> <skill> <amount> <skill version> <source>
    professions <alias> <skill> | choose-profession <alias> <skill> <id> <profession version> | reset-profession <alias> <skill> <profession version>
    activity <player id> | add-stat <player id> <stat> <amount> <version> <source>
    record-entry <player id> <category> <item> <quantity> <quality> <entry version> <source>
    flags <team|player-id> | set-flag <team|player-id> <key> <value> <version> <source> | clear-flag <team|player-id> <key> <version> <source>
    sound <location> <x> <y> <id> <volume> [radius] | effect <location> <x> <y> <id> <duration-ms> [radius] | action <alias> <id> <duration-ms> [radius]

    [Clock and weather]
    weather | set-weather/set-forecast <region> <kind> <current day id> <version> | set-luck <value> <current day id> <version>
    enter-bed <alias> | leave-bed <alias> | ready <alias> <true|false> | ready-check | begin-ready | cancel-ready
    end-day <current day id> | retry-day <transition guid>
    passout <alias> <day id> <vitals version> | rescue <player id> <passout guid>
    mist <day> <revision> <steps> | mist-end <id> | lightning <day> <x> <y> <plantingId> <soilVer>

    [Fields, trees and resources]
    soil | till/use-tool <alias> <x> <y> <bag version> <vitals version> <power version> <movement epoch>
    water/remove-soil <alias> <x> <y> <bag version> <vitals version> <power version> <movement epoch> <soil version>
    seeds | plant/fertilize/harvest <alias> <x> <y> <slot> <bag version> <movement epoch> <soil version>
    remove-crop/remove-fertilizer <alias> <x> <y> <movement epoch> <soil version>
    crop-eaten <location> <x> <y> <day id> <soil version> <planting guid> <source>
    trees | plant-tree <alias> <x> <y> <slot> <bag version> <movement epoch>
    shake-tree <alias> <x> <y> <slot> <bag version> <movement epoch> <tree version>
    chop-tree <alias> <x> <y> <bag version> <vitals version> <power version> <movement epoch> <tree version>
    resources | spread-grass <location> <x> <y> <revision> | debris <location> <x> <y> <Branch|Rock> <revision>
    cut-grass/break-node/dig <alias> <x> <y> <bag version> <vitals version> <power version> <movement epoch> <node version>
    spawn-forage <location> <x> <y> <Forage|ArtifactSpot> <revision>
    collect/search-trash/pan <alias> <x> <y> <slot> <bag version> <movement epoch> <node version or day id>

    [Processing and trade]
    machines | machine-power <alias> <object> <enabled> <object version>
    machine-in/machine-out/machine-cancel <alias> <object> <slot> <bag version> <object version> [batch guid for output/cancel]
    wallet | wallet-mode <Shared|Separate> <version> | currency <player id> <Gold|Voucher> <delta> <version> <source>
    pay <alias> <recipient id> <amount> <version>
    shipping | ship <alias> <source slot> <amount> <bag version> <shipping version> <epoch> <day>
    unship <alias> <entry guid> <target slot> <bag version> <shipping version> <epoch> <day>
    shop | buy/barter <alias> <item> <count> <slot> <bag version> <epoch> <day> <shop version> <wallet version or payment slot>
    sell <alias> <slot> <count> <bag version> <epoch> <wallet version> | expand-bag <alias> <bag version> <epoch> <wallet version>
    tool-upgrade <alias> <slot> <bag version> <epoch> <wallet version> | tool-collect <alias> <order id> <slot> <bag version> <epoch>

    [Housing and animals]
    player-add <id> <name> <home> <bed x y> <revision> | player-style <id> <name> <rgb> <profile version>
    assign-cabin <id> <home> <bed x y> <profile version> | player-delete <id> <beneficiary> <revision>
    buildings | build <alias> <House|Barn|Stable|Pond> <x y> <epoch> <wallet version>
    building-move/building-color/building-upgrade/demolish <alias> <building id> <version> <epoch> [x y | rgb/- | wallet version]
    renovate <alias> <style version> <epoch> <wallet version> | decorate <alias> <wall> <floor> <style version> <epoch>
    furniture-move/gate/fence-repair <alias> <object> <version> <epoch> <x y rotation | open | slot bagVersion>
    link-inventory <chest> <shared chest> <Storage|Fridge> <world revision> | cook <alias> <open fridge> <recipe> <target slot>
    animals | animal-buy/animal-door/animal-hatch <alias> <barn> <version> <epoch> <Hen/Cow walletVer | open | eggSlot bagVer>
    animal-feed/animal-pet/animal-collect/animal-home/animal-sell <alias> <id> <version> <epoch> [slot bagVer | barn barnVer | walletVer]
    animal-move <id> <token> <location> <x y> | animal-birth <parent> <version> <day> | animal-remove <id> <version> <reason>
    adopt <alias> <Cat|Dog> <name> <epoch> | pet-water <alias> <pet id> <version> <epoch> <bag version> <power version>
    assign-horse <stable> <owner or -> <revision> | mount <alias> <horse> <horse version> <mount version> <epoch> | dismount <alias> <horse> <mount version>
    pond-stock/pond-submit/pond-collect/pond-remove <alias> <pond> <version> <epoch> <slot> <bag version> [quantity to submit]

    [Fishing and mines]
    cast <alias> <x y> <bait slot or -> <bag version> <epoch> | reel <alias> <attempt> <slot> <epoch> | fish-cancel <alias> <attempt>
    pot-bait/pot-collect <alias> <pot id> <slot> <version> <bag version> <epoch>
    levels | mine <alias> <floor> <day> <epoch> | level-generate <floor> <day> | level-retire <id> <version> | mine-difficulty <mode> <version>
    mine-switch/ladder/shaft/bridge/mine-reward <alias> <floor id> <version> <epoch> [switch | slot bagVer rulesVer/mineVer]
    monster-add/monster-move <level> <ver> <Wisp/Puff or monster id> <x y> | monster-contact <level> <ver> <monster> <alias> <epoch> <vitals>
    spell <alias> <level> <ver> <epoch> <monster> <Pulse|Star> <vitals>
    forge/unforge <alias> <ring slot> <ore slot> <bag version> <epoch> | recover-item <alias> <cost id> <slot> <bag version> <epoch>

    [Residents, requests and relationships]
    npcs | npc-add <name> <home> <x y> <revision> | npc-home/npc-move <id> <location> <x y> [activity] <version>
    npc-schedule <id> <version> [time location x y activity]... | npc-remove <id> <version> | talk <alias> <npc> <ver> <epoch> | answer <alias> <dialogue> <Greeting|Advice>
    quests | quest-accept <alias> <kind> <day> | order-offer <kind> <day> | order-accept/quest-cancel/quest-submit/quest-claim <alias> <id> <version> [slot bagVer]
    mail | mail-add <id> <player> <key> <day> [item count] | mail-read <alias> <id> | mail-claim <alias> <id> <slot> <bagVer>
    social | friendship <player> <partner> <delta> <bondVer> <source> | gift <alias> <npc> <npcVer> <bondVer> <slot> <bagVer> <epoch>
    player-gift <alias> <recipient> <bondVer> <slot> <bagVer> <epoch> | date/propose <alias> <partner> <bondVer> <epoch> | respond <alias> <id> <bool> | divorce <alias> <bondVer> | adopt-child <alias> <name> <bondVer> <epoch>

    [Community, island and activities]
    community | ferry <bool> <ver> | membership/town-upgrade/bundle/bundle-claim/donate/museum-move/museum-claim <alias> <townVer> <bagVer> <epoch> <walletVer | bundle slot | slot display | from to | slot>
    island | walnut <player> <Beach|Grove|Spring> <ver> | visitors <ver> <day> | island-buy/resort/puzzle/raccoon <alias> <ver> <epoch> <Resort|Workshop | bool | sequence | slot bagVer>
    evaluate <player> <revision> | book/note/mastery/treasure <alias> <slot> <bagVer> <epoch>
    festivals | fair-plan <day> <revision> | fair-start/fair-next/fair-end <id> <ver> | fair-join/fair-ready/fair-enter/fair-claim <alias> <id> <ver> <epoch> [ready | slot bagVer]
    story-start <player> <revision> | story-complete/arcade-end <player> <id> | story-choose/story-skip <alias> <id> [Grower|Angler] | arcade <alias> <epoch> | signal <alias> <run> <round> <color> <slot> <bagVer>
    """);
static async Task RunClock(ServerEngine engine, CancellationToken cancellation)
{
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
    long previous = Stopwatch.GetTimestamp();
    try
    {
        while (await timer.WaitForNextTickAsync(cancellation))
        {
            long now = Stopwatch.GetTimestamp();
            var result = await engine.AdvanceClockAsync(Stopwatch.GetElapsedTime(previous, now));
            if (result.Kind == ResultKind.Rejected) Print(result);
            previous = Stopwatch.GetTimestamp();
        }
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
}
