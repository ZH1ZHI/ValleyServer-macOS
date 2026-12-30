"""Offline checks of the evidence reader. No server, save generation or client required."""
from copy import deepcopy
import unittest
import json
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch

import center_journey as center
from farm_snapshot import digest
from forage_journey import check_bin_clicks, check_history, resume_checkpoint, validate_race


class EvidenceTests(unittest.TestCase):
    def setUp(self):
        # Minimal accounting examples in memory, separate from the network journeys.
        self.world = {
            "WorldId": "ordinary", "Revision": 100, "Calendar": {"DayId": 2},
            "Wallet": {"Gold": {"0": 500}, "Version": 9}, "ItemFlows": [],
            "Restoration": {"Slots": {str(k): [0] for k in center.VAULT}, "RestoredRooms": [4],
                            "Readers": [1, 2], "ScrollDays": {"1": 5, "2": 5}, "Repairs": [], "BoatPassengers": []},
            "Entities": {"Inventories": [{"Id": "player:1", "Slots": [None, None]}]},
        }
        self.stack("forage:Forest:68:3", "cc-16", 900)
        self.stack("shipping:1", "cc-16", -900)

    def stack(self, rule, name, quantity, grade=0, slot=0):
        flows = self.world["ItemFlows"]
        bag = self.world["Entities"]["Inventories"][0]
        before = bag["Slots"][slot]
        item = dict(DefinitionId=name, Quantity=abs(quantity), Quality=grade, Instance=None)
        balance = quantity + (before["Quantity"] if before else 0)
        after = dict(item, Quantity=balance) if balance else None
        change = dict(InventoryId=bag["Id"], Slot=slot, Before=before, After=after)
        bag["Slots"][slot] = after
        flow = dict(OperationId=len(flows) + 1, WorldRevision=len(flows) + 1, Kind=int(quantity < 0),
                    Item=item, Change=change, RuleReference=rule)
        flows.append(flow)
        return flow

    def history(self):
        state, wallet = self.world["Restoration"], self.world["Wallet"]
        row = dict(case="spring-resume", revision=self.world["Revision"], date=self.world["Calendar"],
                   world=self.world["WorldId"], nights=1, client="1.6.15", slots=state["Slots"],
                   rooms=state["RestoredRooms"], gold=wallet["Gold"]["0"], wallet_version=wallet["Version"],
                   flows=len(self.world["ItemFlows"]), readers=state["Readers"], scrolls=state["ScrollDays"],
                   digest=digest(self.world))
        return [dict(row, case="spring", revision=1, date=dict(DayId=1), nights=0), row]

    def test_bin_menu_matches_each_withdrawal_and_rejects_duplicate_clicks(self):
        self.stack("forage:Mountain:14:37", "cc-20", 3, grade=1, slot=1)
        self.stack("shipping:1", "cc-20", -3, grade=1, slot=1)
        flows = self.world["ItemFlows"]
        first = "BIN 1 day 1 slot 0 (O)16 x900 grade 0"
        last = "BIN 1 day 1 slot 1 (O)20 x3 grade 1"
        log = first + "\n" + last
        self.assertEqual(check_bin_clicks(log, flows), 2)
        for bad in (first, "", last + "\n" + first, log + "\n" + first, log.replace("grade 1", "grade 0"),
                    log.replace("20", "22"), log.replace("x3", "x4"), log.replace("day 1", "day 2"),
                    log.replace("BIN 1", "BIN 2"), log.replace("slot 1", "slot 0")):
            with self.subTest(bad=bad), self.assertRaisesRegex(RuntimeError, "Shipping menu"):
                check_bin_clicks(bad, flows)

    def test_bin_menu_is_not_evidence_of_a_completed_sale(self):
        flows = self.world["ItemFlows"]
        log = "BIN 1 day 1 slot 0 (O)16 x900 grade 0"
        flows[-1]["Change"]["After"] = dict(flows[-1]["Item"], Quantity=1)
        with self.assertRaisesRegex(RuntimeError, "whole stack"):
            check_bin_clicks(log, flows)

    def test_unchanged_checkpoint_only(self):
        rows = self.history()
        check_history(rows, self.world)
        for field, value in (("world", "other"), ("client", "other"), ("revision", 100), ("nights", 1)):
            with self.subTest(field=field), self.assertRaises(RuntimeError):
                check_history([dict(rows[0], **{field: value}), rows[1]], self.world)
        self.world["Entities"]["Inventories"][0]["Slots"][0] = {"Quantity": 1}
        with self.assertRaisesRegex(RuntimeError, "unchanged"):
            check_history(rows, self.world)

    def test_interruption_may_only_advance_revision(self):
        rows = self.history()
        self.assertIsNone(resume_checkpoint(rows, self.world, None))
        current = dict(self.world, Revision=self.world["Revision"] + 4)
        self.assertEqual(resume_checkpoint(rows, current, self.world), current["Revision"])
        with self.assertRaisesRegex(RuntimeError, "incomplete stage"):
            resume_checkpoint(rows, current, None)
        current["Wallet"] = dict(Gold={"0": 0}, Version=10)
        with self.assertRaisesRegex(RuntimeError, "incomplete stage"):
            resume_checkpoint(rows, current, self.world)

    def test_shipment_threshold_in_winter_is_not_a_wheat_date(self):
        self.world["Calendar"] = dict(DayId=757, Season=3, Day=1)
        stages = []

        def shipment(name, day, days):
            self.assertEqual((name, day, days), ("capital", self.world["Calendar"]["DayId"], 28))
            stages.append(day)
            self.world = deepcopy(self.world)
            season = (self.world["Calendar"]["Season"] + 1) % 4
            self.world["Calendar"] = dict(DayId=day + days, Season=season, Day=1)
            self.world["LastSettlement"] = {"Economy": {"Revenue": 50}}
            self.world["Wallet"]["Gold"]["0"] += 50
            self.world["Wallet"]["Version"] += 1
            self.stack("forage:Forest:68:3", "cc-16", 1)
            self.stack(f"shipping:{day + days - 1}", "cc-16", -1)
            return self.world

        result = center.prepare_wheat(self.world, shipment)
        self.assertEqual(result["Calendar"], dict(DayId=841, Season=2, Day=1))
        self.assertIs(center.prepare_wheat(result, shipment), result)
        self.assertEqual(stages, [757, 785, 813])

    def test_restart_between_funding_and_fall_does_not_repeat_capital_confirmation(self):
        import forage_journey as journey

        self.world["Wallet"]["Gold"]["0"] = 116768
        rows = self.history()
        rows[-1]["case"] = "capital-1"
        rows.insert(1, dict(rows[0], case="capital-confirm", revision=80))
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "journey.jsonl").write_text("".join(json.dumps(row) + "\n" for row in rows))
            with patch.object(journey, "check_capital") as check_funds, patch.object(center, "complete") as complete:
                journey.exercise(root, "island", lambda *_: self.fail("repeated confirmed milestone"),
                                 (self.world, None))
            check_funds.assert_called_once_with(self.world)
            self.assertEqual(complete.call_args.args[:3], ("island", "capital-confirm", self.world))

    def test_extra_ferry_funding_resumes_after_the_center_not_before_wheat(self):
        import forage_journey as journey

        self.world["Wallet"]["Gold"]["0"] = 39000
        self.world["Restoration"]["RestoredRooms"] = list(range(6))
        rows = self.history()
        rows[-1]["case"] = "capital-1"
        rows[1:1] = [dict(rows[0], case="capital-confirm", revision=50),
                     dict(rows[0], case="center-confirm", revision=80)]
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "journey.jsonl").write_text("".join(json.dumps(row) + "\n" for row in rows))
            with patch.object(center, "complete") as complete:
                journey.exercise(root, "island", lambda *_: self.fail("ran a stage before choosing the route"),
                                 (self.world, None))
            self.assertEqual(complete.call_args.args[:3], ("island", "center-confirm", self.world))

    def test_wallet_versions_and_totals(self):
        self.assertEqual(center.verify_ledger(self.world), (45000, 0))
        for wallet in (dict(Gold={"0": 0}, Version=9), dict(Gold={"0": 500}, Version=10)):
            with self.subTest(wallet=wallet), self.assertRaisesRegex(RuntimeError, "money change"):
                center.verify_ledger(dict(self.world, Wallet=wallet))

    def test_unknown_start_or_replayed_operation(self):
        world = deepcopy(self.world)
        world["ItemFlows"][1]["OperationId"] = world["ItemFlows"][0]["OperationId"]
        with self.assertRaisesRegex(RuntimeError, "Replayed"):
            center.verify_ledger(world)
        self.world["ItemFlows"].pop(0)
        with self.assertRaisesRegex(RuntimeError, "starting stack"):
            center.verify_inventory(self.world)

    def test_only_one_player_gets_the_contested_leek_and_its_xp(self):
        self.world["ItemFlows"] = [None] * 8
        picked = self.stack("forage:Mountain:14:37", "cc-20", 1, grade=1)
        items = {"player:1": self.world["Entities"]["Inventories"][0]["Slots"], "player:2": [None]}
        players = {i: dict(ResumeLocationId="Mountain", Skills={"Foraging": {"Experience": xp}})
                   for i, xp in ((1, 21), (2, 14))}
        nodes = [dict(LocationId="Farm")] * 14

        def verify():
            validate_race(self.world, False, nodes, items, players)

        verify()
        items["player:2"][0] = picked["Item"]
        with self.assertRaises(RuntimeError):
            verify()
        items["player:2"][0] = None
        players[2]["Skills"]["Foraging"]["Experience"] = 21
        with self.assertRaises(RuntimeError):
            verify()
        players[2]["Skills"]["Foraging"]["Experience"] = 14
        self.world["ItemFlows"].append(picked)
        with self.assertRaises(RuntimeError):
            verify()

    def test_preserve_quality_and_slot(self):
        self.stack("forage:Mountain:14:37", "cc-20", 1, 1)
        self.stack("forage:Mountain:14:37", "cc-20", 1, 1)
        center.verify_inventory(self.world)
        for field, value in (("Quantity", 3), ("Quality", 0), ("DefinitionId", "cc-22")):
            world = deepcopy(self.world)
            world["ItemFlows"][-1]["Change"]["After"][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(RuntimeError, "grade or count"):
                center.verify_inventory(world)
        self.world["Entities"]["Inventories"][0]["Slots"][0] = None
        with self.assertRaisesRegex(RuntimeError, "Saved inventory"):
            center.verify_inventory(self.world)

    def test_one_withdrawal_per_credited_slot(self):
        self.world["Restoration"]["Slots"]["17"] = [0]
        for _ in range(2):
            self.stack("forage:Farm:1:1", "wood", 99)
            self.stack("offering:17:0", "wood", -99)
        with self.assertRaisesRegex(RuntimeError, "Bad debit"):
            center.verify_ledger(self.world)

    def test_quality_bundle_rejects_a_lower_grade(self):
        self.world["Restoration"]["Slots"]["3"] = [0]
        self.stack("harvest:Farm:1:1", "cc-24", 5, 1)
        self.stack("offering:3:0", "cc-24", -5, 1)
        with self.assertRaisesRegex(RuntimeError, "Bad debit"):
            center.verify_ledger(self.world)

    def test_delivery_requires_all_three_apples(self):
        self.world["Restoration"]["Slots"]["35"] = [2]
        self.stack("forage:Farm:1:1", "cc-613", 2)
        self.stack("offering:35:2", "cc-613", -2)
        with self.assertRaisesRegex(RuntimeError, "Bad debit"):
            center.verify_ledger(self.world)

    def test_retail_receipt_must_match_its_transaction(self):
        trade = self.stack("shop:3:cc-178", "cc-178", 10)
        trade["Retail"] = dict(Id=trade["OperationId"], PlayerId=1, Quantity=10,
                               WalletVersion=10, UnitPrice=50, Day=3, Shop="AnimalShop")
        self.world["Wallet"] = dict(Gold={"0": 0}, Version=10)
        self.assertEqual(center.verify_ledger(self.world), (45000, 500))
        for key, value in (("Id", 1), ("Day", 2), ("WalletVersion", 11), ("PlayerId", 2), ("Quantity", 1)):
            world = deepcopy(self.world)
            world["ItemFlows"][-1]["Retail"][key] = value
            with self.subTest(key=key), self.assertRaisesRegex(RuntimeError, "Invalid retail receipt"):
                center.verify_ledger(world)

    def test_boat_requires_exact_stacks_and_no_prior_passenger(self):
        self.world["Restoration"]["Repairs"] = sorted(center.BOAT)
        for number in (787, 709, 337):
            amount = center.BOAT[number]
            self.stack("forage:Farm:1:1", f"cc-{number}", amount)
            self.stack(f"boat:{number}", f"cc-{number}", -amount)
        center.verify_ledger(self.world)
        self.world["Restoration"]["BoatPassengers"].append(1)
        with self.assertRaisesRegex(RuntimeError, "passenger"):
            center.verify_ledger(self.world)
        self.world["Restoration"]["BoatPassengers"].clear()
        self.world["ItemFlows"][-1]["RuleReference"] = "boat:787"
        with self.assertRaisesRegex(RuntimeError, "boat withdrawal"):
            center.verify_ledger(self.world)


class CoopEvidenceTests(unittest.TestCase):
    def test_well_keeps_the_starting_stone_after_paying_from_a_partial_stack(self):
        from forage_journey import check_well_cost

        flows = [dict(Kind=0, Item=dict(DefinitionId="stone", Quantity=75), Retail=dict(UnitPrice=20),
                      Change=dict(InventoryId="player:1", Slot=1, After=dict(Quantity=80))),
                 dict(Kind=1, Item=dict(DefinitionId="stone", Quantity=75), RuleReference="build:abcd:1",
                      Change=dict(InventoryId="player:1", Slot=1, After=dict(Quantity=5)))]
        check_well_cost(flows, "ab-cd")
        for index, key, value in [(0, "Retail", dict(UnitPrice=10)), (1, "RuleReference", "build:abcd:2"),
                                  (1, "Item", dict(DefinitionId="stone", Quantity=74)),
                                  (1, "Change", dict(InventoryId="player:2", Slot=1, After=dict(Quantity=5))),
                                  (1, "Change", dict(InventoryId="player:1", Slot=1, After=None))]:
            changed = deepcopy(flows)
            changed[index][key] = value
            with self.subTest(changed=changed), self.assertRaises(RuntimeError):
                check_well_cost(changed, "ab-cd")
        with self.assertRaises(RuntimeError):
            check_well_cost(flows + flows, "ab-cd")

    def test_hatchling_has_no_production_date_and_daily_care_resets(self):
        from forage_journey import validate_coop

        bird = dict(Kind=2, OwnerId=1, HomeId="coop", BornDayId=53, DayId=53, Age=0,
                    Adult=False, Produce=None, Fed=False, Petted=False)
        coop = dict(Id="coop", Kind=4, Origin=dict(X=60, Y=40), Project=None, Level=1, RoomId="henhouse")
        world = dict(Calendar=dict(DayId=53), Wallet=dict(Gold={"0": 340}, Version=9),
                     Players=[dict(ResumeLocationId="Cabin") for _ in range(2)], Locations=[dict(Id="henhouse")],
                     Entities=dict(Buildings=[coop], Animals=[bird]))
        validate_coop("coop-stock", world)
        bird.update(LastProducedDayId=53)
        with self.assertRaisesRegex(RuntimeError, "Chicken"):
            validate_coop("coop-stock", world)
        world.update(Calendar=dict(DayId=57), Wallet=dict(Gold={"0": 390}, Version=10))
        bird.update(DayId=57, Age=4, Adult=True, LastProducedDayId=56)
        validate_coop("coop-confirm", world)
        for field, value in (("LastProducedDayId", None), ("DayId", 56), ("Adult", False),
                             ("Fed", True), ("Petted", True), ("OwnerId", 2), ("Produce", {})):
            bad = deepcopy(world)
            bad["Entities"]["Animals"][0][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(RuntimeError, "Chicken"):
                validate_coop("coop-confirm", bad)

    def test_shared_care_then_one_egg_and_one_payout(self):
        from forage_journey import check_egg_sale

        def entry(actor, verb, item, kind):
            return dict(Change=dict(InventoryId=f"player:{actor}"), RuleReference=verb, Kind=kind,
                        Item=dict(DefinitionId=item, Quantity=1, Quality=0))

        feed = entry(2, "feed", "cc-178", 1)
        egg = entry(1, "animal:produce", "cc-176", 0)
        shipment = entry(1, "shipping:56", "cc-176", 1)
        flows = [feed, feed, feed, egg, shipment]
        check_egg_sale(flows, 50)
        brown = [*flows[:-2], entry(1, "animal:produce", "cc-180", 0),
                 entry(1, "shipping:56", "cc-180", 1)]
        check_egg_sale(brown, 50, 3)
        with self.assertRaises(RuntimeError):
            check_egg_sale(brown, 50, 2)
        with self.assertRaises(RuntimeError):
            check_egg_sale(flows, 50, 3)
        for corrupt in (flows + [shipment], flows[:3] + [egg, egg, shipment], flows[1:],
                        [entry(1, "feed", "cc-178", 1), *flows[1:]],
                        [*flows[:-1], entry(1, "shipping:57", "cc-176", 1)],
                        [*flows[:-1], entry(2, "shipping:56", "cc-176", 1)]):
            with self.subTest(corrupt=corrupt), self.assertRaises(RuntimeError):
                check_egg_sale(corrupt, 50)
        with self.assertRaises(RuntimeError):
            check_egg_sale(flows, 100)

    def test_split_stacks_must_all_fund_the_same_coop(self):
        from forage_journey import check_coop_cost

        building = "10f46543-946c-4468-a48b-39c295c704ba"
        flows = []
        for kind in (0, 1):
            for item, price, amounts in (("wood", 10, [99, 99, 99, 3]), ("stone", 20, [99 if kind else 94, 1])):
                for count in amounts:
                    flows.append(dict(Kind=kind, Change=dict(InventoryId="player:1", After=None),
                                      RuleReference=f"build:{building.replace('-', '')}:1" if kind else "shop:50:" + item,
                                      Retail=dict(UnitPrice=price), Item=dict(DefinitionId=item, Quantity=count)))
        check_coop_cost(flows, building)
        for field, value, index in (("RuleReference", "build:other:1", 9),
                                    ("Change", dict(InventoryId="player:2", After=None), 0),
                                    ("Retail", dict(UnitPrice=21), 4),
                                    ("Item", dict(DefinitionId="stone", Quantity=94), 10)):
            with self.subTest(field=field), self.assertRaises(RuntimeError):
                invalid = deepcopy(flows)
                invalid[index][field] = value
                check_coop_cost(invalid, building)
