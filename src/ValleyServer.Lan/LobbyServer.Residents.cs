using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    // A client may return to a cached room without requesting another full root.
    // Retain a separate revision per room and reset it only with a new baseline.
    private sealed class ResidentSync
    {
        private sealed class Room(IEnumerable<StationaryCharacter> residents, ReplicaClock clock)
        {
            public Dictionary<Guid, StationaryCharacter> Last { get; } = residents.ToDictionary(r => r.Key);
            public ReplicaClock Clock { get; } = clock;
        }

        private readonly Dictionary<string, Room> rooms = new(StringComparer.Ordinal);
        private ReplicaClock stop = new();
        private NetVersion? driver; // null if absent, default version if present in the baseline

        public void Reset(EntryMapSnapshot snapshot, ReplicaClock clock)
        {
            string id = snapshot.ResumeLocationId;
            if (id == "BusStop")
            {
                stop = clock;
                driver = snapshot.State.Restoration.BusReady && PassengerRoute.PamOnDuty(snapshot.State.Calendar)
                    ? new NetVersion() : null;
            }
            var residents = ResidentSchedule.ResidentsAt(id, snapshot.State.Calendar, snapshot.State.Conditions);
            if (!residents.IsEmpty) rooms[id] = new(residents, clock);
        }

        public bool Publish(string id, Calendar date, DailyConditions conditions, bool busReady, Func<byte[], bool> send)
        {
            if (id == "BusStop")
            {
                bool onDuty = busReady && PassengerRoute.PamOnDuty(date);
                if (onDuty == driver.HasValue) return true;
                if (!stop.Send(tick => send(LobbyProtocol.DriverShift(tick, onDuty, driver ?? new(tick, 0))))) return false;
                driver = onDuty ? new NetVersion(stop.Sent, 0) : null;
                return true;
            }
            if (!rooms.TryGetValue(id, out var room)) return true;
            foreach (var current in ResidentSchedule.ResidentsAt(id, date, conditions))
            {
                if (room.Last[current.Key] == current) continue;
                if (!room.Clock.Send(tick => send(LobbyProtocol.ResidentMove(id, current, tick)))) return false;
                room.Last[current.Key] = current;
            }
            return true;
        }
    }

    private bool SyncResident(NetConnection connection, PeerSession session, string scene) =>
        session.Residents.Publish(scene, session.Date, session.Conditions!,
            session.Private?.Restoration.BusReady == true, packet => Send(connection, packet));
}
