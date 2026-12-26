using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task ApplyCraftAsync(PeerSession session, OnlinePlayer actor, FarmerDelta delta, CraftDelta edit)
    {
        var recipe = session.Recipes.Request(edit, out int count);
        if (recipe == null || session.Private is not { } state || delta.Acknowledged < session.BagSent ||
            session.Chest != null || session.Drag != null || !CraftBook.Available(state, recipe)) return;

        // Price each material independently. A pending single-stack loss can
        // describe only a one-material recipe, never a partial machine order.
        var bag = state.Backpack;
        var costs = recipe.Ingredients.Select(m => new ItemHint(m.DefinitionId, m.Quality, m.Quantity * count)).ToArray();
        var output = new ItemHint(recipe.Output.DefinitionId, recipe.Output.Quality, recipe.Output.Quantity * count);
        if (session.Discard is { } pending && (pending.Spawn != null || costs.Length != 1 || pending.Item != costs[0] ||
            pending.Version != bag.Version || Expired(pending, actor))) return;
        if (!CraftBook.Matches(bag, delta.Items, costs, output, session.Discard != null)) return;
        session.Discard = null;
        await engine.ExecuteAsync(new CraftItem(session.Id, recipe.Id, count, bag.Version)
        {
            VisibleSlots = LobbyProtocol.SlotCount(bag)
        });
    }
}
