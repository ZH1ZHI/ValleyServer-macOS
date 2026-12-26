using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    internal static bool VisibleForage(MapForage pile) =>
        pile.Node is { LocationId: not "Cabin", Kind: ResourceNodeKind.Forage } &&
        WarpRequest.InBounds(pile.Node.LocationId, pile.Node.Position) &&
        (pile.Reward.DefinitionId is "wood" or "stone" or "turnip-seed" or "bean-seed" or "turnip" or "bean" ||
         pile.Reward.DefinitionId is "cc-770" or "cc-92" or "cc-330" or "cc-881" or "cc-851" or "cc-852" or "cc-719" ||
         SpecialCrop.Seeds.ContainsKey(pile.Reward.DefinitionId) || BundleForage.ByItem.ContainsKey(pile.Reward.DefinitionId));

    private static void WriteForage(BinaryWriter w, MapForage pile)
    {
        w.Write((byte)0);
        WriteBasicObject(w, pile.Reward, pile.Node.Position);
    }

    internal static byte[] ForageEdit(MapForage pile, NetEdit edit, NetVersion clock, NetVersion creation) =>
        Frame(6, w =>
        {
            string location = pile.Node.LocationId;
            w.Write(false);
            w.Write(location);
            w.Root(clock, root =>
            {
                root.Fields(ClientMap.Supported[location].FieldCount, 16);
                root.Edit(edit, creation, key =>
                {
                    key.Write((float)pile.Node.Position.X);
                    key.Write((float)pile.Node.Position.Y);
                }, value => WriteForage(value, pile));
            });
        }, HostId);
}
