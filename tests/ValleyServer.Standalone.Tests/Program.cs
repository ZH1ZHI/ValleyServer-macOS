using System.Collections.Immutable;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Threading.Channels;
using ValleyServer.Standalone;

if (args is ["--mine-run"])
{
    await MineSiteTests.Expedition();
    return 0;
}

var tests = new (string Name, Func<Task> Run)[]
{
    ("seasonal forage definitions and inactive generation", SeasonalForageTests.Validate),
    ("seasonal claims, silver stacks and stale input on disk restart", SeasonalForageTests.Quality),
    ("season rollover after a failed save, permanent sites and occupancy", SeasonalForageTests.Rollover),
    ("renewable forage, two collectors, blocked site, failed night retry and stale generation", GatheringTests.Sites),
    ("grouped till, water, removal and stale, hidden, duplicate or unaffordable tools", SoilTests.GroupedTools),
    ("leased chest batches, slot conservation, lock rotation, version races and atomic rollback", InventoryTests.Bulk),
    ("atomic backpack swaps, splits, merges, instance identity, privacy and rollback", BackpackTests.Reorder),
    ("resync restores a private gift and a host check before anyone enters bed", ResyncTests.Gift),
    ("resync restores lost sleep votes and completes the day once", ResyncTests.Sleep),
    ("resync clears expired invitations and cancelled sleep checks", ResyncTests.Cleanup),
    ("two clients, 112 days, six engine launches and durable season boundaries", ContractTests.CrossYear),
    ("compiled event types match catalog and all roadmap stage assignments", ContractTests.Catalog),
    ("missing historical fields migrate; current permissions must be explicit", ContractTests.Migration),
    ("host permissions, lease revocation, eviction and durable bans", AdministrationTests.Access),
    ("chat routing, transient emotes, announcements and private notifications", AdministrationTests.Messages),
    ("per-viewer baselines, gifts, shared and private inventory changes", AdministrationTests.Projection),
    ("migration, resync, operation identity and shutdown retry", AdministrationTests.Lifecycle),
    ("persistent farm mist and validated storm impact", WorldEventTests.Weather),
    ("committed overnight result, repeatable draw and failed save", WorldEventTests.Night),
    ("story skip, offline completion, durable flags and attachment", StoryTests.Story),
    ("authoritative arcade signals, timing and unique prize", StoryTests.Arcade),
    ("fair consent, location, spectator and disconnect barrier", FestivalTests.Readiness),
    ("fair scoring and single payment across restart", FestivalTests.Restore),
    ("fair ends only when the next day commits", FestivalTests.Retry),
    ("personal mastery, guide power, treasure and post-reload replay", DiscoveryTests.Progress),
    ("server-verified perfection including offline players and failed overnight commit", DiscoveryTests.Evaluation),
    ("island visitor schedule, closure and failed day retry", IslandTests.Visitors),
    ("walnut sources, puzzle and durable workshop requests", IslandTests.Requests),
    ("standard scroll, next-day invitation and individual reading", RestorationTests.Scroll),
    ("standard deposits, shared slot race, quality, thresholds and restart", RestorationTests.Contributions),
    ("vault threshold, shared charge race, overnight bus repair and restart", RestorationTests.Vault),
    ("boat invitation, three repairs, split payment, race, overnight and reload", RestorationTests.Boat),
    ("two players complete all 30 bundles, bus and boat with four committed nights", RestorationTests.Journey),
    ("community contributions and route gating", CommunityTests.Restoration),
    ("mutually exclusive township routes and concurrent project payment", CommunityTests.Membership),
    ("museum layouts, item ledger and durable reward", CommunityTests.Museum),
    ("consensual player gift, failed capacity, stale data, leave and response replay", SocialTests.Gifts),
    ("NPC social limits, wedding retry, child growth, divorce and references", SocialTests.Family),
    ("mutual consent, refusal, shared marriage and offline divorce after restart", SocialTests.Couple),
    ("delivery, cancellation, expiration and claim ledger", ObjectiveTests.Personal),
    ("cross-player order, counter replay protection and reward contention", ObjectiveTests.Team),
    ("task boards, private progress, shared turn-ins, replay and space", ObjectiveTests.Boards),
    ("offline objectives, mail delivery rollback and restart", ObjectiveTests.Offline),
    ("mail idempotency, privacy, read and attachment retries", ObjectiveTests.Mail),
    ("paid parcels for offline farmers, index stability and durable one-time claim", ObjectiveTests.Parcels),
    ("NPC schedules, interrupted dialogue, persistence, home and removal", ResidentTests.Schedule),
    ("dialogue ownership, one outcome per day and timeout", ResidentTests.Dialogue),
    ("bus driver, counter range, route, hours and funds", PassengerTests.BusRules),
    ("bus shared fare race, passenger isolation, reload and free return", PassengerTests.BusRace),
    ("ferry shop access, price and repair requirement", FerryTests.Schedule),
    ("ferry separate wallets, double send and return after restart", FerryTests.Separate),
    ("starter sword ownership, selected weapon, final hit rollback and restart", MineSiteTests.Sword),
    ("mine copper and coal, craft a furnace and smelt a bar", MineSiteTests.OreToBar),
    ("veins, tool ownership, item credit, shared pickup and next-day renewal", MineSiteTests.Mining),
    ("mine enemies, contact strength, respawn, shared loot and rare crops", MineSiteTests.Enemies),
    ("all mine floors, durable shaft depth and generated dungeon isolation", MineSiteTests.DeepMines),
    ("mine floor reach, player and target health, cooldowns and stale sessions", MineSiteTests.Contact),
    ("atomic mine rescue and no duplicate fee on restart", MineSiteTests.Rescue),
    ("mine pursuit, protected entrances, shared target and loot at the last position", MineSiteTests.Pursuit),
    ("mine trails avoid gaps and ladders, break ties consistently and reset on empty", MineSiteTests.Trail),
    ("mine damage, rescue after same-day restore and new day", MineSiteTests.Resume),
    ("ore and combat experience exactly once across simultaneous final hits and disk reload", MineSiteTests.Rewards),
    ("per-player deepest floor, drop capacity rollback and retries", MineSiteTests.Progress),
    ("two magic orbs, one defeat, one ladder and one reward", EncounterTests.Competition),
    ("contact cooldown, old floor input and orb cancellation", EncounterTests.Contact),
    ("bounded secondary creature effect, passout and evacuation", EncounterTests.Pulse),
    ("forging, effect activation, unforge and material rollback", TrinketTests.Ring),
    ("mine loss, restart, rescue, owner check and recovery audit", TrinketTests.Recovery),
    ("dungeon switches, shaft landing, bridge, elevator and one-time rewards", DungeonTests.Progress),
    ("dungeon seed, membership, stale instances and overnight cleanup", DungeonTests.Instances),
    ("transient cave, durable progress and restart without dangling rooms", DungeonTests.Persistence),
    ("server bite window, rod wear, bait, treasure, catch race", FishingTests.Cast),
    ("cast cancellation, stale inventory and scene changes", FishingTests.Interruption),
    ("trap overnight and cross-player harvest after restart", FishingTests.Pot),
    ("pond species, partial targets, growth, failed save and duplicate collection", PondTests.Growth),
    ("pond upgrades, stock retrieval, demolition and persisted produce", PondTests.Recovery),
    ("adoption, watering can charge and offline friendship settlement", CompanionTests.Pet),
    ("horse binding, mount replay, follow, passout and durable location", CompanionTests.Horse),
    ("livestock feeding, aging, hatch, collection and sale", LivestockTests.Farm),
    ("barn doors, movement, capacity, home transfer, birth and removal", LivestockTests.Housing),
    ("animal overnight retry, stale positions and restart", LivestockTests.Recovery),
    ("shared chest persistence, cross-endpoint leases and retained contents", KitchenTests.Shared),
    ("fridge and backpack cooking transaction with food effects", KitchenTests.Cooking),
    ("shared endpoint and kitchen restrictions", KitchenTests.InvalidLinks),
    ("renovation, owner decoration, furniture occupancy and rotation", FurnishingTests.Room),
    ("gate access, daily wear, retry and repair", FurnishingTests.Gate),
    ("intermediate closed barriers, open gates and grazing a corner", FurnishingTests.Crossings),
    ("building site reservation, conflict, project retry and version guards", BuildingTests.Construction),
    ("construction across disk restart and durable upgrade", BuildingTests.Persistence),
    ("room entry, leases, occupancy, cabin and demolition safety", BuildingTests.Interior),
    ("host roster, profile edits, beds and join identity", RosterTests.Profiles),
    ("online retirement, inheritance, claim release and history", RosterTests.Retirement),
    ("retirement refuses pending sales and insufficient recipient space", RosterTests.Blockers),
    ("upgrade escrow, offline restart, duplicate instance and collection", ToolUpgradeTests.Escrow),
    ("upgrade completion waits for durable day", ToolUpgradeTests.Retry),
    ("shop buy, sell and backpack service", ShopTests.Trade),
    ("last daily offer race and durable restock", ShopTests.Competition),
    ("voucher payments, barter, ledger and shop migration", ShopTests.Barter),
    ("shipping deposit, ownership, reversal and quality", ShippingTests.Deposit),
    ("settlement, offline delivery, losses and save retry", ShippingTests.Settlement),
    ("reserve credits and charge manual rescue once", ShippingTests.LossAndBounds),
    ("v32 pending shipments, receipt and no restart replay", ShippingTests.Persistence),
    ("plant to harvest, machine and shipping revenue", ShippingTests.FarmLoop),
    ("wallet modes, personal vouchers, offline and competing transfers", WalletTests.Modes),
    ("wallet bounds, conservation and validation", WalletTests.Limits),
    ("v31 wallet migration and join state", WalletTests.Migration),
    ("processing, progress, output and collection race", MachineTests.Cycle),
    ("machine power, locks, cancellation and refund", MachineTests.Cancel),
    ("v30 upgrade and durable machine deadlines", MachineTests.Persistence),
    ("forage spawn, capacity and collection race", GatheringTests.Forage),
    ("artifact spot digging and pickup drop", GatheringTests.Artifact),
    ("personal daily searches, save failure and reset", GatheringTests.Daily),
    ("v29 gathering migration and durable search validation", GatheringTests.Migration),
    ("grass growth, blocking, save failure and retry", TerrainTests.Growth),
    ("grass cutting and debris depletion share tool costs", TerrainTests.Cut),
    ("v28 terrain migration, winter and persistence", TerrainTests.Persistence),
    ("tree planting race, seed and tile occupancy", TreeTests.Guards),
    ("fruit growth, save retry, harvest and collection", TreeTests.Fruit),
    ("inactive orchard and fruit season", TreeTests.Season),
    ("oak shake, charged chopping and drop capacity", TreeTests.Chop),
    ("v27 tree migration, persistence and validation", TreeTests.Persistence),
    ("legacy produce collisions and v26 giant rule upgrade", CropTests.Legacy),
    ("giant crop overlap, retry, validation and atomic harvest", GiantCropTests.Square),
    ("seasonal withering and manual crop removal", HarvestTests.Withering),
    ("multi-season crop and fertilizer expiry", HarvestTests.CrossSeason),
    ("single harvest, quality, atomic grant and collection", HarvestTests.Single),
    ("harvest overflow and repeated bean regrowth", HarvestTests.Regrowth),
    ("crop damage identity, replanting and persistence", CropTests.Damage),
    ("planting guards and seed consumption", CropTests.Plant),
    ("field batches, split stacks, rollback, harvest race and quest credit", CropTests.Field),
    ("planting race and seasonal gates", CropTests.Race),
    ("upgrading a farm preserves unfinished legacy batches", WorkshopTests.Legacy),
    ("flavored preserves, prices, overnight timers and restart", WorkshopTests.Flavors),
    ("artisan goods can fill exactly the matching community center slots", RestorationTests.ArtisanOfferings),
    ("furnace fuel, metal tiers, quartz, replay and timing", WorkshopTests.Furnace),
    ("livestock processing, seed maker, kiln and keg", WorkshopTests.Processing),
    ("workshop crafting requirements and receipt", WorkshopTests.Craft),
    ("animal products, winter, missing tools, collector races and invalid saves", HusbandryTests.Conflicts),
    ("animal tool selection, range, inventory space and replay", HusbandryTests.ActiveTools),
    ("ground produce, stall spacing, quality and pickup reach", HusbandryTests.Ground),
    ("scythe ownership, atomic strokes, restart and contested removal", HusbandryTests.Scythe),
    ("grass starter purchase, placement, shared space and growth", HusbandryTests.Starter),
    ("pasture herd, reserved tiles, fair exits and bounded walking", HusbandryTests.Traffic),
    ("pasture route, shared grass, stale movement and restart", HusbandryTests.Pasture),
    ("ranch door, weather, obstructions, traffic and evening return", HusbandryTests.Return),
    ("outdoor care, indoor eggs and prepaid hay", HusbandryTests.OutdoorCare),
    ("shared troughs, distance, duplicate portions and restart through dawn", HusbandryTests.Troughs),
    ("one coop egg across restart, 9000 game minutes, visitor hatch and owner naming", HusbandryTests.Incubation),
    ("coop tier, distance, item, inventory and concurrent incubation guards", HusbandryTests.IncubationGuards),
    ("a full coop holds its duck egg until an occupied stall is released", HusbandryTests.FullCoop),
    ("all five coop eggs across a failed save and year rollover", HusbandryTests.EggSaveRetry),
    ("one paid egg cannot fund a second hatch, an earlier birth or a different owner", HusbandryTests.EggHistory),
    ("owner reproduction settings and one birth across failed saves and rejoin", HusbandryTests.Reproduction),
    ("livestock birth capacity, species, timing, unique identity and validation", HusbandryTests.BirthLimits),
    ("ranch species, tiers, prices and capacity", HusbandryTests.Purchases),
    ("named livestock, invalid saves, final stall contention and restart", HusbandryTests.NamesAndCapacity),
    ("livestock feeding, maturity, tools, harvest, cooldown and replay", HusbandryTests.Products),
    ("ranch construction, multi-stack costs, upgrades and restart", RanchTests.Construction),
    ("carpenter well, two nights, refill reach, relocation and demolition", RanchTests.Well),
    ("seasonal, forage, island and perennial seeds through harvest and restart", SpecialCropTests.Grow),
    ("foraging level, quality, recipe costs and replay", SpecialCropTests.WildSeeds),
    ("desert stock, festival date and spring or summer traveling sales", SpecialCropTests.Sources),
    ("shared tappers, season pause, syrup timing and restart", OrchardTests.Tapping),
    ("bee house winter pause, restart, stale claims and full backpack", WorkshopTests.Bees),
    ("rods share storm charge, exclude rain and retry atomically", WorkshopTests.Rods),
    ("outdoor recipes, minimum skills, materials, input and location", WorkshopTests.OutdoorRecipes),
    ("workshop recovery, busy machine rejection and original return item", WorkshopTests.MoveMachines),
    ("wild tree seeds, tapper crafting and material supply", OrchardTests.TreeMaterials),
    ("orchard calendar, shared harvest, three-fruit cap and restart", OrchardTests.Fruit),
    ("orchard growth stops when a crop occupies the ring", OrchardTests.Clearance),
    ("market seed seasons, second-year stock and vendor restrictions", MarketCropTests.Offers),
    ("scythe maturity, tool check, simultaneous claims and durable quality", MarketCropTests.ScytheRace),
    ("market crops, stage timing, regrowth, yield, resale and harvest replay", MarketCropTests.Seasons),
    ("fertilizer grades, midway changes, invalid counts, restart and regrowth reset", MarketCropTests.Quality),
    ("closing moisture, fertilizer and crop stages", CropTests.Growth),
    ("retention and failed maturity save", CropTests.Retry),
    ("v25 crop migration, persistence and validation", CropTests.Persistence),
    ("fertilizer consumption, selection and manual removal", FertilizerTests.Apply),
    ("fertilizer guards and multiplayer race", FertilizerTests.Race),
    ("remove soil, occupancy and re-till versions", FertilizerTests.Clear),
    ("retention, seasonal expiry and commit retry", FertilizerTests.Season),
    ("v24 soil migration, flow validation and persistence", FertilizerTests.Persistence),
    ("till and charged watering share tool settlement", SoilTests.Tools),
    ("soil occupancy, concurrent tilling and atomic rejection", SoilTests.Guards),
    ("insufficient watering resources preserve soil and inventory", SoilTests.Costs),
    ("winter dawn batches soil changes for large fields", SoilTests.Winter),
    ("regional rain and forecast isolation", SoilTests.Weather),
    ("soil overnight draft, failed save and retry", SoilTests.Overnight),
    ("soil file persistence, migration and validation", SoilTests.Persistence),
    ("regional weather and independent host overrides", WeatherTests.Overrides),
    ("seasonal generation and deterministic daily luck", WeatherTests.Generation),
    ("sleep settlement, forecast promotion and morning events", WeatherTests.Morning),
    ("weather commit failure and retry isolation", WeatherTests.Retry),
    ("weather persistence and join baseline", WeatherTests.Persistence),
    ("v21 weather migration and invalid snapshots", WeatherTests.Migration),
    ("sleep quorum, concurrent confirmation and wake", SleepTests.Quorum),
    ("withdraw readiness, leave bed and stale checks", SleepTests.Cancel),
    ("bed range, locks, action guards and charge interruption", SleepTests.Guards),
    ("sleep checks cancel on join, disconnect and reconnect", SleepTests.Membership),
    ("forced day boundary supersedes sleep check", SleepTests.Boundary),
    ("sleep commit failure and retry", SleepTests.Retry),
    ("v20 bed migration, validation and transient readiness", SleepTests.Persistence),
    ("passout interrupts actions and guarded rescue returns home", PassoutTests.Rescue),
    ("exhaustion and sleep participation", PassoutTests.Exhaustion),
    ("forced boundary rescue waits for durable retry", PassoutTests.Retry),
    ("passout migration, validation and offline recovery", PassoutTests.Persistence),
    ("daily settlement, recovery and replicated order", DayTests.EndDay),
    ("automatic clock, season and year boundaries", DayTests.Calendar),
    ("failed day commit, retry and duplicate protection", DayTests.Retry),
    ("day save serialization, disconnect and shutdown", DayTests.Concurrent),
    ("day boundary restart and durable settlement", DayTests.Persistence),
    ("overnight stage failure keeps closing day", DayTests.OvernightFailure),
    ("v19 upgrade and settlement validation", DayTests.Migration),
    ("presentation radius, ordering and remote actor", PresentationTests.Audience),
    ("presentation warp, scene membership and stale actors", PresentationTests.Warp),
    ("presentation validation and dynamic instance guard", PresentationTests.Validation),
    ("presentation retry window, phase and reconnect", PresentationTests.Retries),
    ("presentation queue yields to reliable state", PresentationTests.Backpressure),
    ("presentation signals never persist", PresentationTests.Persistence),
    ("world flag lifecycle, no-ops and replay", WorldFlagTests.Lifecycle),
    ("personal and team flag isolation and replication", WorldFlagTests.Visibility),
    ("world flag races and independent keys", WorldFlagTests.Races),
    ("invalid flag writes and phase guards", WorldFlagTests.Guards),
    ("offline flags, restart and cleared versions", WorldFlagTests.Persistence),
    ("legacy world flag migration and validation", WorldFlagTests.Migration),
    ("stat authority, replay, overflow and isolation", ActivityTests.Stats),
    ("collection discovery, quality, totals and observer events", ActivityTests.Entries),
    ("automatic crafting, meals and tool statistics", ActivityTests.Automatic),
    ("collection validation, overflow rollback and phase", ActivityTests.Rejections),
    ("offline activity, restart and join baseline", ActivityTests.Persistence),
    ("v17 migration and activity validation", ActivityTests.Migration),
    ("profession level gates and branch prerequisites", ProfessionTests.Gates),
    ("profession catalog and all five skill trees", ProfessionTests.Catalog),
    ("profession races, reset events and player isolation", ProfessionTests.Reset),
    ("profession baseline, restart and replay guards", ProfessionTests.Persistence),
    ("v16 migration and invalid profession snapshots", ProfessionTests.Migration),
    ("profession session and world phase guards", ProfessionTests.Guards),
    ("skill threshold and multi-level replication", SkillTests.Levels),
    ("skill isolation, replay and capped awards", SkillTests.Limits),
    ("invalid skill grants and day transition", SkillTests.Rejections),
    ("offline skills, join baseline and restart", SkillTests.Persistence),
    ("legacy skills migration and snapshot validation", SkillTests.Migration),
    ("water consumption, refill race and observer events", ToolChargeTests.Refill),
    ("charged use, insufficient water and empty can", ToolChargeTests.Depletion),
    ("water source validation, power and movement guards", ToolChargeTests.Guards),
    ("water follows an instance through drop, chest and restart", ToolChargeTests.Persistence),
    ("v14 migration and invalid water state", ToolChargeTests.Migration),
    ("direct tool use, exhaustion and replay", ToolTests.Direct),
    ("charge thresholds, cap and release events", ToolTests.Charged),
    ("tool validation and failure rollback", ToolTests.Rejections),
    ("charge cancellation and selection changes", ToolTests.Cancel),
    ("charge isolation, warp, disconnect and day boundary", ToolTests.Lifecycle),
    ("tool durability persists, power resets", ToolTests.Persistence),
    ("meal atomicity, clamping and observer events", FoodTests.Meal),
    ("food buff at full vitals, refresh and expiry", FoodTests.Refresh),
    ("ineffective food, fractional stamina and duplicate requests", FoodTests.Berry),
    ("meal rejection and rollback", FoodTests.Rejections),
    ("food definition validation, v13 migration and restart", FoodTests.Persistence),
    ("recipe learning authority, isolation and replay", CraftingTests.Learning),
    ("batch crafting, split costs, merging and races", CraftingTests.Batch),
    ("craft rollback, exact quality and freed active slot", CraftingTests.Capacity),
    ("v12 upgrade, tool crafting, history validation and restart", CraftingTests.Persistence),
    ("equipment race, exchange and unequip", EquipmentTests.Gear),
    ("instance attributes through sort, drop, pickup and chest", EquipmentTests.Attributes),
    ("active selection, stack movement and consumption", EquipmentTests.Selection),
    ("v11 item migration, ownership validation and join baseline", EquipmentTests.Persistence),
    ("buff refresh and exact expiry replication", BuffTests.Refresh),
    ("buff removal and stale replacement protection", BuffTests.Removal),
    ("buff baselines, session isolation and cleanup", BuffTests.Baselines),
    ("simultaneous buff expiry and clock pause", BuffTests.Boundary),
    ("buff validation and duplicate application", BuffTests.Guards),
    ("damage, healing and replicated settlements", VitalsTests.Health),
    ("fractional stamina costs, exhaustion and recovery", VitalsTests.Stamina),
    ("vitals rejection, version races and phase checks", VitalsTests.Guards),
    ("v10 migration, rejoin and durable vitals", VitalsTests.Persistence),
    ("invalid vitals snapshot rejection", VitalsTests.Validation),
    ("host location lifecycle and stale instance rejection", LocationTests.Host),
    ("location membership, reconnect and baseline ordering", LocationTests.Players),
    ("location retirement protects world references", LocationTests.References),
    ("location migration and runtime reset", LocationTests.Persistence),
    ("resource contention, token fencing and replication", ResourceLockTests.Race),
    ("resource keys, chest integration and join baseline", ResourceLockTests.Containers),
    ("physical object lock protects removal and releases by distance", ResourceLockTests.Objects),
    ("runtime locks, reconnect and shutdown", ResourceLockTests.Cleanup),
    ("day transition and slow-session lock cleanup", ResourceLockTests.Boundaries),
    ("ordinary object lifecycle and replication", ObjectTests.Lifecycle),
    ("sign icon authority, concurrency, clear and recovery", ObjectTests.Signs),
    ("object placement and removal atomic rejection", ObjectTests.Rejections),
    ("shared occupancy and competing refunds", ObjectTests.Races),
    ("v8 migration, object validation and disk recovery", ObjectTests.Persistence),
    ("join race, baseline ordering, duplicate joins", JoinRace),
    ("movement validation and immutable snapshots", Movement),
    ("scene atomicity, epoch and baseline", Warp),
    ("disconnect and reconnect isolation", Reconnect),
    ("closed session history stays bounded and protects recent retries", SessionHistory),
    ("clock pauses, rollover and day boundary", Clock),
    ("save R while world advances, single writer and final shutdown", SaveRace),
    ("storage failure and retry", SaveFailure),
    ("shutdown failure can be retried", ShutdownRetry),
    ("clock budget discards excessive debt", ClockBudget),
    ("disk roundtrip and corrupted generation fallback", Disk),
    ("missing manifest cannot replace an existing world", MissingManifest),
    ("bounded outbound queue closes slow session", Overflow),
    ("capacity and invalid world validation", Validation),
    ("inventory transfer conservation, split, merge and replay", InventoryTests.Transfer),
    ("concurrent inventory requests cannot duplicate items", InventoryTests.TransferRace),
    ("inventory rejected operations are atomic", InventoryTests.Rejections),
    ("chest exclusive leases and stale access", InventoryTests.Leases),
    ("chest access cleanup on movement, warp and disconnect", InventoryTests.Cleanup),
    ("chest access cleanup on overflow and day boundary", InventoryTests.Lifecycle),
    ("inventory snapshot isolation and disk restart", InventoryTests.Persistence),
    ("legacy snapshot migration does not grant items", InventoryTests.Migration),
    ("entity graph validation", InventoryTests.Validation),
    ("tool interaction recovers or pushes a chest under version and lock checks", ChestTests.ToolInteraction),
    ("chest placement consumes exactly one item atomically", ChestTests.Placement),
    ("chest placement rejects invalid and occupied tiles", ChestTests.PlacementRejections),
    ("concurrent placement and replay do not duplicate chests", ChestTests.PlacementRace),
    ("chest move preserves contents and releases old occupancy", ChestTests.Movement),
    ("chest mutation rejects active leases and remote sessions", ChestTests.Access),
    ("empty chest recovery preserves quality and capacity", ChestTests.Removal),
    ("recovery failure preserves entity and inventory", ChestTests.RemovalRejections),
    ("concurrent removal and stale chest versions", ChestTests.RemovalRace),
    ("chest persistence rebuilds occupancy and preserves deletion state", ChestTests.Persistence),
    ("v2 migration preserves contents and handles definition collisions", ChestTests.Migration),
    ("chest metadata validation", ChestTests.Validation),
    ("whole-stack pickup respects visibility and serializes races", DropTests.StackPickup),
    ("drop conservation, partial pickup and event transactions", DropTests.Lifecycle),
    ("drop and pickup rejection atomicity", DropTests.Rejections),
    ("competing pickups and stale replays", DropTests.Races),
    ("drop reach, session and world phase checks", DropTests.Access),
    ("drop capacity, quality and stack limits", DropTests.Limits),
    ("drop persistence, reconnect baseline and migration", DropTests.Persistence),
    ("drop snapshot isolation while saving", DropTests.SaveRace),
    ("backpack resize preserves slots and rejects unsafe truncation", LayoutTests.Backpack),
    ("sort packs stacks, preserves quality and invalidates old commands", LayoutTests.Sorting),
    ("chest layout authority, contention and replication", LayoutTests.Container),
    ("resized chest dismantling, migration and disk restore", LayoutTests.Persistence),
    ("host item flows, audit trail and replication", ItemFlowTests.Lifecycle),
    ("host item flow validation and atomic rejection", ItemFlowTests.Failures),
    ("host item flow retries and competing writes", ItemFlowTests.Retries),
    ("v5 migration, history validation and restart", ItemFlowTests.Persistence),
    ("chest color authority, reset and version race", EntityChangeTests.Color),
    ("drop relocation, reach and claim deadlines", EntityChangeTests.Relocation),
    ("pickup and relocation race", EntityChangeTests.Race),
    ("v7 migration and entity change persistence", EntityChangeTests.Persistence),
    ("drop graph validation", DropTests.Validation),
    ("claim race, access and release", DropTests.Claims),
    ("drop deadlines, pause and remaining quantity", DropTests.Deadlines),
    ("host cleanup and pickup orders", DropTests.Cleanup),
    ("persisted claim deadlines and v4 migration", DropTests.ClaimPersistence)
};
if (args is ["--p1"]) tests = tests.Where(t => t.Run.Method.Name == nameof(RestorationTests.ArtisanOfferings) || t.Run.Method.DeclaringType == typeof(MineSiteTests) || t.Run.Method.DeclaringType == typeof(WorkshopTests) || t.Run.Method.DeclaringType == typeof(HusbandryTests) || t.Run.Method.DeclaringType == typeof(RanchTests) || t.Run.Method.DeclaringType == typeof(OrchardTests) ||
    t.Run.Method.DeclaringType == typeof(SpecialCropTests) || t.Run.Method.DeclaringType == typeof(MarketCropTests)).ToArray();
