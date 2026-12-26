using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private sealed record LivestockOrder(AnimalPurchase Input, long Version, long Epoch,
        long BagVersion, long WalletVersion, long Started)
    {
        public bool Expired(OnlinePlayer actor, PrivatePlayerState? state, long now) =>
            actor.LocationId != "AnimalShop" || actor.MovementEpoch != Epoch ||
            state?.Backpack.Version != BagVersion || now - Started > 5000;
    }

    private async Task<bool> ApplyLivestockOrderAsync(NetConnection source, PeerSession session, OnlinePlayer actor,
        AnimalPurchase input)
    {
        var farm = session.Farm;
        var target = input.Target;
        if (!farm.Houses.TryGet(target.Home, out var house) || target.Creation != house.Creation ||
            !farm.Clock.Accept(target.Clock.Client, target.Clock.Host)) return true;
        if (actor.LocationId != "AnimalShop" || session.Private == null ||
            await engine.GetActiveMapsAsync(session.Id, actor.PlayerId) is not { } maps) return true;
        // Never remove a real resident, even from a single peer's view.
        if (maps.Herd.Any(a => Ranch.NetworkId(a.Id) == input.TemporaryId))
            return await ReplaceFarmAsync(source, session, actor, maps, false);
        var residents = maps.Herd.Where(a => a.HomeId == target.Home).ToArray();
        if (!farm.Clock.Send(tick => Send(source,
            LobbyProtocol.UndoAnimal(house.State, residents, input, new(tick, target.Clock.Client))))) return false;
        if (!CanExchange(session) || target.Clock.Host < house.LastSent || session.Livestock != null ||
            !input.Species.Accepts(house.State) || !AnimalState.ValidName(input.Name) ||
            input.ListCapacity != Math.Max(10, house.State.Capacity) ||
            input.Residents != residents.Length + 1 || input.Residents > house.State.Capacity)
        {
            CancelSale(session);
            return true;
        }
        session.Livestock = new(input, house.Revision, actor.MovementEpoch, session.Private.Backpack.Version,
            maps.WalletVersion, tradeClock.ElapsedMilliseconds);
        await TryBuyAnimalAsync(session, actor);
        return true;
    }

    private async Task TryBuyAnimalAsync(PeerSession session, OnlinePlayer actor)
    {
        if (session.Livestock is not { } order || session.Sale is not { } bill) return;
        CancelSale(session);
        var input = order.Input;
        long now = tradeClock.ElapsedMilliseconds;
        if (order.Expired(actor, session.Private, now) || bill.Expired(actor, session.Private, now) ||
            now - bill.Started > 5000 || !CanExchange(session) || bill.Order != null || bill.Combined ||
            bill.Stock != null || bill.Prediction != -input.Species.Price) return;
        var result = await engine.ExecuteAsync(new BuyAnimal(session.Id, input.Target.Home, order.Version,
            order.Epoch, input.Species.Kind, order.WalletVersion) { Name = input.Name });
        if (result.Kind == ResultKind.Applied) checkpoints?.Request("ranch purchase");
    }
}
