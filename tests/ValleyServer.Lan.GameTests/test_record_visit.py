import hashlib
import json
import subprocess
import sys
import unittest
from copy import deepcopy
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from record_visit import summarize


class VisitTests(unittest.TestCase):
    def setUp(self):
        key = "a" * 32
        self.manifest = {"Current": {"File": f"snapshot-{key}.json"}}
        self.world = dict(WorldId="farm", Revision=104, Calendar=dict(DayId=7),
                          TeamFlags={}, Players=[dict(Name="private", Bag=[1, 3])])
        self.report = dict(WorldId="farm", Revision=104, Calendar=dict(DayId=7), Format=1, SceneTest=False)
        self.log = (f"UDP 127.0.0.1:24642 /Users/private\nLobby {key} opened\n"
                    "Introduced player 2 with 1 scenes from revision 101\n"
                    "Introduced player 1 with 1 scenes from revision 102\n"
                    "Player 1: BusStop -> Desert (18, 28.25)\n"
                    "Player 2: IslandSouth -> BoatTunnel (6, 9.25)\n"
                    "Player 2: SecretName -> BoatTunnel (6, 9.25)\n"
                    "Player 1: BusStop -> Desert (18, 28.25) private\n"
                    "Chat: Day 4 resumed for 2 players\nDay 7 resumed for 2 players\n"
                    f"Shutdown saved revision 104 ({key})\n")

    def record(self, **kwargs):
        return summarize(self.log, self.manifest, self.world, self.report, "053406c", "1.6.15.24356", **kwargs)

    def test_log_allowlist_and_blocker(self):
        result = self.record(blocked=["6", "Woods", "gather", "709"])
        self.assertEqual(result["blocked"], dict(day=6, location="Woods", action="gather", item=709))
        self.assertEqual(result["mornings"], [dict(day=7, players=2)])
        self.assertEqual([v["player"] for v in result["joins"]], [2, 1])
        self.assertEqual([(v["destination"], v["y"]) for v in result["moves"]],
                         [("Desert", 28.25), ("BoatTunnel", 9.25)])
        for value in ("private", "Users", "127.0.0.1", "SecretName", "a" * 32, "Bag"):
            self.assertNotIn(value, json.dumps(result))
        for bad in (["9", "Woods", "gather", "-"], ["6", "SecretName", "pay", "1"],
                    ["6", "Woods", "private", "1"], ["6", "Woods", "buy", "/Users/private"]):
            with self.subTest(bad=bad), self.assertRaises(RuntimeError):
                self.record(blocked=bad)

    def test_tile_only_for_a_blocker(self):
        blocked = ["6", "Forest", "buy", "787"]
        value = self.record(blocked=blocked, tile=[27, 11])
        self.assertEqual(value["blocked"]["tile"], [27, 11])
        for bad in (dict(tile=[27, 11]), dict(blocked=blocked, tile=[-1, 0]),
                    dict(blocked=blocked, tile=[0, 1000])):
            with self.subTest(bad=bad), self.assertRaisesRegex(RuntimeError, "--tile"):
                self.record(**bad)

    def test_portable_reader_uses_only_stopped_snapshot_and_redacted_records(self):
        build = Path(__file__).resolve().parents[2] / "scripts/build-visit.py"
        with TemporaryDirectory(prefix="visit test ") as tmp:
            path = Path(tmp)
            app = path / "record-visit.pyz"
            subprocess.run([sys.executable, "-I", build, "--output", app], cwd=path, check=True,
                           stdout=subprocess.DEVNULL)
            with ZipFile(app) as archive:
                self.assertEqual(sorted(archive.namelist()), ["LICENSE", "__main__.py", "farm_snapshot.py"])
            snapshot = path / self.manifest["Current"]["File"]
            snapshot.write_text(json.dumps(self.world))
            self.manifest["Current"]["Sha256"] = hashlib.sha256(snapshot.read_bytes()).hexdigest().upper()
            (path / "current.json").write_text(json.dumps(self.manifest))
            (path / "visit.log").write_text(self.log)
            launcher = path / "start.sh"
            launcher.write_text('#!/bin/sh\nset -eu\n[ "$#" = 3 ] && [ "$1" = --data ] && '
                                '[ "$2" = "$PWD" ] && [ "$3" = --farm-report ] || exit 1\n'
                                "echo '" + json.dumps(self.report) + "'\n")
            launcher.chmod(0o700)
            args = [sys.executable, "-I", app, "--server", "./start.sh", "--data", ".", "--log", "visit.log",
                    "--build", "053406c", "--client", "1.6.15.24356"]
            before = {p: p.read_bytes() for p in path.iterdir()}
            result = subprocess.check_output(args, cwd=path)
            self.assertEqual(json.loads(result), self.record())
            self.assertEqual(before, {p: p.read_bytes() for p in path.iterdir()})
            snapshot.write_bytes(snapshot.read_bytes() + b" ")
            invalid = subprocess.run(args, cwd=path, capture_output=True)
            self.assertNotEqual(invalid.returncode, 0)
            self.assertEqual(invalid.stdout, b"")
            self.assertIn(b"Snapshot digest", invalid.stderr)

    def test_one_clean_stop_from_the_current_farm_only(self):
        good = self.log
        for log in ("", good + good, good.replace("104", "103"), good.replace("a" * 32, "b" * 32)):
            self.log = log
            with self.assertRaisesRegex(RuntimeError, "one clean shutdown"):
                self.record()
        self.log = good
        for field, value in (("Revision", 103), ("SceneTest", True), ("WorldId", "other")):
            self.report = dict(WorldId="farm", Revision=104, Calendar=dict(DayId=7), Format=1, SceneTest=False)
            self.report[field] = value
            with self.assertRaisesRegex(RuntimeError, "Wrong farm"):
                self.record()

    def test_rejoin_compares_private_state_without_exporting_it(self):
        previous = deepcopy(self.record())
        with self.assertRaisesRegex(RuntimeError, "Previous record"):
            self.record(previous=previous)
        self.log = self.log.replace("revision 104", "revision 108").replace("revision 101", "revision 104")
        self.world["Revision"] = self.report["Revision"] = 108
        comparison = self.record(previous=previous)["comparison"]
        self.assertTrue(comparison["joined_at_previous_revision"] and comparison["unchanged_except_revision"])
        self.world["Players"][0]["Bag"].pop()
        self.assertFalse(self.record(previous=previous)["comparison"]["unchanged_except_revision"])
        previous["farm"]["WorldId"] = "another farm"
        with self.assertRaisesRegex(RuntimeError, "Previous record"):
            self.record(previous=previous)
