using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum MachineKind { Preserver }
public sealed record MachineRecipe(string Id, MachineKind Kind, string InputId, int InputCount, string OutputId, int Steps)
{
    public static readonly ImmutableArray<MachineRecipe> All =
    [
        new("pickle", MachineKind.Preserver, "turnip", 1, "pickled-turnip", 3),
        new("juice", MachineKind.Preserver, "apple", 2, "apple-juice", 6)
    ];

    internal static readonly ImmutableArray<ItemDefinition> Samples =
    [
        new("preserver", "Sample preserver", 99, PlaceableObject: true, Machine: MachineKind.Preserver),
        new("pickled-turnip", "Pickled turnip", 99), new("apple-juice", "Apple juice", 99)
    ];

    internal static MachineRecipe? Find(MachineKind kind, string itemId, IReadOnlyDictionary<string, ItemDefinition> items)
    {
        var recipe = All.FirstOrDefault(r => r.Kind == kind && r.InputId == itemId);
        return recipe != null && items.TryGetValue(recipe.InputId, out var input) && InventoryModel.SupportsResource(input, recipe.InputCount)
            && items.TryGetValue(recipe.OutputId, out var output) && InventoryModel.SupportsResource(output, 1) ? recipe : null;
    }
}

public sealed record ProcessingBatch(Guid Id, long PlayerId, string RecipeId, ItemStack Input, ItemStack Output,
    [property: JsonRequired] long StartedStep, long FinishStep, [property: JsonRequired] int CompletedSteps)
{
    public bool Ready => CompletedSteps == FinishStep - StartedStep;
}

public sealed record MachineState([property: JsonRequired] bool Enabled, ProcessingBatch? Batch = null)
{
    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        if (world.Entities!.Objects.IsDefaultOrEmpty) return;
        var pending = new Dictionary<Guid, WorldObjectState>();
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
            if (machine.Batch is not { } batch) continue;
            if (!machine.Enabled || !pending.TryAdd(batch.Id, obj) || obj.Version < 1
                || !world.Players.Any(p => p.Id == batch.PlayerId) || batch.Input is null
                || MachineRecipe.Find(kind.Value, batch.Input.DefinitionId, definitions) is not { } recipe
                || batch.RecipeId != recipe.Id || batch.Input.Quantity != recipe.InputCount
                || batch.Input.Instance != null || batch.Output != new ItemStack(recipe.OutputId, 1, batch.Input.Quality)
                || batch.StartedStep < 0 || batch.StartedStep > world.Calendar.Step
                || batch.FinishStep != batch.StartedStep + recipe.Steps
                || batch.CompletedSteps != Math.Min(recipe.Steps, world.Calendar.Step - batch.StartedStep))
                throw new InvalidDataException("Invalid machine batch.");
        }
        if (pending.Count == 0) return;
        if (world.ItemFlows!.Any(f => f.ClosedOperationId is Guid id && pending.ContainsKey(id)))
            throw new InvalidDataException("Completed machine batch still listed.");
        foreach (var flow in world.ItemFlows!)
        {
            if (!pending.Remove(flow.OperationId, out var obj)) continue;
            var batch = obj.Machine!.Batch!;
            if (flow.Kind != ItemFlowKind.Consume || flow.Item != batch.Input || flow.RuleReference != $"machine:{obj.Id}"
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
    long ExpectedObjectVersion) : MachineCommand(SessionId, ObjectId, ExpectedObjectVersion);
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
