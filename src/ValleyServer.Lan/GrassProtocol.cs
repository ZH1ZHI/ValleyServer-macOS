using System.Collections.Immutable;
using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed record GrassStarterDelta(NetVersion Clock, Position Tile, NetVersion Creation)
{
    // One ordinary (O)297 starter. Reject edits to existing patches, mixed
    // terrain operations, custom grass variants and predicted reward items.
    public static GrassStarterDelta? Read(ReadOnlySpan<byte> frame, long player)
    {
        var r = NetReader.Frame(frame, 6, player, out _);
        if (r.Boolean() || !r.Match("Farm"u8)) return null;
        var mask = r.Root(NetSchema.Farm, out var clock);
        if (clock.Client == 0 || !mask.Has(19) || !mask.Only(19, 22) ||
            !NetDictionary.Single(ref r, out var edit) || edit != NetEdit.Add) return null;
        var tile = new Position(r.Single(), r.Single());
        var creation = r.Version();
        if (!WarpRequest.InBounds("Farm", tile) || tile.X != Math.Truncate(tile.X) || tile.Y != Math.Truncate(tile.Y) ||
            creation.Client == 0 || creation.Host > clock.Host || creation.Client > clock.Client ||
            r.Version() != default || !r.Match("StardewValley.TerrainFeatures.Grass"u8) ||
            r.Int32() != 0 || r.Byte() != 1 || r.Int32() != 4 || r.Int32() != 0 || r.Count(0) != 0 ||
            mask.Has(22) && !LocationDelta.SkipAudio(ref r)) return null;
        return r.End ? new(clock, tile, creation) : null;
    }
}

internal readonly record struct GrassCutEdit(Position Tile, NetVersion Creation, byte Remaining);
internal sealed record GrassSweepDelta(NetVersion Clock, ImmutableArray<GrassCutEdit> Cuts)
{
    public ImmutableArray<LocationDelta> Harvests { get; init; } = [];
    public DebrisEffect[] Effects { get; init; } = [];

    public static GrassSweepDelta? Read(ReadOnlySpan<byte> frame, long player)
    {
        var r = NetReader.Frame(frame, 6, player, out _);
        if (r.Boolean() || !r.Match("Farm"u8)) return null;
        var mask = r.Root(NetSchema.Farm, out var clock);
        if (clock.Client == 0 || !mask.Has(19) || !mask.Only(19, 21, 22)) return null;
        int removed = r.Count(FarmToolEdit.MaxTargets);
        if (!r.Valid) return null;
        var cuts = ImmutableArray.CreateBuilder<GrassCutEdit>();
        var crops = ImmutableArray.CreateBuilder<LocationDelta>();
        var seen = new HashSet<Position>();
        // Native dictionaries group structural changes before field updates.
        for (int group = 0; group < 2; group++)
        {
            int count = group == 0 ? removed : r.Count(FarmToolEdit.MaxTargets - removed);
            for (int i = 0; i < count; i++)
            {
                if (group == 0 && !r.Boolean()) return null;
                if (group == 1 && mask.Has(21))
                {
                    // A swing at the edge of a field may hit both grass
                    // and mature dirt. Reject all other terrain edits.
                    var trial = r;
                    if (LocationDelta.ReadEntry(ref trial, clock, NetEdit.Update) is { Action: FarmAction.Harvest } crop)
                    {
                        if (!seen.Add(crop.Tile)) return null;
                        crops.Add(crop);
                        r = trial;
                        continue;
                    }
                }
                var tile = new Position(r.Single(), r.Single());
                var creation = r.Version();
                if (!r.Valid || !WarpRequest.InBounds("Farm", tile) ||
                    tile.X != Math.Truncate(tile.X) || tile.Y != Math.Truncate(tile.Y) ||
                    creation.Host > clock.Host || creation.Client > clock.Client ||
                    !seen.Add(tile)) return null;
                int density = 0;
                if (group != 0)
                {
                    var item = r.Block();
                    if (item.Boolean()) return null;
                    var patch = item.Block();
                    var fields = patch.Fields(4);
                    if (!item.End || !fields.Has(2) || !fields.Only(2)) return null;
                    density = patch.Int32();
                    if (!patch.End || density is < 1 or > 3) return null;
                }
                cuts.Add(new(tile, creation, (byte)density));
            }
        }
        if (cuts.Count == 0 || mask.Has(21) != (crops.Count > 0)) return null;
        DebrisEffect[]? effects = crops.Count == 0 ? [] : DropDelta.ReadEffects(ref r, player, clock, crops.Count);
        if (effects == null || mask.Has(22) && !LocationDelta.SkipAudio(ref r)) return null;
        return r.End ? new(clock, cuts.ToImmutable()) { Harvests = crops.ToImmutable(), Effects = effects } : null;
    }
}

