using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum MachineKind { Preserver, Furnace, Kiln, Mayonnaise, CheesePress, Loom, OilMaker, Keg, SeedMaker, BeeHouse, LightningRod }
public sealed record MachineRecipe(string Id, MachineKind Kind, string InputId, int InputCount, string OutputId, int Steps)
{
    public string? Rule { get; init; }
    public int OutputCount { get; init; } = 1;
    public ItemQuality? OutputQuality { get; init; }
    public bool NeedsFuel => Kind == MachineKind.Furnace;

    public static readonly ImmutableArray<MachineRecipe> All =
    [
        new("pickle", MachineKind.Preserver, "turnip", 1, "pickled-turnip", 3),
        new("juice", MachineKind.Preserver, "apple", 2, "apple-juice", 6),
        .. Workshop.Processes()
    ];

    public static readonly ImmutableDictionary<string, MachineRecipe> ById = All.ToImmutableDictionary(r => r.Id);
    public static readonly ImmutableDictionary<(MachineKind, string), MachineRecipe> ByInput =
        All.Where(r => r.Id != "pickle").ToImmutableDictionary(r => (r.Kind, r.InputId));

    internal ItemStack Result(ItemStack input, Guid batch)
    {
        if (Kind != MachineKind.SeedMaker) return new(OutputId, OutputCount, OutputQuality ?? input.Quality);
        // Select the yield once. The same batch has the same result after a restart or a failed save.
        uint bits = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(batch.ToByteArray());
        if (bits % 1000 < 5) return new("seed-499", 1);
        if (bits % 1000 < 25) return new("cc-770", 1 + (int)(bits / 1000 % 4));
        return new(OutputId, 1 + (int)(bits / 1000 % 3));
    }

    // Calendar.Step skips the unplayable 02:00–06:00 interval. Production
    // runs through that interval and is available at dawn if it finishes then.
    internal long Finish(long started)
    {
        if (Rule == null) return started + Steps;
        long total = started % 120 + Steps;
        return started / 120 * 120 + total / 144 * 120 + Math.Min(120, total % 144);
    }

    internal static readonly ImmutableArray<ItemDefinition> Samples =
    [
        new("preserver", "Sample preserver", 99, PlaceableObject: true, Machine: MachineKind.Preserver),
        new("pickled-turnip", "Pickled turnip", 99), new("apple-juice", "Apple juice", 99)
    ];

    internal static MachineRecipe? Find(MachineKind kind, string itemId, IReadOnlyDictionary<string, ItemDefinition> items,
        string? saved = null)
    {
        if (!ByInput.TryGetValue((kind, itemId), out var recipe)) return null;
        // Pre-extension farms keep their short parsnip batch. On upgrading
        // the catalog, finish existing work before using the standard recipe.
        if (kind == MachineKind.Preserver && itemId == "turnip" && (saved == "pickle" || !items.ContainsKey(recipe.OutputId)))
            recipe = ById["pickle"];
        bool Stackable(string key, int amount) => items.TryGetValue(key, out var item) && !item.IsInstance &&
            item.ChestCapacity == null && !item.PlaceableObject && item.MaxStack >= amount;
        return Stackable(recipe.InputId, recipe.InputCount) && Stackable(recipe.OutputId, recipe.OutputCount)
            && (!recipe.NeedsFuel || Stackable("cc-382", 1))
            && (kind != MachineKind.SeedMaker || Stackable("cc-770", 4) && Stackable("seed-499", 1) && Stackable(recipe.OutputId, 3))
            ? recipe : null;
    }
}

public sealed record ProcessingBatch(Guid Id, long PlayerId, string RecipeId, ItemStack Input, ItemStack Output,
    [property: JsonRequired] long StartedStep, long FinishStep, [property: JsonRequired] int CompletedSteps)
{
    public bool Ready => CompletedSteps == FinishStep - StartedStep;

    [JsonIgnore] public int MinutesLeft
    {
        get
        {
            if (Ready) return 0;
            long overnights = (StartedStep + CompletedSteps) / 120 - StartedStep / 120;
            var recipe = MachineRecipe.ById[RecipeId];
            return (int)Math.Max(0, recipe.Steps - CompletedSteps - (recipe.Rule == null ? 0 : overnights * 24)) * 10;
        }
    }
}

