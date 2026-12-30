using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal enum ObjectAction { Place, Remove, Insert, Collect, HarvestHive, OpenGate, CloseGate, Repair, Display }

internal sealed record FarmObjectDelta(NetVersion Clock, Position Tile, NetVersion Creation,
    ObjectAction Action, string? Item = null, LocationDelta? Dirt = null, DropDelta? Debris = null)
{
    public ItemHint? Icon { get; init; }
    public ItemQuality Quality { get; private init; }
    private string? Rule { get; init; }

    public bool CanInsert(string machine) => Item != null && Workshop.ByItem.TryGetValue(machine, out var plan) &&
        MachineRecipe.ByInput.TryGetValue((plan.Kind, Item), out var recipe) && (recipe.Rule ?? "Default_Pickled") == Rule;

    public static FarmObjectDelta? Read(ReadOnlySpan<byte> data, long player, FarmScene scene = default)
    {
        if (!scene.Read(data, player, out var r, out var fields, out var clock) ||
            scene.CabinId != null && fields.Has(19)) return null;
        return ReadBody(r, fields, clock, player, scene.Location);
    }

    // Other outdoor roots currently accept only a single forage removal.
    // Use the active scene's declared width. Equal widths do not imply equal maps.
    public static FarmObjectDelta? ReadOutdoor(ReadOnlySpan<byte> data, long player, string location)
    {
        if (location is "Farm" or "Cabin" || !ClientMap.Supported.TryGetValue(location, out var map)) return null;
        var r = NetReader.Frame(data, 6, player, out _);
        if (r.Boolean() || r.String(32) != location) return null;
        var fields = r.Root(map.FieldCount, out var clock);
        return fields.Only(16, 22) ? ReadBody(r, fields, clock, player, location) : null;
    }

    private static string? ReadMachine(ref NetReader head)
    {
        if (head.Int32() != 0 || head.Int32() != -9 || !head.Boolean()) return null;
        string name = head.String(64);
        return Workshop.Machines.FirstOrDefault(m => m.Name == name)?.ItemId;
    }

    private static FarmObjectDelta? ReadBody(NetReader r, NetMask fields, NetVersion clock,
        long player, string location)
    {
        if (!fields.Has(16) || !fields.Only(16, 19, 21, 22) ||
            !NetDictionary.Single(ref r, out var operation)) return null;
        if (location is not ("Farm" or "Cabin") && operation != NetEdit.Remove) return null;
        var tile = new Position(r.Single(), r.Single());
        if (tile.X != Math.Truncate(tile.X) || tile.Y != Math.Truncate(tile.Y) ||
            !WarpRequest.InBounds(location, tile)) return null;
        var creation = r.Version();
        if (!r.Valid || creation.Host > clock.Host || creation.Client > clock.Client) return null;
        ObjectAction action;
        string? item = null;
        string? rule = null;
        ItemQuality quality = ItemQuality.Normal;
        LocationDelta? till = null;
        DropDelta? debris = null;
        if (operation != NetEdit.Remove && !fields.Only(16, 22)) return null;
        if (operation == NetEdit.Add)
        {
            if (creation.Client == 0) return null;
            var head = r;
            if (head.Version() != default) return null;
            string type = head.String(32);
            if (type == "StardewValley.Fence")
            {
                if (location != "Farm" || LobbyProtocol.ReadNewFence(ref head, tile) is not { } fence ||
                    head.Count(0) != 0 || fields.Has(22) && !LocationDelta.SkipAudio(ref head) || !head.End) return null;
                return new(clock, tile, creation, ObjectAction.Place, fence);
            }
            item = type switch
            {
                "StardewValley.Objects.Sign" => "sign",
                "StardewValley.Object" => ReadMachine(ref head),
                _ => null
            };
            if (item == null) return null;
            using var buffer = new MemoryStream();
            using var w = new BinaryWriter(buffer);
            var placed = new WorldObjectState("", location, tile, new(item, 1));
            LobbyProtocol.WriteObjectAt(w, placed, player);
            int length = checked((int)buffer.Length);
            var empty = r;
            if (empty.Take(length).SequenceEqual(buffer.GetBuffer().AsSpan(0, length))) r = empty;
            else if (item != "bee-house" || location != "Farm" || !LobbyProtocol.ReadNewHive(ref r, placed, player)) return null;
            if (r.Count(0) != 0) return null;
            action = ObjectAction.Place;
        }
        else if (operation == NetEdit.Remove)
        {
            if (r.Count(0) != 0) return null;
            if (fields.Has(19))
            {
                till = LocationDelta.ReadTerrain(ref r, clock);
                if (till is not { Add: true } || till.Tile != tile) return null;
            }
            if (fields.Has(21))
            {
                debris = DropDelta.ReadDebris(ref r, player, clock);
                if (debris?.Item is not { Quantity: 1 } icon || icon.Id is not ("sign" or "gate" or "fence") &&
                    !Workshop.ByItem.ContainsKey(icon.Id)) return null;
            }
            action = ObjectAction.Remove;
        }
        else
        {
            var update = r.Block();
            if (update.Boolean()) return null;
            var body = update.Block();
            if (!update.End) return null;
            var head = body;
            byte width = head.Byte();
            if (width == NetSchema.Sign)
            {
                var sign = body.Fields(NetSchema.Sign);
                if (!sign.Only(42, 43) || !sign.Has(42) ||
                    !InventoryDelta.ReadRef(ref body, clock, out var icon) || icon is { Quantity: not 1 } ||
                    sign.Has(43) && body.Int32() != LobbyProtocol.SignType(icon?.Id) ||
                    !body.End || fields.Has(22) && !LocationDelta.SkipAudio(ref r) || !r.End) return null;
                return new(clock, tile, creation, ObjectAction.Display) { Icon = icon };
            }
            if (width == NetSchema.Fence)
            {
                if (location != "Farm" || LobbyProtocol.ReadFenceAction(ref body) is not { } actionHint ||
                    !body.End || fields.Has(22) && !LocationDelta.SkipAudio(ref r) || !r.End) return null;
                return new(clock, tile, creation, actionHint);
            }
            var mask = body.Fields(42);
            if (!mask.Has(30)) return null;
            if (mask.Only(26, 27, 30))
            {
                if (mask.Has(26) && body.Boolean() || mask.Has(27) && body.Boolean() ||
                    !InventoryDelta.ReadRef(ref body, clock, out var empty) || empty != null) return null;
                action = ObjectAction.Collect;
            }
            else if (mask.Only(26, 27, 30, 32, 33) && mask.Has(26) && mask.Has(27) && mask.Has(32) && mask.Has(33))
            {
                // The vanilla harvest immediately starts its next batch. Ignore
                // its duration and use the server's season-aware day counter.
                if (body.Boolean() || body.Boolean() || !InventoryDelta.ReadRef(ref body, clock, out var honey) ||
                    honey is not { Id: "cc-340", Quantity: 1, Quality: ItemQuality.Normal } ||
                    !body.Boolean() || body.String(16) != "Default" || body.Int32() <= 0) return null;
                action = ObjectAction.HarvestHive;
            }
            else if (mask.Only(30, 31, 32, 33) && mask.Has(31) && mask.Has(32) && mask.Has(33))
            {
                // Do not adopt the client's predicted output, price, processing time or recipe.
                if (!body.Boolean()) return null;
                var predicted = body.Block();
                var version = predicted.Version();
                if (version == default || version.Host > clock.Host || version.Client > clock.Client ||
                    predicted.String(64) is not ("StardewValley.Objects.ColoredObject" or "StardewValley.Object") ||
                    predicted.Left is < 100 or > 512 ||
                    !InventoryDelta.ReadRef(ref body, clock, out var input) || input == null || !body.Boolean()) return null;
                rule = body.String(64);
                if (body.Int32() <= 0 || !MachineRecipe.All.Any(recipe => recipe.InputId == input.Id &&
                    (recipe.Rule ?? "Default_Pickled") == rule)) return null;
                action = ObjectAction.Insert;
                item = input.Id;
                quality = input.Quality;
            }
            else return null;
            if (!body.End) return null;
        }
        if (fields.Has(22) && !LocationDelta.SkipAudio(ref r)) return null;
        return r.End ? new(clock, tile, creation, action, item, till, debris) { Quality = quality, Rule = rule } : null;
    }
}

