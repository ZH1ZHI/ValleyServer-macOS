"""Local guardrails for the optional graphical and LAN acceptance drivers."""
from contextlib import redirect_stderr
from io import StringIO
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import capacity
from capacity_smapi import verified


class CapacityDriverTests(unittest.TestCase):
    def test_guardrails_apply_before_staging(self):
        for args in (
            ["--address", "203.0.113.1"],
            ["--resume-time", "610"],
            ["--resume", "--resume-time", "660"],
            ["--resume", "--resume-time", "601"],
            ["--resume", "--resume-time", "2600"],
            ["--windowed", "--days", "2"],
            ["--windowed", "--resume", "--resume-time", "600"],
            ["--smapi-installer", "unused.zip"],
            ["--windowed", "--smapi-installer", __file__],
        ):
            with self.subTest(args=args), patch("capacity.stage") as stage, redirect_stderr(StringIO()):
                argv = ["capacity.py", "--address", "127.0.0.1", "--players", "8", *args]
                with patch("sys.argv", argv), self.assertRaises(SystemExit) as error:
                    capacity.main()
                self.assertEqual(error.exception.code, 2)
                stage.assert_not_called()

    def test_probe_is_explicit_and_never_runs_nights_or_mods(self):
        argv = ["capacity.py", "--address", "127.0.0.1"]
        for extras in (["--players", "9"], ["--ninth-join", "--days", "1"],
                       ["--ninth-join", "--players", "8"],
                       ["--ninth-join", "--windowed", "--smapi-installer", "unused.zip"]):
            with self.subTest(args=extras), patch("capacity.stage") as stage, redirect_stderr(StringIO()):
                with patch("sys.argv", [*argv, *extras]), self.assertRaises(SystemExit) as error:
                    capacity.main()
                self.assertEqual(error.exception.code, 2)
                stage.assert_not_called()
        with TemporaryDirectory() as directory, patch("capacity.stage"), patch("capacity.protocol") as run:
            with patch("sys.argv", [*argv, "--ninth-join", "--output", str(Path(directory) / "logs")]):
                capacity.main()
            args = run.call_args.args[0]
            self.assertEqual((args.players, args.days), (9, 0))

    def test_probe_requires_peer_updates_and_slot_reclamation(self):
        from types import SimpleNamespace
        args = SimpleNamespace(address="127.0.0.1", port=24642, players=9, days=0, resume=False, resume_time=None)
        checks = ["CHECK two claims for slot 9, one winner", "CHECK 9/9 active, extra connection denied",
                  "CHECK slot 9 released, reclaimed and visible to all players",
                  "PASS LAN nine joined with 72 peer movements on day 1"]
        with TemporaryDirectory() as directory, patch("capacity.client_environment", return_value={}), \
                patch("capacity.network_client") as client:
            for missing in checks:
                client.return_value = "\n".join(item for item in checks if item != missing)
                with self.subTest(missing=missing), self.assertRaises(RuntimeError):
                    capacity.protocol(args, Path(directory), Path(directory))
            client.return_value = "\n".join(checks)
            capacity.protocol(args, Path(directory), Path(directory))
            self.assertEqual(client.call_args.args[4], ["capacity", "0"])

    def test_ninth_window_opens_only_after_four_pairs(self):
        self.assertEqual(list(capacity.launch_groups(9)), [(1, 2), (3, 4), (5, 6), (7, 8), (9,)])
        for n in (4, 8):
            self.assertEqual(list(capacity.launch_groups(n)), [(i, i+1) for i in range(1, n, 2)])
        with TemporaryDirectory() as directory, patch("capacity.stage"), patch("capacity.windowed") as run:
            argv = ["capacity.py", "--address", "127.0.0.1", "--ninth-join", "--windowed",
                    "--output", str(Path(directory) / "logs")]
            with patch("sys.argv", argv):
                capacity.main()
            args = run.call_args.args[0]
            self.assertEqual((args.players, args.days, args.smapi_installer), (9, 0, None))

    def test_default_port_and_address_menu_are_required_for_every_ninth_join(self):
        host = "192.168.1.20"
        self.assertEqual(capacity.visit_address(host, 24642), host)
        self.assertEqual(capacity.visit_address(host, 24760), host + ":24760")
        lines = ["CHECK LAN address prompt", "CHECK LAN address opened character selection",
                 "CHECK only slot nine offered", "JOINED 9 Farm day=1", "CHECK roster 9 on Farm"]
        for missing in lines:
            with self.subTest(missing=missing), self.assertRaises(RuntimeError):
                capacity.check_ninth_join("\n".join(line for line in lines if line != missing), "test.log")
        with self.assertRaises(RuntimeError):
            capacity.check_ninth_join("\n".join(reversed(lines)), "test.log")
        capacity.check_ninth_join("\n".join(lines), "test.log")

    def test_single_visitor_uses_one_window_per_visit_and_a_fresh_probe(self):
        argv = ["capacity.py", "--address", "127.0.0.1", "--visit-ninth"]
        with TemporaryDirectory() as directory, patch("capacity.stage"), patch("capacity.windowed") as run:
            with patch("sys.argv", [*argv, "--output", str(Path(directory) / "logs")]):
                capacity.main()
            args = run.call_args.args[0]
            self.assertEqual((args.players, args.windowed, args.visit_ninth, args.days), (9, True, True, 0))
        for extras in (["--players", "8"], ["--ninth-join"], ["--days", "2"], ["--resume"],
                       ["--smapi-installer", "unused.zip"]):
            with self.subTest(args=extras), patch("capacity.stage") as stage, redirect_stderr(StringIO()):
                with patch("sys.argv", [*argv, *extras]), self.assertRaises(SystemExit):
                    capacity.main()
                stage.assert_not_called()

    def test_unverified_payload_never_reaches_extraction(self):
        with TemporaryDirectory() as directory:
            path = Path(directory) / "SMAPI-4.5.2-installer.zip"
            self.assertIsNone(verified(path))
            with path.open("wb") as stream:
                stream.truncate(41889142)  # correct length, wrong digest
            self.assertIsNone(verified(path))

    def test_isolated_homes_do_not_share_profiles_or_copy_previous_runs(self):
        with TemporaryDirectory() as directory:
            work = Path(directory)
            runtime = work / "runtime"
            (runtime / "Mods" / "Test").mkdir(parents=True)
            data = work / "library"
            data.write_bytes(b"test")
            (runtime / "local.dll").symlink_to(data)
            (runtime / "Mods" / "Test" / "config.json").write_text("{}")
            (runtime / "runner").write_bytes(b"test runner")
            first, second = runtime / "one", runtime / "two"
            capacity.isolate(runtime, first)
            (first / "Mods" / "Test" / "config.json").write_text('{"first": true}')
            (first / ".config" / "profile").touch()
            capacity.isolate(runtime, second)
            self.assertEqual((second / "Mods" / "Test" / "config.json").read_text(), "{}")
            self.assertFalse((second / ".config" / "profile").exists())
            self.assertFalse((second / "one").exists())
            self.assertTrue((second / "local.dll").samefile(data))
            self.assertFalse((second / "runner").samefile(first / "runner"))


if __name__ == "__main__":
    unittest.main()
