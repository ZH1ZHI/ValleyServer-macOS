using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // The three roots can arrive in any order. Only a freshly granted lock
    // gives their holder one attempt, against the same bag, wallet and map.
    internal sealed class BuildOrder(long epoch, long bagVersion, long walletVersion, long started, uint grant)
    {
        public long WalletVersion => walletVersion;
        public uint Grant => grant;
        public CarpenterTeam? Team { get; set; }
        public ConstructionSite? Site { get; set; }
        public UpgradeProposal? Upgrade { get; set; }
        public long Revision { get; set; }
        public (int Wood, int Stone)? Materials { get; set; }

        public bool Expired(OnlinePlayer actor, PrivatePlayerState? state, long now) =>
            actor.MovementEpoch != epoch || actor.LocationId != "ScienceHouse" ||
            state?.Backpack.Version != bagVersion || now - started > 5000;

        public bool Matches() => Site is { } site && Team is { } bill &&
            site.ObjectId == bill.ObjectId && Ranch.Next(site.Kind, 0) is { } expected &&
            expected.Gold == bill.Cost && Materials == (expected.Wood, expected.Stone);
    }

    private static void CancelConstruction(PeerSession session)
    {
        if (session.Construction?.Materials != null) session.CorrectPlayer = true;
        if (session.Construction is { Grant: 0 }) CancelSale(session);
        session.Construction = null;
    }

    private async Task<bool> ApplyBuildTeamAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        PrivatePlayerState state, CarpenterTeam input)
    {
        var team = session.Team;
        if (!team.Accept(input.Clock.Client, input.Clock.Host)) return true;
        if (input.Request)
        {
            long now = tradeClock.ElapsedMilliseconds;
            if (session.Construction == null && !sessions.Values.Any(s => s.Construction is { Grant: > 0 }) &&
                CanExchange(session) &&
                session.Sale == null && ServerEngine.CheckCarpenter(actor, session.Date) == ErrorCode.None &&
                await engine.GetActiveMapsAsync(session.Id, actor.PlayerId) is { } maps)
            {
                if (!Lock(actor.PlayerId)) return false;
                session.Construction = new(actor.MovementEpoch, state.Backpack.Version, maps.WalletVersion, now, team.Sent);
                return true;
            }
            // Let the native mutex callback see a competing owner.
            return Lock(LobbyProtocol.HostId) && Lock(-1);
        }
        if (input.Cost > 0 && !team.Send(tick => Send(source, LobbyProtocol.MoneyUpdate(
            state with { Gold = 0 }, state with { Gold = input.Cost }, new(tick, input.Clock.Client),
            session.PersonalWallet)))) return false;
        if (session.Construction is not { Grant: > 0 } order || input.Clock.Host < order.Grant) return true;
        if (input.Cost == 0 || order.Team != null) CancelConstruction(session);
        else
        {
            order.Team = input;
            await TryBuildAsync(session, actor, order);
        }
        return true;

        bool Lock(long owner) => team.Send(tick => Send(source,
            LobbyProtocol.BuildLock(new(tick, input.Clock.Client), owner)));
    }

    private async Task<bool> ApplyBuildSiteAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        ConstructionSite site)
    {
        var farm = session.Farm;
        if (!farm.Clock.Accept(site.Clock.Client, site.Clock.Host)) return true;
        if (farm.Houses.TryGet(site.Key, out _) || site.Key == FarmScene.BuildingId(session.WorldId, true) ||
            site.Key == FarmScene.BuildingId(session.WorldId, false) ||
            site.Key == FarmScene.BuildingId(session.WorldId, "greenhouse"))
        {
            session.CorrectPlayer = true;
            return await engine.GetActiveMapsAsync(session.Id, actor.PlayerId) is { } snapshot &&
                await ReplaceFarmAsync(source, session, actor, snapshot, false);
        }
        // Remove only the sender's ephemeral key. The engine creates a
        // different, permanent ID on success and publishes it to everybody.
        if (!farm.Clock.Send(tick => Send(source, LobbyProtocol.UndoPlacement(site,
            new(tick, site.Clock.Client))))) return false;
        if (session.Construction is not { Grant: > 0 } order) return true;
        if (order.Site != null) CancelConstruction(session);
        else
        {
            order.Site = site;
            await TryBuildAsync(session, actor, order);
        }
        return true;
    }

    internal static (int Wood, int Stone)? BuildingMaterials(InventoryState bag, InventoryDelta input)
    {
        int visible = LobbyProtocol.SlotCount(bag);
        if (input.Size != visible || input.Cursor != null || input.Worn.Count != 0 ||
            input.RefillSlot.HasValue || input.Rod != null) return null;
        int wood = 0, stone = 0;
        foreach (int slot in input.Replaced.Keys.Concat(input.Counts.Keys))
        {
            if ((uint)slot >= Math.Min(visible, bag.Slots.Length)) return null;
            var stack = bag.Slots[slot];
            int left;
            if (input.Replaced.TryGetValue(slot, out var next))
            {
                if (input.Counts.ContainsKey(slot)) return null;
                if (stack == null && next == null) continue;
                if (stack == null || next != null && !next.Matches(stack)) return null;
                left = next?.Quantity ?? 0;
            }
            else left = input.Counts[slot];
            if (stack is not { Instance: null, Quality: ItemQuality.Normal } || left < 0 || left >= stack.Quantity)
                return null;
            if (stack.DefinitionId == "wood") wood += stack.Quantity - left;
            else if (stack.DefinitionId == "stone") stone += stack.Quantity - left;
            else return null;
        }
        // A well uses only stone. The assembled order must still match the exact recipe.
        return stone > 0 && (wood > 0 || stone == Ranch.Next(BuildingKind.Well, 0)?.Stone)
            ? (wood, stone) : null;
    }

    private async Task<bool> ApplyBuildItemsAsync(PeerSession session, OnlinePlayer actor, FarmerDelta delta)
    {
        if (session.Private is not { } state || actor.LocationId != "ScienceHouse") return false;
        var proposed = BuildingMaterials(state.Backpack, delta.Items!);
        if (session.Construction == null && (proposed == null || !session.Farm.Houses.Entries.Any(e =>
                e.Value.State is { Level: > 0, Project: null } house &&
                Ranch.Next(house.Kind, house.Level) is { } cost && proposed == (cost.Wood, cost.Stone)) ||
            await StartUpgradeAsync(session, actor) == null)) return false;
        var order = session.Construction!;
        if (delta.Acknowledged < session.BagSent || order.Materials != null || proposed is not { } materials)
        {
            CancelConstruction(session);
            session.CorrectPlayer = true;
            return true;
        }
        order.Materials = materials;
        if (order.Grant == 0) await TryUpgradeAsync(session, actor, order);
        else await TryBuildAsync(session, actor, order);
        return true;
    }

    private async Task<BuildOrder?> StartUpgradeAsync(PeerSession session, OnlinePlayer actor)
    {
        if (!CanExchange(session) || session.Construction != null ||
            ServerEngine.CheckCarpenter(actor, session.Date) != ErrorCode.None ||
            await engine.GetActiveMapsAsync(session.Id, actor.PlayerId) is not { } maps) return null;
        return session.Construction = new(actor.MovementEpoch, session.Private!.Backpack.Version,
            maps.WalletVersion, tradeClock.ElapsedMilliseconds, 0);
    }

    private async Task<bool> ApplyUpgradeAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        UpgradeProposal proposal)
    {
        var target = proposal.Target;
        var farm = session.Farm;
        if (!farm.Houses.TryGet(target.Home, out var prior) || prior.Creation != target.Creation ||
            !farm.Clock.Accept(target.Clock.Client, target.Clock.Host)) return true;
        // Undo even if someone else just ordered this upgrade. A successful
        // transaction later publishes one authoritative edit to every peer.
        if (!farm.Clock.Send(tick => Send(source, LobbyProtocol.UpgradeEdit(prior.State,
            new(tick, target.Clock.Client), prior.Creation)))) return false;
        if (target.Clock.Host < prior.LastSent || proposal.Price(prior.State) == null ||
            (session.Construction ?? await StartUpgradeAsync(session, actor)) is not { Grant: 0, Upgrade: null } order)
        {
            CancelConstruction(session);
            CancelSale(session);
            return true;
        }
        order.Upgrade = proposal;
        order.Revision = prior.Revision;
        await TryUpgradeAsync(session, actor, order);
        return true;
    }

    private async Task TryUpgradeAsync(PeerSession session, OnlinePlayer actor, BuildOrder order)
    {
        if (order.Upgrade is not { } target || order.Materials == null || session.Sale is not { } bill) return;
        CancelConstruction(session);
        long now = tradeClock.ElapsedMilliseconds;
        if (order.Expired(actor, session.Private, now) || bill.Expired(actor, session.Private, now) ||
            now - bill.Started > 5000 || bill.Order != null || bill.Stock != null || bill.Combined || !CanExchange(session) ||
            await engine.GetActiveMapsAsync(session.Id, actor.PlayerId) is not { } maps ||
            maps.WalletVersion != order.WalletVersion ||
            maps.Ranches.FirstOrDefault(b => b.Id == target.Target.Home) is not { } current ||
            current.Version != order.Revision || target.Price(current) is not { } price ||
            bill.Prediction != -price.Gold || order.Materials != (price.Wood, price.Stone)) return;
        await OrderConstructionAsync(session, actor, maps, session.Private!, current.Origin, null);
    }

    private async Task TryBuildAsync(PeerSession session, OnlinePlayer actor, BuildOrder order)
    {
        if (order.Site is not { } site || order.Team == null || order.Materials == null) return;
        CancelConstruction(session);
        if (!order.Matches() || order.Expired(actor, session.Private, tradeClock.ElapsedMilliseconds) ||
            !CanExchange(session) || session.Sale != null ||
            await engine.GetActiveMapsAsync(session.Id, actor.PlayerId) is not { } maps ||
            maps.WalletVersion != order.WalletVersion) return;
        await OrderConstructionAsync(session, actor, maps, session.Private!, site.Tile, site.Kind);
    }
}
