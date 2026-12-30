"""No game installation or live host is needed to verify a recovery copy."""
import gzip
import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from farm_snapshot import digest, read_snapshot
from recover_journey import recover


class RecoveryTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name).resolve()
        self.source = self.base / "original"
        (self.source / "checkpoints").mkdir(parents=True)
        (self.source / "spring/world").mkdir(parents=True)
        (self.source / "spring/world/current.json").write_bytes(b"partial later save")
        (self.source / "incomplete").mkdir()
        self.rows = []
        self.raw = {}
        self.stage("spring", 1, 7, [1, 2])
        self.stage("spring-resume", 7, 11, [2, 1])
        self.ledger()

    def ledger(self):
        (self.source / "journey.jsonl").write_text("".join(json.dumps(r) + "\n" for r in self.rows))

    def stage(self, case, prior, revision, order):
        folder = self.source / case
        folder.mkdir(exist_ok=True)
        world = dict(WorldId="ordinary", Revision=revision, Calendar={"DayId": 1, "TimeOfDay": 600}, TeamFlags=[],
                     ItemFlows=[], Wallet=dict(Gold={}, Version=0),
                     Restoration=dict(Slots={}, RestoredRooms=[], Readers=[], ScrollDays={}))
        raw = json.dumps(world, indent=2).encode() + b"\n"
        key = f"{revision:032x}"
        self.raw[revision] = raw
        (self.source / f"checkpoints/snapshot-{key}.json.gz").write_bytes(gzip.compress(raw))
        intro = "".join(f"Introduced player {player} with 1 scenes from revision {prior + n}\n"
                        for n, player in enumerate(order))
        (folder / "server.log").write_text(intro + f"Shutdown saved revision {revision} ({key})\n")
        (folder / "pair.log").write_text("ASSEMBLY 1.6.15\nPASS loopback stop\n")
        self.rows.append(dict(case=case, world="ordinary", revision=revision, nights=0, date=world["Calendar"],
                              client="1.6.15", slots={}, rooms=[], gold=0, wallet_version=0, flows=0, readers=[],
                              scrolls={}, digest=digest(world), stop_sha256=hashlib.sha256(raw).hexdigest().upper()))

    def test_only_audited_stops_and_exact_raw_generations_are_copied(self):
        result = recover(self.source, self.base)
        self.assertEqual(result.parent, self.base)
        self.assertNotEqual(result, self.source)
        self.assertFalse((result / "incomplete").exists())
        self.assertEqual((self.source / "spring/world/current.json").read_bytes(), b"partial later save")
        self.assertEqual((result / "journey.jsonl").read_bytes(), (self.source / "journey.jsonl").read_bytes())
        copies = result / "spring/world"
        self.assertEqual([w["Revision"] for w in read_snapshot(copies, pair=True)], [11, 7])
        self.assertCountEqual([file.read_bytes() for file in copies.glob("snapshot-*.json")], self.raw.values())

    def test_auditor_can_replay_an_interrupted_login_before_a_successful_retry(self):
        interrupted = self.rows.pop()
        self.stage("spring-resume-retry-1", 11, 16, [2, 1])
        self.rows[-1].update(case="spring-resume", directory="spring-resume-retry-1",
                             unchanged_after_interruption=11, interrupted_sha256=interrupted["stop_sha256"])
        self.ledger()
        result = recover(self.source, self.base)
        self.assertTrue((result / "spring-resume/server.log").is_file())
        self.assertEqual([w["Revision"] for w in read_snapshot(result / "spring/world", pair=True)], [16, 7])

    def test_unfinished_last_line_never_replaces_an_earlier_stop(self):
        with (self.source / "journey.jsonl").open("ab") as stream:
            stream.write(b"{}")
        with self.assertRaises(RuntimeError):
            recover(self.source, self.base)
        self.assertEqual(list(self.base.iterdir()), [self.source])

    def test_modified_history_or_archives_never_publish_a_copy(self):
        self.rows[0]["digest"] = "0" * 64
        self.ledger()
        with self.assertRaises(RuntimeError):
            recover(self.source, self.base)
        self.assertEqual(list(self.base.iterdir()), [self.source])
        self.rows[0]["digest"] = digest(json.loads(self.raw[7]))
        self.ledger()
        (self.source / f"checkpoints/snapshot-{11:032x}.json.gz").write_bytes(gzip.compress(self.raw[7]))
        with self.assertRaises(RuntimeError):
            recover(self.source, self.base)
        self.assertEqual(list(self.base.iterdir()), [self.source])

    def test_rejects_external_and_linked_evidence(self):
        with self.assertRaises(RuntimeError):
            recover(self.source, self.base / "different")
        self.rows[-1]["directory"] = "../outside"
        self.ledger()
        with self.assertRaises(RuntimeError):
            recover(self.source, self.base)
        del self.rows[-1]["directory"]
        self.ledger()
        link = self.source / "spring-resume/pair.log"
        link.unlink()
        link.symlink_to(self.source / "spring/pair.log")
        with self.assertRaises(RuntimeError):
            recover(self.source, self.base)
        self.assertEqual(list(self.base.iterdir()), [self.source])
