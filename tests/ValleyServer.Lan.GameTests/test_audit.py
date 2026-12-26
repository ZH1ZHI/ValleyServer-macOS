"""Offline evidence checks, including failures that must not count as a successful replay."""
import gzip
import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from audit_journey import (account, check_answers, check_menus, checkpoint, checkouts, counter_orders,
                           delivery_dates, material_rows, report)
from forage_journey import verify_nights


class AuditTests(unittest.TestCase):
    def test_stop_archive_survives_rotation_and_rejects_mismatches(self):
        from farm_snapshot import archive_stop
        key = "a" * 32
        server = ("Introduced player 2 with 1 scenes from revision 21\n"
                  "Introduced player 1 with 1 scenes from revision 22\n"
                  f"Shutdown saved revision 25 ({key})\n")
        with TemporaryDirectory() as tmp:
            saved = Path(tmp) / "spring/world"
            saved.mkdir(parents=True)
            path = saved / f"snapshot-{key}.json"
            world = dict(Revision=25, TeamFlags={})
            raw = json.dumps(world, indent=2).encode()
            path.write_bytes(raw)
            sha = hashlib.sha256(raw).hexdigest().upper()
            (saved / "current.json").write_text(json.dumps(dict(Current=dict(File=path.name, Sha256=sha))))
            archive = Path(tmp) / "checkpoints"
            with self.assertRaises(RuntimeError):
                archive_stop(saved, archive, dict(world, Revision=26))
            self.assertEqual(archive_stop(saved, archive, world), sha)
            self.assertEqual(archive_stop(saved, archive, world), sha)
            path.unlink()
            self.assertEqual(checkpoint(saved, server, 25, 21, archive=archive, sha=sha), world)
            path.write_bytes(raw)
            copy = archive / (path.name + ".gz")
            self.assertEqual(gzip.decompress(copy.read_bytes()), raw)
            copy.write_bytes(gzip.compress(b"{}"))
            with self.assertRaises(RuntimeError):
                checkpoint(saved, server, 25, 21, archive=archive, sha=sha)
            with self.assertRaises(RuntimeError):
                archive_stop(saved, archive, world)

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

    def test_day_of_delivery_and_mixed_origins_in_a_single_backpack_slot(self):
        def flow(revision, source, old, added):
            return dict(Kind=int(added < 0), RuleReference=source, WorldRevision=revision,
                        Item=dict(DefinitionId="stone", Quality=0, Quantity=abs(added)),
                        Change=dict(InventoryId="player:2", Slot=1, Before={"Quantity": old} if old else None))

        flows = [flow(2, "forage:Farm:57:20", 5, 39), flow(3, "forage:Mountain:16:37", 44, 55),
                 flow(4, "offering:17:2", 99, -99)]
        client = "MORNING 361\nCHECK player 2 donated (O)390 x99 grade 0 to 17/2\nMORNING 362\n"
        dates = delivery_dates(client, 360, flows)
        self.assertEqual(list(material_rows(flows, dates)), [
            dict(day=361, revision=4, player=2, bundle=17, slot=2, object_id=390, quantity=99,
                 quality="Normal", sources="forage Farm x39 + forage Mountain x55 + starter x5")])
        with self.assertRaisesRegex(RuntimeError, "delivery record"):
            delivery_dates(client + client, 360, flows)
        flows[-1]["Item"]["Quantity"] = 80
        with self.assertRaisesRegex(RuntimeError, "Ambiguous"):
            list(material_rows(flows, dates))

    def test_boat_supplies_do_not_reuse_spent_inventory(self):
        def entry(revision, source, amount, old):
            return dict(Kind=int(amount < 0), RuleReference=source, WorldRevision=revision,
                        Item=dict(DefinitionId="cc-709", Quality=0, Quantity=abs(amount)),
                        Change=dict(InventoryId="player:1", Slot=0, Before={"Quantity": old} if old else None))

        flows = [entry(1, "forage:Woods:54:14", 10, 0), entry(2, "offering:17:3", -10, 10),
                 entry(3, "forage:Woods:54:14", 200, 0), entry(4, "boat:709", -200, 200)]
        client = "DOCK willyBoatHull (O)709 x200 closed until tomorrow\n"
        days = delivery_dates(client, 1000, flows[2:])
        first, last = material_rows(flows, {**days, 2: 360})
        self.assertEqual((first["sources"], last["sources"]), ("forage Woods x10", "forage Woods x200"))
        self.assertEqual((last["day"], last["bundle"]), (1000, "boat"))
        with self.assertRaisesRegex(RuntimeError, "Wrong dock part"):
            delivery_dates(client.replace("Hull", "Anchor"), 1000, flows[2:])

    def test_bamboo_pole_uses_a_tool_identifier_on_all_three_receipts(self):
        flows = [dict(Item=dict(DefinitionId="fishing-rod"), RuleReference="shop:4:fishing-rod",
                      Retail=dict(Shop="FishShop", Day=4, UnitPrice=500, PlayerId=1, Quantity=1), Change=dict(Slot=0))]
        client = ("COUNTER FishShop 4,5 day 4 item (T)BambooPole unit 500 buyer 1\n"
                  "CHECKOUT 1 FishShop (T)BambooPole x1 slot 0\n"
                  "PURCHASE 1 item (T)BambooPole x1 paid 500 balance 85\n")
        before = dict(Gold={"0": 585}, Version=1)
        after = dict(Gold={"0": 85}, Version=2)
        self.assertEqual(counter_orders(client, flows), 1)
        self.assertEqual(checkouts(client, flows), 1)
        account("rod-shop", client, "", before, after, flows)
        with self.assertRaisesRegex(RuntimeError, "Purchase"):
            account("rod-shop", client.replace("(T)", "(O)"), "", before, after, flows)

    def test_counter_evidence_requires_the_actual_menu(self):
        receipt = dict(Item=dict(DefinitionId="cc-178"),
                       Retail=dict(Shop="AnimalShop", Day=845, UnitPrice=50, PlayerId=2))
        line = "COUNTER AnimalShop 12,15 day 845 item (O)178 unit 50 buyer 2"
        self.assertEqual(counter_orders("", [receipt]), 0)
        self.assertEqual(counter_orders(line, [receipt]), 1)
        for part in ("12,15", "845", "(O)178", "unit 50", "buyer 2"):
            with self.subTest(field=part), self.assertRaises(RuntimeError):
                counter_orders(line.replace(part, part + "0"), [receipt])

    def test_native_checkout_requires_the_actual_buyer_stack_and_slot(self):
        receipts = [
            dict(Item=dict(DefinitionId="seed-483"), Retail=dict(Shop="SeedShop", PlayerId=1, Quantity=10),
                 Change=dict(Slot=0)),
            dict(Item=dict(DefinitionId="cc-613"), Retail=dict(Shop="Forest", PlayerId=2, Quantity=1),
                 Change=dict(Slot=9)),
        ]
        lines = "CHECKOUT 1 SeedShop (O)483 x10 slot 0\nCHECKOUT 2 Traveler (O)613 x1 slot 9\n"
        self.assertEqual(checkouts("", receipts), 0)
        self.assertEqual(checkouts(lines, receipts), 2)
        for part in ("1 SeedShop", "2 Traveler", "(O)613", "x10", "slot 9"):
            with self.subTest(part=part), self.assertRaisesRegex(RuntimeError, "Checkout"):
                checkouts(lines.replace(part, part + "0"), receipts)

    def test_notes_require_actions_and_the_right_reader_and_room(self):
        spring = "NOTE 1 1 14,23\nMENU 1 room 1\nNOTE 2 1 14,23\nMENU 2 room 1\n"
        flows = [dict(RuleReference=f"offering:13:{slot}", Change=dict(InventoryId=f"player:{reader}"))
                 for slot, reader in [(0, 1), (3, 1), (1, 2), (2, 2)]]
        check_menus("spring-scroll", 6, spring, [])
        check_menus("spring-donate", 6, spring, flows)
        for broken in ("", spring.replace("MENU 1 room 1", ""), spring.replace("MENU 2", "MENU 1"),
                       spring.replace("14,23", "14,22"), spring + spring):
            with self.subTest(evidence=broken), self.assertRaisesRegex(RuntimeError, "note menu"):
                check_menus("spring-donate", 6, broken, flows)
        payment = "NOTE 1 4 55,6\nMENU 1 room 4\n"
        check_menus("vault-first", 235, payment * 2, [])
        with self.assertRaisesRegex(RuntimeError, "note menu"):
            check_menus("vault-last", 235, payment * 2, [])

    def test_prompt_without_the_correct_native_answer_is_not_a_ticket_or_repair(self):
        visits = [("BoatTunnel", "4,9", "Boat", 1000), ("IslandSouth", "19,43", "LeaveIsland", 0)]
        both = "".join(f"PROMPT {p} {site} {tile} {key}\nANSWER {p} {key} fare {price} repair -\n"
                       for site, tile, key, price in visits for p in (1, 2))
        self.assertEqual(check_answers("embark", both, True), 4)
        prompts = "\n".join(line for line in both.splitlines() if line.startswith("PROMPT"))
        self.assertEqual(check_answers("embark", prompts), 0)
        dock = ("PROMPT 1 BoatTunnel 4,9 WillyBoatDonateBatteries\n"
                "ANSWER 1 WillyBoatDonateBatteries fare 0 repair willyBoatTicketMachine\n"
                "PROMPT 1 BoatTunnel 6,8 WillyBoatDonateHardwood\n"
                "ANSWER 1 WillyBoatDonateHardwood fare 0 repair willyBoatHull\n"
                "PROMPT 1 BoatTunnel 8,10 WillyBoatDonateIridium\n"
                "ANSWER 1 WillyBoatDonateIridium fare 0 repair willyBoatAnchor\n")
        self.assertEqual(check_answers("dock-repair", dock, True), 3)
        with self.assertRaisesRegex(RuntimeError, "travel answer"):
            check_answers("dock-repair", dock.replace("willyBoatHull", "willyBoatAnchor"), True)
        for bad in ("", prompts, both + both, both.replace("ANSWER 1", "ANSWER 2"),
                    both.replace("fare 1000", "fare 0"), both.replace("fare 0", "fare 1000")):
            with self.subTest(text=bad), self.assertRaisesRegex(RuntimeError, "travel answer"):
                check_answers("embark", bad, True)

    def test_menu_checks_are_bound_to_date_buyer_and_passenger(self):
        visits = "EVENT 112 player 1 day 7 eligible once\nEVENT 112 player 2 day 7 eligible once\n"
        check_menus("spring-wizard", 7, visits, [])
        with self.assertRaisesRegex(RuntimeError, "wizard"):
            check_menus("spring-wizard", 6, visits, [])
        flows = [dict(RuleReference="shop:845:cc-613", Item=dict(DefinitionId="cc-613"),
                      Retail=dict(Shop="Forest", Day=845, PlayerId=2, Quantity=1))]
        sale = "CART day 845 buyer 2 (O)613 x1 left 0"
        check_menus("market-845", 901, sale, flows)
        with self.assertRaisesRegex(RuntimeError, "cart"):
            check_menus("market-845", 901, sale.replace("buyer 2", "buyer 1"), flows)
        with self.assertRaisesRegex(RuntimeError, "travel"):
            check_menus("bus-trip", 236, "PROMPT 1 BusStop 17,11 Bus", [])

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
