"""Test the restart checks without any local game files."""
import copy
import json
import unittest

from local_capacity import all_closed, verify_farm, released_clock


class LocalCapacityTests(unittest.TestCase):
    def setUp(self):
        self.original = {
            "WorldId": "a", "Calendar": {"DayId": 113, "TimeOfDay": 620},
            "Revision": 5, "Players": [{"Id": i, "HomeLocationId": f"cabin{i}"}
                                      for i in range(1, 9)],
            "Wallet": {"Gold": 15}, "Entities": {"Inventories": [{"Slots": [1]}]},
            "Orders": [], "Bonds": [], "ItemFlows": [], "Shipping": {}, "Community": {},
        }
        self.resumed = copy.deepcopy(self.original)
        self.resumed["Revision"] += 1
        self.resumed["Players"].reverse()
        self.resumed["Calendar"]["TimeOfDay"] += 10

    def test_preserves_roster_and_farm_after_reconnect(self):
        verify_farm(self.original, 8, 112)
        verify_farm(self.resumed, 8, 112, self.original)

    def test_rejects_rollback_replacement_and_changed_inventory(self):
        for key, value in (("WorldId", "b"), ("Revision", 5), ("Players", []),
                           ("Calendar", {"DayId": 112}), ("Entities", {}), ("Wallet", {})):
            with self.subTest(key=key), self.assertRaises(RuntimeError):
                verify_farm(dict(self.resumed, **{key: value}), 8, 112, self.original)
        self.resumed["Players"][0]["HomeLocationId"] = "cabin1"
        with self.assertRaises(RuntimeError):
            verify_farm(self.resumed, 8, 112, self.original)

    def test_loss_requires_full_roster_then_fresh_empty_heartbeat_and_closed_lobbies(self):
        def beat(n, world="farm"):
            return "@valley " + json.dumps(dict(event="status", worldId=world, online=n,
                                                maxPlayers=8, time=620)) + "\n"

        joined = beat(0) + "Lobby abc opened, 8 available farmhands\n" + beat(8)
        self.assertIsNone(released_clock(joined + beat(0), "farm", 8))
        closed = joined + "Lobby abc closed\n"
        self.assertIsNone(released_clock(closed + beat(1), "farm", 8))
        self.assertIsNone(released_clock(closed + beat(0).rstrip(), "farm", 8))
        self.assertIsNone(released_clock(closed.replace(beat(8), beat(7)) + beat(0), "farm", 8))
        self.assertEqual(released_clock(closed + beat(0), "farm", 8), 620)
        with self.assertRaises(RuntimeError):
            released_clock(closed + beat(0, "other"), "farm", 8)

    def test_waits_for_every_lobby_including_reconnects(self):
        history = "Lobby aaa opened, 1 available farmhands\nLobby aaa closed\n"
        self.assertFalse(all_closed(""))
        self.assertTrue(all_closed(history))
        history += "Lobby bbb opened, 1 available farmhands\n"
        self.assertFalse(all_closed(history))
        self.assertFalse(all_closed(history + "Lobby aaa closed\n"))
        self.assertTrue(all_closed(history + "Lobby bbb closed\n"))


if __name__ == "__main__":
    unittest.main()