if (args is ["--objectives"]) tests = tests.Where(t => t.Run.Method.DeclaringType == typeof(ObjectiveTests)).ToArray();
if (args is ["--restoration"]) tests = tests.Where(t => t.Run.Method.DeclaringType == typeof(RestorationTests)).ToArray();
if (tests.Length == 0) throw new InvalidOperationException("No tests selected.");
int failed = 0;
foreach (var test in tests)
{
    try { await test.Run().WaitAsync(TimeSpan.FromSeconds(15)); Console.WriteLine($"PASS {test.Name}"); }
    catch (Exception ex) { failed++; Console.Error.WriteLine($"FAIL {test.Name}: {ex}"); }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} passed");
return failed == 0 ? 0 : 1;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
static void Equal<T>(T expected, T actual, string message) => Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{message}: expected={expected}, actual={actual}");
static async Task<Guid> Connect(ServerEngine server, long player = 1)
{
    var id = Guid.NewGuid();
    Equal(ResultKind.Applied, (await server.ExecuteAsync(new OpenSession(id))).Kind, "open");
    Equal(ResultKind.Applied, (await server.ExecuteAsync(new JoinPlayer(id, player))).Kind, "join");
    await server.DrainOutboundAsync(id);
    return id;
}
static async Task JoinRace()
{
    await using var server = await ServerEngine.CreateAsync(new MemoryStore());
    Guid a = Guid.NewGuid(), b = Guid.NewGuid();
    await server.ExecuteAsync(new OpenSession(a)); await server.ExecuteAsync(new OpenSession(b));
    var results = await Task.WhenAll(server.ExecuteAsync(new JoinPlayer(a, 1)), server.ExecuteAsync(new JoinPlayer(b, 1)));
    Equal(1, results.Count(r => r.Kind == ResultKind.Applied), "only one claim succeeds");
    Equal(1, results.Count(r => r.Error == ErrorCode.RoleUnavailable), "other claim rejected");
    var view = await server.InspectAsync();
    var winner = view.OnlinePlayers.Single().SessionId;
    Equal(ResultKind.NoChange, (await server.ExecuteAsync(new JoinPlayer(winner, 1))).Kind, "duplicate join");
    await server.ExecuteAsync(new ApplyPlayerMovement(winner, new(4, 4), 2, 0, 0));
    var messages = await server.DrainOutboundAsync(winner);
    Check(messages[0].Payload is AvailablePlayers && messages[1].Payload is JoinBaseline && messages[2].Payload is EventUpdate,
        "baseline precedes delta");
    var baseline = (JoinBaseline)messages[1].Payload;
    Equal(new Position(2, 2), baseline.World.Players.Single(p => p.Id == 1).ResumePosition, "immutable baseline");
    var events = await server.EventsAsync();
    Equal(1, events.Count(e => e.Payload is PlayerJoined), "one join event");
    Check(events.Zip(events.Skip(1)).All(pair => pair.First.Sequence < pair.Second.Sequence), "ordered events");
}
static async Task Movement()
{
    await using var server = await ServerEngine.CreateAsync(new MemoryStore());
    var id = await Connect(server);
    var original = await server.InspectAsync();
    Equal(ErrorCode.InvalidPayload, (await server.ExecuteAsync(new ApplyPlayerMovement(id, new(double.NaN, 2), 0, 0, 0))).Error, "NaN rejected");
    Equal(ResultKind.Applied, (await server.ExecuteAsync(new ApplyPlayerMovement(id, new(5, 6), 1, 1, 0))).Kind, "move");
    Equal(ErrorCode.StaleUpdate, (await server.ExecuteAsync(new ApplyPlayerMovement(id, new(3, 3), 1, 0, 0))).Error, "old sequence rejected");
    var moved = await server.InspectAsync();
    Equal(new Position(2, 2), original.OnlinePlayers.Single().Position, "prior view detached");
    Equal(new Position(5, 6), moved.OnlinePlayers.Single().Position, "accepted position");
    Equal(ResultKind.NoChange, (await server.ExecuteAsync(new ApplyPlayerMovement(id, new(5, 6), 1, 2, 0))).Kind, "no business change");
    Equal(moved.World.Revision, (await server.InspectAsync()).World.Revision, "no-change does not dirty world");
}
static async Task Warp()
{
    await using var server = await ServerEngine.CreateAsync(new MemoryStore());
    var id = await Connect(server);
    Equal(ErrorCode.InvalidLocation, (await server.ExecuteAsync(new ChangePlayerLocation(id, "Missing", new(1, 1), 2, 0))).Error, "missing location");
    Equal("Cabin", (await server.InspectAsync()).OnlinePlayers.Single().LocationId, "failed warp preserves source");
    Equal(ResultKind.Applied, (await server.ExecuteAsync(new ChangePlayerLocation(id, "Town", new(8, 9), 1, 0))).Kind, "warp");
    Equal(ErrorCode.StaleUpdate, (await server.ExecuteAsync(new ApplyPlayerMovement(id, new(4, 4), 1, 999, 0))).Error, "old epoch rejected");
    Equal(ErrorCode.StaleUpdate, (await server.ExecuteAsync(new ChangePlayerLocation(id, "Town", new(8, 9), 1, 0))).Error, "duplicate warp rejected");
    var view = await server.InspectAsync();
    Equal(0, view.Locations.Single(l => l.Definition.Id == "Cabin").Players.Length, "old membership cleared");
    Equal(1L, view.Locations.Single(l => l.Definition.Id == "Town").Players.Single(), "new membership");
    var output = await server.DrainOutboundAsync(id);
    Check(output[0].Payload is LocationBaseline && output[1].Payload is EventUpdate { Event.Payload: PlayerLocationChanged }, "location baseline first");
    Equal(ResultKind.Applied, (await server.ExecuteAsync(new ApplyPlayerMovement(id, new(9, 9), 1, 0, 1))).Kind, "move after warp");
}
static async Task Reconnect()
{
    await using var server = await ServerEngine.CreateAsync(new MemoryStore());
    var old = await Connect(server);
    await server.ExecuteAsync(new ApplyPlayerMovement(old, new(5, 5), 2, 0, 0));
    await server.ExecuteAsync(new LeavePlayer(old));
    Equal(ResultKind.NoChange, (await server.ExecuteAsync(new LeavePlayer(old))).Kind, "duplicate close");
    Equal(ErrorCode.InvalidSession, (await server.ExecuteAsync(new OpenSession(old))).Error, "cannot reuse closed session");
    var fresh = await Connect(server);
    await server.ExecuteAsync(new LeavePlayer(old));
    Equal(ErrorCode.InvalidSession, (await server.ExecuteAsync(new ApplyPlayerMovement(old, new(1, 1), 2, 1, 0))).Error, "old input rejected");
    var view = await server.InspectAsync();
    Equal(fresh, view.OnlinePlayers.Single().SessionId, "new session survives old close");
    Equal(new Position(5, 5), view.OnlinePlayers.Single().Position, "resume location preserved");
    Equal(1, (await server.EventsAsync()).Count(e => e.Payload is PlayerLeft), "single leave event");
}
static async Task SessionHistory()
{
    await using var server = await ServerEngine.CreateAsync(new MemoryStore());
    var active = await Connect(server);
    var closed = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToArray();
    foreach (var id in closed)
    {
        Equal(ResultKind.Applied, (await server.ExecuteAsync(new OpenSession(id))).Kind, "open lobby");
        Equal(ResultKind.Applied, (await server.ExecuteAsync(new LeavePlayer(id))).Kind, "close lobby");
    }
    var view = await server.InspectAsync();
    Equal(active, view.Sessions.Single(s => s.Phase == SessionPhase.Active).Id, "active player preserved");
    var recent = view.Sessions.Where(s => s.Phase == SessionPhase.Closed).Select(s => s.Id);
    Check(recent.SequenceEqual(closed.TakeLast(64)), "only recent closed session IDs should remain");
    Equal(ResultKind.NoChange, (await server.ExecuteAsync(new LeavePlayer(closed[^1]))).Kind, "duplicate close");
    Equal(ErrorCode.InvalidSession, (await server.ExecuteAsync(new OpenSession(closed[^1]))).Error, "recent ID reuse");
    Equal(ErrorCode.InvalidSession, (await server.ExecuteAsync(new JoinPlayer(closed[0], 2))).Error, "expired join");
    Check((await server.DrainOutboundAsync(closed[^1])).IsEmpty, "closed session retained outbound data");
}
static async Task Clock()
{
    await using var server = await ServerEngine.CreateAsync(new MemoryStore(), new() { TimePerTenMinutes = TimeSpan.FromMilliseconds(1) });
    await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromDays(1)));
    Equal(600, (await server.InspectAsync()).World.Calendar.TimeOfDay, "idle paused");
    var id = await Connect(server);
    await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromMilliseconds(6)));
    Equal(700, (await server.InspectAsync()).World.Calendar.TimeOfDay, "minute carry");
    await server.ExecuteAsync(new LeavePlayer(id));
    await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromHours(1)));
    id = await Connect(server);
    Equal(700, (await server.InspectAsync()).World.Calendar.TimeOfDay, "no idle catch-up");
    await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromMilliseconds(100)));
    await server.DrainOutboundAsync(id);
    await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromMilliseconds(100)));
    await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromMilliseconds(100)));
    var view = await server.InspectAsync();
    Equal(2600, view.World.Calendar.TimeOfDay, "day limit");
    Equal(WorldPhase.TransitionPending, view.Phase, "low-level clock stops at boundary");
    Equal(1, (await server.EventsAsync()).Count(e => e.Payload is DayBoundaryReached), "boundary exactly once");
}
static async Task SaveRace()
{
    var store = new GateStore();
    var server = await ServerEngine.CreateAsync(store);
    var id = await Connect(server);
    var save1 = server.SaveAsync();
    var job1 = await store.Next();
    long r = job1.Snapshot.Revision;
    await server.ExecuteAsync(new ApplyPlayerMovement(id, new(6, 6), 2, 0, 0));
    job1.Finish.TrySetResult();
    Equal(r, (await save1).Revision, "receipt captured R");
    var view = await server.InspectAsync();
    Check(view.Save.Dirty && view.World.Revision > view.Save.LastSavedRevision, "newer world remains dirty");
    Equal(new Position(2, 2), job1.Snapshot.Players.Single(p => p.Id == 1).ResumePosition, "snapshot immutable during write");
    var save2 = server.SaveAsync();
    var job2 = await store.Next();
    var stop = server.ShutdownAsync();
    await server.InspectAsync(); // queue barrier: shutdown has captured the final required revision
    Equal(ErrorCode.ServerStopping, (await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(1)))).Error, "stop rejects new writes");
    Check(!stop.IsCompleted, "shutdown waits for final save");
    job2.Finish.TrySetResult();
    await save2;
    var job3 = await store.Next();
    Check(job3.Snapshot.Revision > job2.Snapshot.Revision, "final cleanup revision requires later save");
    job3.Finish.TrySetResult();
    var final = await stop;
    Equal((await server.InspectAsync()).World.Revision, final.Revision, "stop saves final revision");
    Equal(1, store.MaxConcurrent, "one storage writer");
    await server.DisposeAsync();
}
static async Task SaveFailure()
{
    var store = new MemoryStore { Fail = true };
    await using var server = await ServerEngine.CreateAsync(store);
    await Connect(server);
    try { await server.SaveAsync(); throw new Exception("save should fail"); }
    catch (IOException) { }
    Equal(-1L, (await server.InspectAsync()).Save.LastSavedRevision, "failed save cannot advance watermark");
    store.Fail = false;
    await server.SaveAsync();
    Check(!(await server.InspectAsync()).Save.Dirty, "retry succeeds");
    Check((await server.EventsAsync()).Any(e => e.Payload is WorldSaveFailed), "failure observable");
}
static async Task Disk()
{
    string folder = Path.Combine(Path.GetTempPath(), "valley-tests-" + Guid.NewGuid().ToString("N"));
    try
    {
        var store = new FileSnapshotStore(folder);
        var world = InitialWorld.Create();
        await store.WriteAsync(Guid.NewGuid(), world);
        var next = world with { Revision = 1, Players = world.Players.SetItem(0, world.Players[0] with { ResumePosition = new(4, 5) }) };
        await store.WriteAsync(Guid.NewGuid(), next);
        Equal(new Position(4, 5), (await store.LoadAsync())!.Players[0].ResumePosition, "disk roundtrip");
        var pointer = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "current.json")))!;
        string current = pointer["Current"]!["File"]!.GetValue<string>();
        await File.WriteAllTextAsync(Path.Combine(folder, current), "corrupt");
        Equal(0L, (await store.LoadAsync())!.Revision, "fallback previous");
        // A valid checksum does not make an invalid schema a usable fallback.
        byte[] invalid = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(world with { SchemaVersion = 999 });
        await File.WriteAllBytesAsync(Path.Combine(folder, current), invalid);
        pointer["Current"]!["Sha256"] = Convert.ToHexString(SHA256.HashData(invalid));
        await File.WriteAllTextAsync(Path.Combine(folder, "current.json"), pointer.ToJsonString());
        Equal(0L, (await store.LoadAsync())!.Revision, "semantic corruption also falls back");
        await using (var server = await ServerEngine.CreateAsync(store))
        {
            Check((await server.EventsAsync()).Select(e => e.Payload).ToArray() is
                [WorldRecoveryCompleted { RecoveredRevision: 0 }, WorldLoaded], "recovered generation before load");
            Equal(0, (await server.InspectAsync()).OnlinePlayers.Length, "sessions not persisted");
        }
        Check(await store.LoadAsync() is not null, "recovered world can save again");
        var committed = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "current.json")))!;
        await File.WriteAllTextAsync(Path.Combine(folder, committed["Current"]!["File"]!.GetValue<string>()), "corrupt again");
        Equal(0L, (await store.LoadAsync())!.Revision, "save after recovery retains a valid previous generation");
    }
    finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
}
static async Task MissingManifest()
{
    var folder = Directory.CreateTempSubdirectory("valley-manifest-");
    try
    {
        var store = new FileSnapshotStore(folder.FullName);
        Check(await store.LoadAsync() == null, "empty directory must still allow a new world");
        var world = InitialWorld.Create();
        await store.WriteAsync(Guid.NewGuid(), world);
        await store.WriteAsync(Guid.NewGuid(), world with { Revision = 1 });
        string pointer = Path.Combine(folder.FullName, "current.json");
        File.Move(pointer, pointer + ".bak");
        var restart = new FileSnapshotStore(folder.FullName);
        try { await restart.LoadAsync(); throw new Exception("missing manifest treated as empty world"); }
        catch (InvalidDataException ex) when (ex.Message.Contains("current.json")) { }
        try { await restart.WriteAsync(Guid.NewGuid(), InitialWorld.Create()); throw new Exception("new world published"); }
        catch (InvalidDataException ex) when (ex.Message.Contains("current.json")) { }
        Check(!File.Exists(pointer) && folder.GetFiles("snapshot-*.json").Length == 2, "original generations changed");
        File.Move(pointer + ".bak", pointer);
        var loaded = await restart.LoadAsync();
        Check(loaded?.WorldId == world.WorldId && loaded.Revision == 1, "restoring manifest did not resume original world");
    }
    finally { folder.Delete(recursive: true); }
}
static async Task ShutdownRetry()
{
    var store = new MemoryStore { Fail = true };
    var server = await ServerEngine.CreateAsync(store);
    await Connect(server);
    try { await server.ShutdownAsync(); throw new Exception("shutdown should fail"); }
    catch (IOException) { }
    Equal(WorldPhase.Stopping, (await server.InspectAsync()).Phase, "failed shutdown remains stopped");
    store.Fail = false;
    var receipt = await server.ShutdownAsync();
    Equal((await server.InspectAsync()).World.Revision, receipt.Revision, "retry saves final world");
    try { await server.SaveAsync(); throw new Exception("cannot start unrelated save after shutdown"); }
    catch (InvalidOperationException) { }
    await server.DisposeAsync();
}
static async Task ClockBudget()
{
    await using var server = await ServerEngine.CreateAsync(new MemoryStore(), new()
        { TimePerTenMinutes = TimeSpan.FromMilliseconds(1), MaxTimeStepsPerInput = 2 });
    await Connect(server);
    await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(1)));
    Equal(620, (await server.InspectAsync()).World.Calendar.TimeOfDay, "bounded work");
    await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.Zero));
    Equal(620, (await server.InspectAsync()).World.Calendar.TimeOfDay, "no unlimited debt");
    Check((await server.EventsAsync()).Any(e => e.Payload is SimulationTimeDiscarded), "discard observable");
}
static async Task Overflow()
{
    await using var server = await ServerEngine.CreateAsync(new MemoryStore(), new() { OutboundCapacity = 2 });
    var id = await Connect(server);
    for (int i = 0; i < 3; i++) await server.ExecuteAsync(new ApplyPlayerMovement(id, new(3 + i, 3), 2, i, 0));
    Equal(0, (await server.InspectAsync()).OnlinePlayers.Length, "slow reader disconnected");
    var events = await server.EventsAsync();
    Check(events.Any(e => e.Payload is PlayerLeft { Reason: "outbound queue overflow" })
        && events.Any(e => e.Payload is ReplicationResyncRequired { Reason: "outbound queue overflow" }), "overflow observable");
}
static async Task Validation()
{
    await using var server = await ServerEngine.CreateAsync(new MemoryStore(), new() { MaxPlayers = 1 });
    await Connect(server);
    var second = Guid.NewGuid();
    await server.ExecuteAsync(new OpenSession(second));
    Equal(ErrorCode.CapacityExceeded, (await server.ExecuteAsync(new JoinPlayer(second, 2))).Error, "capacity");
    var invalid = InitialWorld.Create() with { Calendar = new(1, 0, 1, 660) };
    try { InitialWorld.Validate(invalid); throw new Exception("invalid time accepted"); }
    catch (InvalidDataException) { }
}

