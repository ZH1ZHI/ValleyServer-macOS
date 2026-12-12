using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private async Task ApplyCraftAsync(PeerSession session, OnlinePlayer actor, FarmerDelta delta, CraftDelta edit)
    {
        var recipe = session.Recipes.Request(edit, out int count);
        if (recipe == null || session.Private is not { } state || delta.Acknowledged < session.BagSent ||
            session.Chest != null || session.Drag != null || !state.KnownRecipes.Contains(recipe.Id)) return;

        // These mapped recipes each consume one kind of stackable material.
        // A loss from an earlier packet remains tentative until this request.
        var bag = state.Backpack;
        var material = recipe.Ingredients.Single();
        var cost = new ItemHint(material.DefinitionId, material.Quality, material.Quantity * count);
        var output = new ItemHint(recipe.Output.DefinitionId, recipe.Output.Quality, recipe.Output.Quantity * count);
        if (session.Discard is { } pending && (pending.Spawn != null || pending.Item != cost ||
            pending.Version != bag.Version || Expired(pending, actor))) return;
        if (!CraftBook.Matches(bag, delta.Items, cost, output, session.Discard != null)) return;
        session.Discard = null;
        await engine.ExecuteAsync(new CraftItem(session.Id, recipe.Id, count, bag.Version)
        {
            VisibleSlots = LobbyProtocol.SlotCount(bag)
        });
    }
}