public sealed record MachineState([property: JsonRequired] bool Enabled, ProcessingBatch? Batch = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OutdoorCycle? Cycle { get; init; }
    [JsonIgnore] public Guid? ProductionId => Batch?.Id ?? Cycle?.Id;
    [JsonIgnore] public ItemStack? ReadyOutput => Batch is { Ready: true } batch ? batch.Output : Cycle?.Output;

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        if (world.Entities!.Objects.IsDefaultOrEmpty) return;
        var pending = new Dictionary<Guid, WorldObjectState>();
        var cycles = new HashSet<Guid>();
        foreach (var obj in world.Entities.Objects)
        {
            var kind = definitions[obj.ReturnItem.DefinitionId].Machine;
            if (obj.Machine is not { } machine)
            {
                if (kind.HasValue && world.SchemaVersion >= 31) throw new InvalidDataException("Missing machine state.");
                continue;
            }
            if (world.SchemaVersion < 31 || !kind.HasValue || obj.Version > world.Revision)
                throw new InvalidDataException("Invalid machine object.");
            if (OutdoorCycle.Supports(kind.Value))
            {
                if (machine.Cycle is not { } cycle || !machine.Enabled || machine.Batch != null ||
                    obj.LocationId != "Farm" || !cycle.Valid(kind.Value, world.Calendar.DayId, obj.Version) ||
                    !cycles.Add(cycle.Id) || !definitions.TryGetValue(cycle.ProductId, out var product) ||
                    product.PlaceableObject || product.IsInstance || product.ChestCapacity != null)
                    throw new InvalidDataException("Invalid outdoor production cycle.");
            }
            else if (machine.Cycle != null) throw new InvalidDataException("Unexpected outdoor production cycle.");
            if (machine.Batch is not { } batch) continue;
            if (!machine.Enabled || !pending.TryAdd(batch.Id, obj) || obj.Version < 1
                || !world.Players.Any(p => p.Id == batch.PlayerId) || batch.Input is null
                || MachineRecipe.Find(kind.Value, batch.Input.DefinitionId, definitions, batch.RecipeId) is not { } recipe
                || batch.RecipeId != recipe.Id || batch.Input.Quantity != recipe.InputCount
                || batch.Input.Instance != null || batch.Output != recipe.Result(batch.Input, batch.Id)
                || batch.StartedStep < 0 || batch.StartedStep > world.Calendar.Step
                || batch.FinishStep != recipe.Finish(batch.StartedStep)
                || batch.CompletedSteps != Math.Min(batch.FinishStep - batch.StartedStep, world.Calendar.Step - batch.StartedStep))
                throw new InvalidDataException("Invalid machine batch.");
        }
        if (cycles.Count > 0 && world.ItemFlows!.Any(f => cycles.Contains(f.OperationId)))
            throw new InvalidDataException("Reused outdoor production cycle.");
        if (pending.Count == 0) return;
        if (world.ItemFlows!.Any(f => f.ClosedOperationId is Guid id && pending.ContainsKey(id)))
            throw new InvalidDataException("Completed machine batch still listed.");
        foreach (var flow in world.ItemFlows!)
        {
            if (!pending.Remove(flow.OperationId, out var obj)) continue;
            var batch = obj.Machine!.Batch!;
            if (flow.Processing?.Recipe != (MachineRecipe.ById[batch.RecipeId].Rule != null ? batch.RecipeId : null) ||
                flow.Kind != ItemFlowKind.Consume || flow.Item != batch.Input || flow.RuleReference != $"machine:{obj.Id}"
                || flow.Change.InventoryId != InventoryModel.BackpackId(batch.PlayerId))
                throw new InvalidDataException("Machine input mismatch.");
        }
        if (pending.Count > 0) throw new InvalidDataException("Missing machine input.");
    }
}

public abstract record MachineCommand(Guid SessionId, string ObjectId, long ExpectedObjectVersion) : AwakePlayerCommand(SessionId);
public sealed record SetMachineEnabled(Guid SessionId, string ObjectId, bool Enabled, long ExpectedObjectVersion)
    : MachineCommand(SessionId, ObjectId, ExpectedObjectVersion);
public sealed record InsertMachineInput(Guid SessionId, string ObjectId, int SourceSlot, long ExpectedBackpackVersion,
    long ExpectedObjectVersion) : MachineCommand(SessionId, ObjectId, ExpectedObjectVersion)
{
    public int VisibleSlots { get; init; } = int.MaxValue;
}
public sealed record CollectMachineOutput(Guid SessionId, string ObjectId, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedObjectVersion, Guid BatchId) : MachineCommand(SessionId, ObjectId, ExpectedObjectVersion);
public sealed record CancelProcessing(Guid SessionId, string ObjectId, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedObjectVersion, Guid BatchId) : MachineCommand(SessionId, ObjectId, ExpectedObjectVersion);

public sealed record MachineChange(WorldObjectState Before, WorldObjectState After);
public sealed record MachineStateChanged(long PlayerId, MachineChange Change) : ServerEvent;
public sealed record MachineInputAccepted(long PlayerId, string ObjectId, Guid ConsumptionId, ItemStack Input) : ServerEvent;
public sealed record MachineProcessingStarted(MachineChange Change) : ServerEvent;
public sealed record MachineProgressChanged(ImmutableArray<MachineChange> Changes) : ServerEvent;
public sealed record MachineOutputReady(ImmutableArray<WorldObjectState> Machines) : ServerEvent;
public sealed record MachineOutputCollected(long PlayerId, MachineChange Change, Guid GrantId) : ServerEvent;
public sealed record MachineProcessingCancelled(long PlayerId, MachineChange Change, Guid RefundId) : ServerEvent;
