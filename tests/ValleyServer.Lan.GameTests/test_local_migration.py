"""The release rehearsal must exercise an isolated copy, never change a source farm."""
import copy
import hashlib
import json
from pathlib import Path
import tempfile
import unittest

from local_migration import check_expansion, copy_pair, independent_output, roster_plan, verify_join


class MigrationTests(unittest.TestCase):
    def setUp(self):
        self.farm = {
            "WorldId": "test", "Revision": 82, "Calendar": {"DayId": 2499, "TimeOfDay": 900},
            "Players": [dict(Id=i, HomeLocationId="Cabin", BedPosition={"X": x, "Y": 7},
                             ResumeLocationId="BoatTunnel", ResumePosition={"X": 6, "Y": 9.25})
                        for i, x in enumerate([5, 9], 1)],
            "Entities": {"Inventories": [
                {"Id": f"player:{i}", "Slots": [None, {"DefinitionId": "watering-can",
                 "Instance": {"Charge": i, "UpgradeLevel": 0}}]} for i in (1, 2)]},
            "Wallet": {"Gold": {"0": 65}}, "Restoration": {"BoatPassengers": [1, 2]},
            "ItemFlows": [{"RuleReference": "test"}], "TeamFlags": {}, "Orders": [],
            "Bonds": [], "Community": {}, "Shipping": {},
        }
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.source = self.root / "original"
        self.source.mkdir()
        entries = {}
        for key, i in (("Current", 82), ("Previous", 81)):
            name = f"snapshot-{i:032x}.json"
            payload = json.dumps(dict(self.farm, Revision=i)).encode()
            (self.source / name).write_bytes(payload)
            entries[key] = dict(File=name, Sha256=hashlib.sha256(payload).hexdigest().upper())
        self.manifest = self.source / "current.json"
        self.manifest.write_text(json.dumps(entries))

    def test_copy_reads_only_the_verified_pair(self):
        (self.source / "another.json").write_text("not a snapshot")
        target = self.root / "copy"
        self.assertEqual(copy_pair(self.source, target), self.farm)
        self.assertEqual(len(list(target.iterdir())), 3)
        self.assertNotEqual(self.manifest.stat().st_ino, (target / "current.json").stat().st_ino)
        with self.assertRaises(FileExistsError):
            copy_pair(self.source, target)
        self.assertTrue((self.source / "another.json").exists())

    def test_rejects_links_or_damage_before_starting(self):
        entry = json.loads(self.manifest.read_text())["Previous"]
        file = self.source / entry["File"]
        elsewhere = self.root / "elsewhere"
        file.rename(elsewhere)
        file.symlink_to(elsewhere)
        with self.assertRaises(RuntimeError):
            copy_pair(self.source, self.root / "linked")
        file.unlink()
        file.write_bytes(b"{}")
        with self.assertRaises(RuntimeError):
            copy_pair(self.source, self.root / "corrupt")

    def test_ignores_rotation_history_but_rejects_paths_outside_the_source(self):
        manifest = json.loads(self.manifest.read_text())
        manifest["History"] = ["ignore-me"]
        self.manifest.write_text(json.dumps(manifest))
        copy_pair(self.source, self.root / "pair")
        self.assertNotIn("History", json.loads((self.root / "pair/current.json").read_text()))
        manifest["Current"]["File"] = "../" + manifest["Current"]["File"]
        self.manifest.write_text(json.dumps(manifest))
        with self.assertRaises(RuntimeError):
            copy_pair(self.source, self.root / "outside")

    def test_restored_clients_expect_occupied_homes_and_working_or_unfinished_wells(self):
        self.farm["Entities"].update(
            Buildings=[dict(Id="coop", Kind=4, Origin=dict(X=50, Y=40), Level=1),
                       dict(Id="barn", Kind=5, Origin=dict(X=60, Y=40), Level=0),
                       dict(Id="well", Kind=6, Origin=dict(X=70, Y=40), Level=1, Project=None),
                       dict(Id="site", Kind=6, Origin=dict(X=75, Y=40), Level=0, Project=dict(DaysLeft=2))],
            Animals=[dict(HomeId="coop"), dict(HomeId="coop")])
        plan = roster_plan(self.farm)
        self.assertEqual(plan["homes"], [[50, 40, 2]])
        self.assertEqual(plan["wells"], [[70, 40, 0], [75, 40, 2]])

    def test_roles_can_return_during_construction_or_after_a_night(self):
        self.farm["Players"][0]["ResumeLocationId"] = "ScienceHouse"
        self.farm["Players"][1]["ResumeLocationId"] = "Cabin"
        self.assertEqual([p["map"] for p in roster_plan(self.farm)["roles"]], ["ScienceHouse", "Cabin"])

    def test_unsupported_landing_scene_is_rejected(self):
        self.farm["Players"][0]["ResumeLocationId"] = "UnknownLocation"
        with self.assertRaises(RuntimeError):
            roster_plan(self.farm)

    def test_output_cannot_be_inside_a_live_farm(self):
        link = self.root / "alias"
        link.symlink_to(self.source, target_is_directory=True)
        for folder in (self.source, self.source / "logs", link / "out"):
            with self.assertRaises(RuntimeError):
                independent_output(folder)
        self.assertFalse((self.source / "logs").exists())

    def test_expansion_compares_existing_users_and_assets(self):
        expanded = copy.deepcopy(self.farm)
        expanded["Revision"] += 1
        for p in expanded["Players"]:
            p["BedPosition"]["Y"] = 5
        for i in (3, 4):
            expanded["Players"].append(dict(Id=i, BedPosition=dict(X=5 + (i - 3) * 4, Y=9)))
            expanded["Entities"]["Inventories"].append(dict(Id=f"player:{i}", Slots=[]))
        check_expansion(self.farm, expanded, 4)
        for key in ("ItemFlows", "Restoration", "Wallet"):
            with self.subTest(key=key), self.assertRaises(RuntimeError):
                check_expansion(self.farm, dict(expanded, **{key: None}), 4)
        expanded["Players"][0]["ResumeLocationId"] = "Farm"
        with self.assertRaises(RuntimeError):
            check_expansion(self.farm, expanded, 4)

    def test_compare_slot_ownership_and_positions_after_join(self):
        plan = roster_plan(self.farm)
        self.assertEqual(plan["roles"][1]["water"], [[1, 0, 2]])
        self.assertEqual(plan["roles"][0]["map"], "BoatTunnel")
        self.assertNotIn("WorldId", plan)
        after = copy.deepcopy(self.farm)
        after["Revision"] += 4
        after["Calendar"]["TimeOfDay"] = 910
        verify_join(self.farm, after)
        after["Players"][1]["ResumePosition"]["X"] += 1
        with self.assertRaises(RuntimeError):
            verify_join(self.farm, after)