sealed class MemoryStore : ISnapshotStore
{
    public WorldSnapshot? Snapshot;
    public bool Fail;
    public Task<WorldSnapshot?> LoadAsync() => Task.FromResult(Snapshot);
    public Task WriteAsync(Guid saveId, WorldSnapshot snapshot)
    {
        if (Fail) throw new IOException("simulated disk failure");
        Snapshot = snapshot;
        return Task.CompletedTask;
    }
}
sealed class GateStore : ISnapshotStore
{
    public sealed record Job(WorldSnapshot Snapshot, TaskCompletionSource Finish);
    private readonly Channel<Job> _jobs = Channel.CreateUnbounded<Job>();
    private int _concurrent;
    public int MaxConcurrent;
    public Task<WorldSnapshot?> LoadAsync() => Task.FromResult<WorldSnapshot?>(null);
    public ValueTask<Job> Next() => _jobs.Reader.ReadAsync();
    public async Task WriteAsync(Guid saveId, WorldSnapshot snapshot)
    {
        MaxConcurrent = Math.Max(MaxConcurrent, Interlocked.Increment(ref _concurrent));
        var job = new Job(snapshot, new(TaskCreationOptions.RunContinuationsAsynchronously));
        await _jobs.Writer.WriteAsync(job);
        try { await job.Finish.Task; }
        finally { Interlocked.Decrement(ref _concurrent); }
    }
}
