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

internal sealed partial class LobbyServer
{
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