internal static partial class LobbyProtocol
{
    internal static bool VisibleObject(WorldObjectState obj) => obj.LocationId is "Farm" or "Cabin" &&
        WarpRequest.InBounds(obj.LocationId, obj.Position) && (obj.ReturnItem.DefinitionId is "sign" or "fence" or "gate" ||
            Workshop.ByItem.ContainsKey(obj.ReturnItem.DefinitionId)) &&
        (obj.Machine?.Batch is not { } batch || Mapped(batch.Input) && Mapped(batch.Output));

    internal static int SignType(string? id) => id switch
    {
        null => 0,
        "hat" => 2,
        "ring" => 4,
        _ => Objects.GetValueOrDefault(id)?.Category == -9 ? 3 : 1
    };

    private static ItemStack? SignItem(SignDisplay? icon)
    {
        if (icon == null) return null;
        var item = new ItemStack(icon.DefinitionId, 1, icon.Quality,
            icon.UpgradeLevel == 0 ? null : new(Guid.Empty, icon.UpgradeLevel));
        return Mapped(item) ? item : null;
    }

    private static int Minutes(ProcessingBatch? batch) => batch?.MinutesLeft ?? 0;

    // In season the client creates a pending batch directly in the initial
    // placement, without an enclosing length. Validate it but never import it.
    internal static bool ReadNewHive(ref NetReader r, WorldObjectState obj, long player)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        WritePlacedHeader(writer, obj, player, false);
        int size = checked((int)buffer.Length);
        if (!r.Take(size).SequenceEqual(buffer.GetBuffer().AsSpan(0, size))) return false;
        const int wildHoneyLength = 155; // 1.6.15 unqualified parent "-1", no flower
        var predicted = new NetReader(r.Take(wildHoneyLength));
        return ReadHint(ref predicted, default, out var honey) &&
            honey is { Id: "cc-340", Quantity: 1, Quality: ItemQuality.Normal } && r.Int16() == 0 &&
            r.Boolean() && r.String(16) == "Default" && r.Int32() > 0 &&
            r.Int32() == (int)obj.Position.X * 64 && r.Int32() == (int)obj.Position.Y * 64 &&
            r.Int32() == 64 && r.Int32() == 64 && r.Int64() == 0 && r.Valid;
    }

    private static void WritePlacedHeader(BinaryWriter w, WorldObjectState obj, long player, bool ready) =>
        WritePlacedHeader(w, obj.ReturnItem, obj.Position, Objects[obj.ReturnItem.DefinitionId], player,
            obj.Machine?.Enabled ?? true, ready);

    private static void WritePlacedHeader(BinaryWriter w, ItemStack item, Position tile, ObjectInfo info,
        long player, bool enabled, bool ready)
    {
        bool sign = item.DefinitionId == "sign";
        w.Write((byte)0);
        ItemHeader(w, item, sign ? "Objects.Sign" : "Object", info.Category, info.Name,
            info.Index, info.Index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        w.Write((float)tile.X); w.Write((float)tile.Y);
        w.Write(sign ? 0L : player); Text(w, info.Type);
        w.Write(true); w.Write(true); Zeros(w, 3); w.Write(enabled);
        w.Write(0); w.Write(info.Price); w.Write(info.Edibility); w.Write(0);
        w.Write(true); w.Write(true); w.Write(true);
        w.Write(ready); w.Write(ready); Zeros(w, 2);
    }

    internal static void WriteObjectAt(BinaryWriter w, WorldObjectState obj, long player = 0, TapperView? tap = null)
    {
        if (obj.Fixture is { Kind: FixtureKind.Gate or FixtureKind.Fence } fixture)
        {
            WriteFence(w, obj, fixture);
            return;
        }
        var batch = obj.Machine?.Batch;
        bool ready = tap?.Ready ?? (obj.Machine?.ReadyOutput != null);
        WritePlacedHeader(w, obj, player, ready);
        var tile = obj.Position;
        WriteItem(w, tap?.Output ?? batch?.Output ?? obj.Machine?.Cycle?.Output, default);
        WriteItem(w, batch?.Input, default);
        if (batch == null) w.Write(false);
        else Text(w, MachineRecipe.ById[batch.RecipeId].Rule ?? "Default_Pickled");
        w.Write(tap?.Minutes ?? Minutes(batch));
        w.Write((int)tile.X * 64); w.Write((int)tile.Y * 64); w.Write(64); w.Write(64);
        Zeros(w, 8);
        if (obj.ReturnItem.DefinitionId == "sign")
        {
            var icon = SignItem(obj.Display);
            WriteItem(w, icon, default);
            w.Write(SignType(icon?.DefinitionId));
        }
    }

    internal static byte[] FarmObjectUpdate(WorldObjectState obj, NetEdit operation, NetVersion clock,
        NetVersion creation, WorldObjectState? prior = null, FarmScene scene = default) => Frame(6, w =>
    {
        if (obj.LocationId != scene.Location) throw new ArgumentException("Object is in a different location.");
        scene.Write(w, clock, (root, count) =>
        {
            root.Fields(count, 16);
            root.Edit(operation, creation, key =>
            {
                key.Write((float)obj.Position.X); key.Write((float)obj.Position.Y);
            }, value =>
            {
                if (operation == NetEdit.Add) { WriteObjectAt(value, obj); return; }
                value.Write(false);
                value.Block(body =>
                {
                    if (obj.Fixture is { Kind: FixtureKind.Gate or FixtureKind.Fence } fixture)
                    {
                        body.Fields(NetSchema.Fence, 42, 43, 44, 45, 46);
                        WriteFenceState(body, fixture);
                        return;
                    }
                    if (obj.ReturnItem.DefinitionId == "sign")
                    {
                        var icon = SignItem(obj.Display);
                        body.Fields(NetSchema.Sign, 42, 43);
                        ReplaceItem(body, icon, clock);
                        body.Write(SignType(icon?.DefinitionId));
                        return;
                    }
                    var batch = obj.Machine?.Batch;
                    body.Fields(42, 26, 27, 33);
                    body.Write(batch?.Ready == true);
                    body.Write(batch?.Ready == true);
                    body.Write(Minutes(batch) - Minutes(prior?.Machine?.Batch));
                });
            });
        });
    }, HostId);
}
