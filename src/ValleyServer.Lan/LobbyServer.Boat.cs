using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// The original repair dialog emits a chat announcement, shared mail, then a
// predicted inventory edit. Only these three exact mail envelopes are requests.
// Neither the chat text, the client inventory nor arbitrary mail grants progress.
internal static class BoatRepair
{
    internal static int? Read(ReadOnlySpan<byte> packet, long player)
    {
        var r = NetReader.Frame(packet, 22, player, out _);
        string key = r.String(32);
        if (r.Int32() != 0 || !r.Boolean() || !r.End) return null;
        return key switch
        {
            "willyBoatTicketMachine" => 787,
            "willyBoatHull" => 709,
            "willyBoatAnchor" => 337,
            _ => null
        };
    }

    internal static void AppendMail(List<string> mail, RestorationState state)
    {
        if (!state.BoatInvitation) return;
        mail.Add("willyBackRoomInvitation");
        if (state.Repairs.Contains(787)) mail.Add("willyBoatTicketMachine");
        if (state.Repairs.Contains(709)) mail.Add("willyBoatHull");
        if (state.Repairs.Contains(337)) mail.Add("willyBoatAnchor");
        if (state.FerryReady) mail.Add("willyBoatFixed");
    }
}

internal static partial class LobbyProtocol
{
    internal static byte[] HostRepairs(uint tick, RestorationState state)
    {
        var mail = new List<string>();
        BoatRepair.AppendMail(mail, state);
        var fields = new NetChanges(NetSchema.Farmer);
        fields.Add(58, w => AddSetEntries(w, mail));
        return PrivateUpdate(HostId, new(tick, 0), fields);
    }
}

internal sealed partial class LobbyServer
{
    private async Task RepairBoatAsync(PeerSession session, OnlinePlayer actor, int part)
    {
        session.CorrectPlayer = true;
        if (actor.LocationId != "BoatTunnel" || session.Drag != null || session.Discard != null ||
            session.Chest != null || session.Private is not { } player) return;
        var result = await engine.RepairBoatAsync(session.Id, actor.MovementEpoch, part,
            player.Backpack.Version, player.Restoration.Version);
        if (result.Kind != ResultKind.Applied) return;
        checkpoints?.Request("boat repair");
        // The boat checks the host farmer even on another player's client.
        // Replicate the part immediately. The overnight root alone adds the
        // completed-boat marker after all three donations have been settled.
        foreach (var (target, peer) in sessions)
        {
            if (peer.Actor == null ||
                await engine.GetPrivatePlayerStateAsync(peer.Id, peer.Actor.PlayerId) is not { } state) continue;
            peer.Host.Send(tick => Send(target, LobbyProtocol.HostRepairs(tick, state.Restoration)));
            SyncPrivate(target, peer, state, refresh: false);
        }
    }
}
