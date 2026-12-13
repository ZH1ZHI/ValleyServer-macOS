"""Offline evidence checks, including failures that must not count as a successful replay."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from audit_journey import account, checkpoint, counter_orders, report
from forage_journey import verify_nights


class AuditTests(unittest.TestCase):
    def test_restart_must_use_the_previous_generation_and_reverse_logins(self):
        key = "f" * 32
        server = ("Introduced player 2 with 1 scenes from revision 21\n"
                  "Introduced player 1 with 1 scenes from revision 22\n"
                  f"Shutdown saved revision 25 ({key})\n")
        with TemporaryDirectory() as tmp:
            path = Path(tmp) / f"snapshot-{key}.json"
            world = dict(Revision=25, TeamFlags={})
            path.write_text(json.dumps(world))
            self.assertEqual(checkpoint(path.parent, server, 25, 21), world)
            for edited in (server.replace("player 2", "player 1"), server.replace("21", "20"),
                           server.replace("25", "27"), server + server.splitlines()[-1]):
                with self.subTest(log=edited), self.assertRaises(RuntimeError):
                    checkpoint(path.parent, edited, 25, 21)
            path.write_text(json.dumps(dict(world, TeamFlags={"travel.practice": {}})))
            with self.assertRaisesRegex(RuntimeError, "scene test"):
                checkpoint(path.parent, server, 25, 21)

    def test_both_sides_of_each_night(self):
        server = "Overnight sync day 6 for 2 players\nDay 6 resumed for 2 players\n"
        self.assertEqual(verify_nights("spring-scroll", 5, 6, server, "MORNING 6"), 1)
        for host, pair in ((server, "MORNING 7"), (server, ""), (server + server, "MORNING 6"),
                           (server.splitlines()[0], "MORNING 6")):
            with self.subTest(host=host, pair=pair), self.assertRaises(RuntimeError):
                verify_nights("spring-scroll", 5, 6, host, pair)

    def test_donation_identity_grade_and_count(self):
        client = "CHECK player 2 donated (O)24 x5 grade 2 to 3/0"
        flows = [dict(Item=dict(DefinitionId="turnip", Quantity=5, Quality=2),
                      RuleReference="offering:3:0", Change=dict(InventoryId="player:2"))]
        wallet = dict(Gold={}, Version=0)
        account("gold-harvest", client, "", wallet, wallet, flows)
        for part in ("player 2", "24", "x5", "grade 2", "3/0"):
            with self.subTest(part=part), self.assertRaisesRegex(RuntimeError, "donations"):
                account("gold-harvest", client.replace(part, part + "1"), "", wallet, wallet, flows)

    def test_stock_receipt_must_match_same_product(self):
        client = "PURCHASE 1 item (O)613 x2 paid 1400 balance 100"
        flows = [dict(Item=dict(DefinitionId="cc-613"), RuleReference="shop:5:cc-613",
                      Retail=dict(PlayerId=1, UnitPrice=700, Quantity=2))]
        before = dict(Gold={"0": 1500}, Version=2)
        after = dict(Gold={"0": 100}, Version=3)
        account("market-5", client, "", before, after, flows)
        with self.assertRaisesRegex(RuntimeError, "Purchase"):
            account("market-5", client.replace("613", "637"), "", before, after, flows)

    def test_counter_evidence_requires_the_actual_menu(self):
        receipt = dict(Item=dict(DefinitionId="cc-178"),
                       Retail=dict(Shop="AnimalShop", Day=845, UnitPrice=50, PlayerId=2))
        line = "COUNTER AnimalShop 12,15 day 845 item (O)178 unit 50 buyer 2"
        self.assertEqual(counter_orders("", [receipt]), 0)
        self.assertEqual(counter_orders(line, [receipt]), 1)
        for part in ("12,15", "845", "(O)178", "unit 50", "buyer 2"):
            with self.subTest(field=part), self.assertRaises(RuntimeError):
                counter_orders(line.replace(part, part + "0"), [receipt])

    def test_no_second_charge_or_missing_passenger(self):
        server = "".join(f"Player {p}: BoatTunnel -> IslandSouth (21, 43.25)\n"
                         f"Player {p}: IslandSouth -> BoatTunnel (6, 9.25)\n" for p in (1, 2))
        client = ("FERRY IslandSouth {X:21 Y:43.25} gold 500\n"
                  "FERRY BoatTunnel {X:6 Y:9.25} gold 500\n")
        before = dict(Gold={"0": 2500}, Version=8)
        after = dict(Gold={"0": 500}, Version=10)
        account("embark", client, server, before, after, [])
        for host, pair, wallet in ((server, client.replace("gold 500", "gold 0"), after),
                                   (server, client, dict(after, Version=11)),
                                   (server.replace("Player 2", "Player 1"), client, after),
                                   (server.replace("43.25", "43.75"), client, after)):
            with self.subTest(host=host, pair=pair, wallet=wallet), self.assertRaises(RuntimeError):
                account("embark", pair, host, before, wallet, [])

    def test_unfinished_run_is_not_a_pass(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp) / "journey.jsonl"
            path.write_text(json.dumps({"case": "embark"}) + "\n")
            with self.assertRaisesRegex(RuntimeError, "unfinished"):
                report(path.parent)


if __name__ == "__main__":
    unittest.main()
