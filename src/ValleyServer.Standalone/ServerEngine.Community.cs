using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommunityState _community;

    private void UnlockIsland()
    {
        _community = _community with { Island = Guid.NewGuid(), Ferry = true };
        var room = _community.IslandRoom();
        _locations.Add(room.Id, room);
        _members.Add(room.Id, []);
        Broadcast(Emit(new LocationCreated(room)));
        Broadcast(Emit(new WorldAreaUnlocked("island", room, _community.Version)));
        Broadcast(Emit(new WorldRouteChanged("ferry", true, _community.Version)));
    }

    public Task<CommandResult> UpdateRouteAsync(UpdateRoute c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (c.ExpectedVersion != _community.Version) return Reject(ErrorCode.StaleEntity);
        if (_community.Island == null) return Reject(ErrorCode.MissingPrerequisite);
        if (_community.Ferry == c.Enabled) return NoChange();
        _community = _community with { Version = _community.Version + 1, Ferry = c.Enabled };
        _revision++;
        Broadcast(Emit(new WorldRouteChanged("ferry", c.Enabled, _community.Version)));
        return Applied();
    });

    private CommandResult CommunityProject(CommunityCommand c, long id, InventoryState bag)
    {
        var state = _community;
        if (state.Version != c.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        long version = state.Version + 1;
        var next = state with { Version = version };
        switch (c)
        {
            case BuyJojaMembership or PurchaseCommunityUpgrade:
            {
                bool membership = c is BuyJojaMembership;
                if (state.Path != (membership ? DevelopmentPath.Undecided : DevelopmentPath.Membership) || state.Island != null)
                    return Reject(ErrorCode.MissingPrerequisite);
                long expected = c is BuyJojaMembership buy ? buy.ExpectedWalletVersion : ((PurchaseCommunityUpgrade)c).ExpectedWalletVersion;
                if (_wallet.Version != expected) return Reject(ErrorCode.StaleEntity);
                int price = membership ? 100 : 300;
                var error = _wallet.Plan(id, CurrencyKind.Gold, -price, out var wallet);
                if (error != ErrorCode.None) return Reject(error);
                _community = next with { Path = DevelopmentPath.Membership };
                _revision++;
                CommitWallet(wallet, "membership");
                Broadcast(Emit(membership ? new JojaMembershipPurchased(id, price, version) : new CommunityUpgradePurchased(id, price, version)));
                if (!membership) UnlockIsland();
                return Applied();
            }
            case ContributeBundle deposit:
            {
                if (!Enum.IsDefined(deposit.Bundle) || state.Path == DevelopmentPath.Membership) return Reject(ErrorCode.InvalidPhase);
                int slot = deposit.SourceSlot;
                if (slot < 0 || slot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);
                var item = bag.Slots[slot];
                var material = CommunityState.Materials(deposit.Bundle).FirstOrDefault(m => m.DefinitionId == item?.DefinitionId);
                if (material == null || state.Bundles.Any(d => d.Item.DefinitionId == material.DefinitionId)) return Reject(ErrorCode.InvalidPayload);
                var result = ConsumeResource(id, slot, bag.Version, material.DefinitionId, material.Quantity, $"bundle:{deposit.Bundle}", out var cost);
                if (result.Kind != ResultKind.Applied) return result;
                var contribution = new ProjectContribution(cost, id, item! with { Quantity = material.Quantity });
                _community = next with { Path = DevelopmentPath.Community, Bundles = state.Bundles.Add(contribution) };
                Broadcast(Emit(new BundleContributionAdded(deposit.Bundle, contribution, version)));
                if (_community.Complete(deposit.Bundle)) Broadcast(Emit(new BundleCompleted(deposit.Bundle, version)));
                if (_community.Bundles.Length == 4)
                {
                    Broadcast(Emit(new CommunityRoomCompleted("hall", version)));
                    Broadcast(Emit(new CommunityCenterRestored(version)));
                    UnlockIsland();
                }
                return Applied();
            }
            case ClaimBundleReward claim:
            {
                if (!Enum.IsDefined(claim.Bundle) || !state.Complete(claim.Bundle) || state.BundleRewards.ContainsKey(claim.Bundle))
                    return Reject(ErrorCode.MissingPrerequisite);
                var result = GrantReward(id, claim.TargetSlot, bag.Version, CommunityState.Prize(claim.Bundle),
                    $"bundle:reward:{claim.Bundle}", out var receipt);
                if (result.Kind != ResultKind.Applied) return result;
                _community = next with { BundleRewards = state.BundleRewards.Add(claim.Bundle, receipt) };
                Broadcast(Emit(new BundleRewardClaimed(claim.Bundle, receipt, version)));
                return Applied();
            }
            case DonateMuseumItem donate:
            {
                int slot = donate.SourceSlot;
                if (slot < 0 || slot >= bag.Slots.Length || donate.DisplaySlot is < 0 or > 7) return Reject(ErrorCode.InvalidSlot);
                if (bag.Slots[slot] is not { DefinitionId: "ore" or "relic" } item
                    || state.Exhibits.Any(d => d.Item.DefinitionId == item.DefinitionId || d.DisplaySlot == donate.DisplaySlot))
                    return Reject(ErrorCode.InvalidPayload);
                var result = ConsumeResource(id, slot, bag.Version, item.DefinitionId, 1, "museum:donate", out var cost);
                if (result.Kind != ResultKind.Applied) return result;
                var exhibit = new ProjectContribution(cost, id, item with { Quantity = 1 }, donate.DisplaySlot);
                _community = next with { Exhibits = state.Exhibits.Add(exhibit) };
                Broadcast(Emit(new MuseumItemDonated(exhibit, version)));
                return Applied();
            }
            case RearrangeMuseum move:
            {
                if (move.From is < 0 or > 7 || move.To is < 0 or > 7 || !state.Exhibits.Any(d => d.DisplaySlot == move.From))
                    return Reject(ErrorCode.InvalidSlot);
                if (move.To == move.From) return NoChange();
                var exhibits = state.Exhibits.Select(e => e.DisplaySlot == move.From ? e with { DisplaySlot = move.To }
                    : e.DisplaySlot == move.To ? e with { DisplaySlot = move.From } : e).ToImmutableArray();
                _community = next with { Exhibits = exhibits };
                _revision++;
                Broadcast(Emit(new MuseumLayoutChanged(exhibits, version)));
                return Applied();
            }
            case ClaimMuseumReward reward:
            {
                if (state.Exhibits.Length != 2 || state.MuseumReward != null) return Reject(ErrorCode.MissingPrerequisite);
                var result = GrantReward(id, reward.TargetSlot, bag.Version, CommunityState.MuseumPrize, "museum:reward", out var receipt);
                if (result.Kind != ResultKind.Applied) return result;
                _community = next with { MuseumReward = receipt };
                Broadcast(Emit(new MuseumRewardClaimed(receipt, version)));
                return Applied();
            }
            default: return Reject(ErrorCode.InvalidPayload);
        }
    }
}
