"""Test the restart checks without any local game files."""
import copy
import unittest

from local_capacity import all_closed, verify_farm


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
