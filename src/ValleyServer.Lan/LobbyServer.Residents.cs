using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // A client may return to a cached room without requesting another full root.
    // Retain a separate revision per room and reset it only with a new baseline.
    private sealed class ResidentSync
    {
        private sealed class Room(StationaryCharacter resident)
        {
            public StationaryCharacter Last { get; set; } = resident;
            public ReplicaClock Clock { get; } = new();
        }

        private readonly Dictionary<string, Room> rooms = new(StringComparer.Ordinal);

        public void Reset(EntryMapSnapshot snapshot)
        {
            string id = snapshot.ResumeLocationId;
            if (ResidentSchedule.ResidentAt(id, snapshot.State.Calendar, snapshot.State.Conditions) is { } resident)
                rooms[id] = new(resident);
        }

        public bool Publish(string id, Calendar date, DailyConditions conditions, Func<byte[], bool> send)
        {
            if (!rooms.TryGetValue(id, out var room)) return true;
            var current = ResidentSchedule.ResidentAt(id, date, conditions);
            if (current == null || current == room.Last) return true;
            if (!room.Clock.Send(tick => send(LobbyProtocol.ResidentMove(id, current, tick)))) return false;
            room.Last = current;
            return true;
        }
    }

    private bool SyncResident(NetConnection connection, PeerSession session, string scene) =>
        session.Residents.Publish(scene, session.Date, session.Conditions!, packet => Send(connection, packet));
}
