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
