"""The P1 shortcut selects local tests. A LAN run targets one disposable fixture."""
from contextlib import redirect_stderr
from io import StringIO
from pathlib import Path
import unittest
from unittest.mock import patch

import run


class P1NetworkTests(unittest.TestCase):
    def test_p1_is_a_deduplicated_local_group(self):
        options = run.parse_options(["--network-case", "p1", "--network-case", "field", "--impaired"])
        self.assertIsNone(options.lan_p1)
        self.assertTrue(options.impaired)
        self.assertCountEqual(options.network_case, (
            "field", "orchard", "woodlot", "greenhouse", "ranch", "buy-animal", "workshop",
            "smelting", "preserves", "passive", "elevator", "combat", "sword", "mining"))
        self.assertEqual(len(run.NETWORK_CASES), len(set(run.NETWORK_CASES)))
        self.assertEqual(run.parse_options(["--network-case", "field"]).network_case, ["field"])

    def test_ranch_selection_and_lan_restart_are_explicit(self):
        selected = run.parse_options(["--network-case", "ranch-controls", "--network-case", "ranch"])
        self.assertEqual(selected.network_case, ["ranch", "buy-animal", "barn-tools", "ranch-supplies"])
        combined = run.parse_options(["--network-case", "ranch-controls", "--network-case", "p1"])
        self.assertCountEqual(combined.network_case, (*run.P1_CASES, "barn-tools", "ranch-supplies"))
        endpoint = ["--lan-p1", "10.0.0.10:24761", "--network-case"]
        for case in ("ranch-resume", "barn-tools", "barn-tools-resume", "ranch-supplies", "ranch-supplies-resume"):
            self.assertEqual(run.parse_options([*endpoint, case]).network_case, [case])
        for options in (["--network-case", "barn-tools-resume"], [*endpoint, "ranch-controls"]):
            with redirect_stderr(StringIO()), self.assertRaises(SystemExit):
                run.parse_options(options)

    def test_ranch_dawn_targets_only_a_saved_lan_fixture(self):
        case = "ranch-supplies-dawn"
        option = ["--network-case", case]
        args = run.parse_options(["--lan-p1", "10.0.0.10:24761", *option])
        self.assertEqual(args.network_case, [case])
        with patch("run.network_client", return_value=f"PASS LAN {case} refreshed") as client:
            run.lan_p1(Path("build"), Path("results"), {}, args.lan_p1, case)
            self.assertEqual(client.call_args.args[4], ["lan-p1", case, "10.0.0.10"])
        self.assertNotIn(case, run.NETWORK_CASES)
        for local in (option, ["--network-case", "ranch-controls", *option]):
            with redirect_stderr(StringIO()), self.assertRaises(SystemExit):
                run.parse_options(local)

    def test_lan_uses_one_explicit_case_and_the_requested_endpoint(self):
        for ip in ("10.0.0.10", "172.16.1.20", "192.168.10.1"):
            options = run.parse_options(["--lan-p1", ip + ":24761", "--network-case", "greenhouse"])
            with patch("run.network_client", return_value="PASS LAN greenhouse") as client:
                run.lan_p1(Path("build"), Path("results"), {}, options.lan_p1, options.network_case[0])
                client.assert_called_once_with(Path("build"), Path("results/pair.log"), {}, 24761,
                                               ["lan-p1", "greenhouse", ip], 90)
            for wrong in ("PASS loopback greenhouse", "PASS LAN field", "PASS LAN greenhouse-extra"):
                with patch("run.network_client", return_value=wrong), self.assertRaisesRegex(RuntimeError, "LAN"):
                    run.lan_p1(Path("build"), Path("results"), {}, options.lan_p1, "greenhouse")

    def test_lan_rejects_other_destinations_and_ambiguous_runs_before_connecting(self):
        valid = ["--lan-p1", "10.0.0.10:24761", "--network-case", "ranch"]
        invalid = [valid[:2], valid[:-1] + ["p1"], valid[:-1] + ["pair"]]
        invalid += [["--lan-p1", name, *valid[2:]] for name in
                    ("localhost:24761", "203.0.113.10:24761", "127.0.0.1:24761", "169.254.3.4:24761",
                     "10.0.0.10", "10.0.0.10:0", "10.0.0.10:65536", "10.0.0.10:abc")]
        invalid += [valid + extra for extra in (["--network-case", "field"], ["--network"], ["--days", "1"],
                    ["--impaired"], ["--windowed"], ["--npc-network"], ["--lan-four", "10.0.0.11"],
                    ["--forage-journey", "coop"], ["--server", "unused"])]
        for argv in invalid:
            with self.subTest(argv=argv), redirect_stderr(StringIO()), self.assertRaises(SystemExit) as e:
                run.parse_options(argv)
            self.assertEqual(e.exception.code, 2)
