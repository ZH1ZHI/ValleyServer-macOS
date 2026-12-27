using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // A client can report the note only after the host gave this session its
    // lock. Revalidate position, current map and personal progress in the engine.
    private async Task ProjectSignalAsync(NetConnection connection, PeerSession session, OnlinePlayer actor, FarmerDelta delta)
    {
        if (delta.SawScroll && actor.LocationId == "CommunityCenter" && session.NoteEpoch == actor.MovementEpoch)
        {
            session.NoteEpoch = null;
            var seen = await engine.InspectScrollAsync(session.Id, actor.MovementEpoch);
            if (seen.Kind != ResultKind.Applied) return;
            checkpoints?.Request("community scroll");
            Send(connection, LobbyProtocol.Notice(actor.PlayerId,
                "Visit the Wizard after his invitation / 次日收到邀请后拜访法师"));
        }
        if (delta.LearnedScript && actor.LocationId == "WizardHouse")
        {
            var learned = await engine.LearnScrollAsync(session.Id, actor.MovementEpoch);
            if (learned.Kind != ResultKind.Applied) return;
            session.CorrectPlayer = true;
            checkpoints?.Request("wizard visit");
            Send(connection, LobbyProtocol.Notice(actor.PlayerId,
                "You can read the notes / 现在可以阅读社区中心的卷轴"));
        }
    }
}

internal static partial class LobbyProtocol
{
    private static void TravelMail(NetChanges fields, PrivatePlayerState? prior, PrivatePlayerState next,
        string? opened)
    {
        if (opened == null && prior != null && prior.DayId == next.DayId &&
            prior.Restoration.Version == next.Restoration.Version) return;
        if (next.Restoration.CanRead(next.PlayerId) && prior?.Restoration.CanRead(next.PlayerId) != true)
            fields.Add(62, w => AddSetEntries(w, ["112"]));

        // The team revision also advances when somebody else reads a scroll
        // or donates. Keep unrelated mail edits out of an open note menu.
        var mail = TravelMailFor(next);
        if (mail.Count != 0 && prior != null && prior.DayId == next.DayId)
            mail.RemoveAll(TravelMailFor(prior).Contains);
        if (mail.Count != 0 || opened != null) fields.Add(58, w => AddSetEntries(w, mail, opened));
    }

    private static List<string> TravelMailFor(PrivatePlayerState next)
    {
        var state = next.Restoration;
        var mail = SharedTravelMail(state);
        if (state.HasWizardInvitation(next.PlayerId, next.DayId))
        {
            mail.Add("seenJunimoNote");
            mail.Add("wizardJunimoNote");
        }
        if (state.CanRead(next.PlayerId)) mail.Add("canReadJunimoText");
        if (state.BoatPassengers.Contains(next.PlayerId)) mail.Add("seenBoatJourney");
        return mail;
    }

    private static void AddSetEntries(BinaryWriter w, IReadOnlyList<string> entries, string? remove = null)
    {
        w.Write7BitEncodedInt(entries.Count + (remove == null ? 0 : 1));
        if (remove != null)
        {
            // Do not leave server-only keys in the vanilla letter collection.
            w.Write(true);
            Text(w, remove);
        }
        foreach (string entry in entries)
        {
            w.Write(false); // add
            Text(w, entry);
        }
    }
}