internal sealed partial class LobbyServer
{
    private async Task<bool> ApplyGrassSweepAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        GrassSweepDelta input)
    {
        var farm = session.Farm;
        if (!farm.Clock.Accept(input.Clock.Client, input.Clock.Host)) return true;
        Task<bool> RestoreAsync()
        {
            // As in a crop-only swing, retire the predicted harvest and
            // resend the authoritative inventory after the farm baseline.
            if (!input.Harvests.IsEmpty) session.CorrectPlayer = true;
            return RefreshFarmAsync(source, session, actor);
        }
        if (!ClearPredictions(source, session, farm, input.Effects))
            return await RestoreAsync();
        var targets = ImmutableArray.CreateBuilder<FarmTarget>(input.Harvests.Length);
        foreach (var crop in input.Harvests)
        {
            if (!farm.Tiles.TryGet(crop.Tile, out var tile) || tile.Creation != crop.Version ||
                tile.LastSent > input.Clock.Host) return await RestoreAsync();
            targets.Add(new(crop.Tile, tile.Revision));
        }
        var patches = ImmutableArray.CreateBuilder<GrassStroke>(input.Cuts.Length);
        foreach (var cut in input.Cuts)
        {
            if (!farm.Grass.TryGet(cut.Tile, out var patch) || patch.Creation != cut.Creation ||
                patch.LastSent > input.Clock.Host) return await RestoreAsync();
            patches.Add(new(cut.Tile, patch.Revision, cut.Remaining));
        }
        if (!CanExchange(session) || session.Sale != null ||
            await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is not { Backpack: var bag } ||
            bag.Slots != session.Private!.Backpack.Slots ||
            (await engine.ExecuteAsync(new TrimPasture(session.Id, actor.MovementEpoch, bag.Version,
                patches.MoveToImmutable())
            {
                Harvests = targets.MoveToImmutable(), VisibleSlots = LobbyProtocol.SlotCount(bag)
            })).Kind != ResultKind.Applied)
            return await RestoreAsync();

        checkpoints?.Request("grass sweep");
        // The sender already applied each stroke. Do not remove a key twice.
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        if (maps == null) return false;
        foreach (var cut in input.Cuts)
        {
            if (cut.Remaining == 0) farm.Grass.Forget(cut.Tile, cut.Creation);
            else if (maps.Grass.FirstOrDefault(p => p.Position == cut.Tile) is { } now &&
                now.GrassCuts == 4 - cut.Remaining)
                farm.Grass.Remember(cut.Tile, cut.Creation, now.Version, now);
            else return await RefreshFarmAsync(source, session, actor);
        }
        return true;
    }

    private static int? GrassSource(PeerSession session, OnlinePlayer actor, InventoryState known, InventoryState current)
    {
        if (session.Discard is not { } loss)
        {
            int slot = FindInputSlot(current, "grass-starter", ItemQuality.Normal);
            return slot < 0 ? null : slot;
        }
        // If the player root arrived first, match only the exact single-item
        // loss. A real drop or a stale drag cannot also pay for a terrain edit.
        return !Expired(loss, actor) && loss.Version == known.Version && loss.Spawn == null &&
            loss.Item is { Id: "grass-starter", Quantity: 1, Quality: ItemQuality.Normal } ? loss.Slot : null;
    }

    private async Task<bool> ApplyGrassStarterAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        GrassStarterDelta input)
    {
        var farm = session.Farm;
        if (!farm.Clock.Accept(input.Clock.Client, input.Clock.Host)) return true;
        // A toolbar selection can advance the backpack version immediately
        // before the farm root. Only allow that version change if the actual
        // slot array is unchanged since the previous baseline.
        if (session.Private is { Backpack: var known } && !farm.Blocked("Farm", input.Tile) &&
            session.Chest == null && session.Drag == null && session.Sale == null &&
            await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is { Backpack: var bag } &&
            bag.Slots == known.Slots && GrassSource(session, actor, known, bag) is int slot)
        {
            session.Discard = null;
            var result = await engine.ExecuteAsync(new PlantGrassStarter(session.Id, input.Tile, slot,
                bag.Version, actor.MovementEpoch));
            if (result.Kind == ResultKind.Applied)
            {
                var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
                var patch = maps?.Grass.SingleOrDefault(g => g.Position == input.Tile);
                if (patch == null) return false;
                farm.Grass.Remember(input.Tile, input.Creation, patch.Version, patch);
                checkpoints?.Request("grass starter");
                return true;
            }
        }
        // The sender has already added the grass locally. In a contested
        // placement the tile might contain a different player's terrain.
        session.CorrectPlayer = true;
        return await RefreshFarmAsync(source, session, actor);
    }
}
