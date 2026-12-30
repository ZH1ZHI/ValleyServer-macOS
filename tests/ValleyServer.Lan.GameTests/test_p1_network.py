"""The P1 shortcut selects local tests. A LAN run targets one disposable fixture."""
from contextlib import redirect_stderr
from io import StringIO
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import run


class HeadlessClientTests(unittest.TestCase):
    def test_local_dependency_manifest_is_optional_and_stays_in_the_game_folder(self):
        with TemporaryDirectory() as directory, patch.object(run.subprocess, "run"), \
                patch.object(run.subprocess, "check_output", return_value="10.0.403 [/sdk]"):
            game = Path(directory) / "game"
            game.mkdir()
            (game / "Stardew Valley.dll").touch()
            (game / "Stardew Valley.runtimeconfig.json").touch()
            manifest = game / "Stardew Valley.deps.json"
            for present in (False, True):
                work = Path(directory) / str(present)
                work.mkdir()
                if present:
                    manifest.write_text("{}")
                run.stage(game, work, None, windowed=False, lan_only=True)
                link = work / "client.deps.json"
                self.assertEqual(link.is_symlink(), present)
                if present:
                    self.assertTrue(link.samefile(manifest))


class P1NetworkTests(unittest.TestCase):
    def test_p1_is_a_deduplicated_local_group(self):
        options = run.parse_options(["--network-case", "p1", "--network-case", "field", "--impaired"])
        self.assertIsNone(options.lan_p1)
        self.assertTrue(options.impaired)
        self.assertCountEqual(options.network_case, (
            "field", "orchard", "woodlot", "greenhouse", "ranch", "buy-animal", "pasture", "grass-starter", "grass-bag", "scythe",
            "cut-crops", "cut-full", "cut-rice", "cut-wheat", "cut-fiber", "cut-race", "cut-indoor",
            "cut-mixed", "cut-mixed-full", "workshop",
            "smelting", "preserves", "passive", "elevator", "combat", "sword", "pursuit", "mining"))
        self.assertEqual(len(run.NETWORK_CASES), len(set(run.NETWORK_CASES)))
        self.assertEqual(run.parse_options(["--network-case", "field"]).network_case, ["field"])

    def test_menu_cases_have_disposable_lan_fixtures(self):
        opts = run.parse_options(["--network-case", "menus", "--network-case", "barn-menu"])
        self.assertCountEqual(opts.network_case, run.MENU_CASES)
        for case in run.MENU_CASES:
            one = run.parse_options(["--lan-p1", "192.168.1.52:24642", "--network-case", case])
            self.assertEqual(one.network_case, [case])

    def test_ranch_selection_and_lan_restart_are_explicit(self):
        selected = run.parse_options(["--network-case", "ranch-controls", "--network-case", "ranch"])
        self.assertEqual(selected.network_case, ["ranch", "buy-animal", "pasture", "grass-starter", "grass-bag", "scythe", "barn-tools", "ranch-supplies", "layout", "breeding", "calf-name", "incubation", "incubator-input", "well-layout"])
        combined = run.parse_options(["--network-case", "ranch-controls", "--network-case", "p1"])
        self.assertCountEqual(combined.network_case, (*run.P1_CASES, "barn-tools", "ranch-supplies", "layout", "breeding", "calf-name", "incubation", "incubator-input", "well-layout"))
        endpoint = ["--lan-p1", "10.0.0.10:24761", "--network-case"]
        for case in ("ranch-resume", "layout", "layout-resume", "breeding", "breeding-resume", "calf-name", "calf-name-resume", "incubation", "incubation-resume", "barn-tools", "barn-tools-resume",
                     "incubation-hatch", "incubation-rejoin", "incubator-input", "incubator-input-resume", "ranch-supplies", "ranch-supplies-resume",
                     "well-menu-resume", "well-layout", "well-layout-resume"):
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

    def test_lan_coop_steps_target_one_private_host_and_match_the_reply(self):
        stages = ("spring", "spring-resume", "spring-market", "ranch-funds", "income-0", "income-1",
                  "coop-store", "coop-build", "coop-ready", "coop-stock", "coop-care", "coop-confirm")
        for step in stages:
            with self.subTest(step=step):
                args = run.parse_options(["--lan-p1", "10.0.0.10:24767", "--coop-step", step])
                self.assertEqual(args.coop_step, [step])
                self.assertEqual((args.lan_route, args.lan_step), ("coop", step))
                self.assertIsNone(args.network_case)
                with patch("run.network_client", return_value=f"PASS LAN {step} day") as client:
                    run.lan_p1(Path("work"), Path("trial"), {}, args.lan_p1, args.lan_step, route=args.lan_route)
                    self.assertEqual(client.call_args.args[3:5], (24767, ["lan-coop", step, "10.0.0.10"]))
                    if step in ("coop-store", "coop-ready", "income-0", "income-1"):
                        self.assertGreater(client.call_args.args[5], 180)
        for wrong in ("PASS loopback coop-build", "PASS LAN coop-ready", "PASS LAN coop-build-extra"):
            with patch("run.network_client", return_value=wrong), self.assertRaisesRegex(RuntimeError, "LAN"):
                run.lan_p1(Path("work"), Path("trial"), {}, args.lan_p1, "coop-build", route="coop")

    def test_lan_well_runs_one_named_stage_on_the_same_disposable_farm(self):
        steps = ("spring", "spring-resume", "spring-market", "ranch-funds", "income-0", "income-1",
                 "coop-store", "well-build", "well-ready", "well-confirm")
        self.assertEqual(run.WELL_STEPS, steps)
        for step in steps:
            with self.subTest(step=step):
                args = run.parse_options(["--lan-p1", "10.0.0.10:24768", "--well-step", step])
                self.assertEqual(args.well_step, [step])
                self.assertEqual((args.lan_route, args.lan_step), ("well", step))
                with patch("run.network_client", return_value=f"PASS LAN {step} day") as client:
                    run.lan_p1(Path("work"), Path("trial"), {}, args.lan_p1, args.lan_step, route=args.lan_route)
                    self.assertEqual(client.call_args.args[3:5], (24768, ["lan-well", step, "10.0.0.10"]))
                    if step in ("coop-store", "income-0", "income-1"):
                        self.assertGreater(client.call_args.args[5], 180)
        for wrong in ("PASS loopback well-ready", "PASS LAN well-build", "PASS LAN well-ready-extra"):
            with patch("run.network_client", return_value=wrong), self.assertRaisesRegex(RuntimeError, "LAN"):
                run.lan_p1(Path("work"), Path("trial"), {}, args.lan_p1, "well-ready", route="well")

    def test_lan_well_requires_its_own_step_and_private_address(self):
        target = ["--lan-p1", "192.168.1.20:24768"]
        step = ["--well-step", "well-build"]
        invalid = [step, [*target, "--well-step", "coop-build"], [*target, "--coop-step", "well-ready"],
                   ["--lan-p1", "127.0.0.1:24768", *step], ["--lan-p1", "203.0.113.2:24768", *step]]
        for other in (["--well-step", "well-ready"], ["--coop-step", "coop-store"], ["--network-case", "well-menu"],
                      ["--server", "unused"], ["--forage-journey", "well"], ["--impaired"], ["--windowed"]):
            invalid.append([*target, *step, *other])
        for argv in invalid:
            with self.subTest(argv=argv), redirect_stderr(StringIO()), self.assertRaises(SystemExit):
                run.parse_options(argv)

    def test_lan_coop_cannot_mix_steps_or_fall_back_to_loopback(self):
        target = ["--lan-p1", "192.168.1.20:24767"]
        visit = ["--coop-step", "coop-build"]
        invalid = [visit, [*target, "--coop-step", "cart-buy"],
                   ["--lan-p1", "203.0.113.2:24767", *visit], ["--lan-p1", "127.0.0.1:24767", *visit]]
        for extra in (["--coop-step", "coop-ready"], ["--network-case", "ranch"], ["--network"],
                      ["--server", "unused"], ["--days", "21"], ["--impaired"], ["--npc-network"],
                      ["--forage-journey", "coop"], ["--windowed"], ["--lan-four", "10.1.2.3"]):
            invalid.append([*target, *visit, *extra])
        for argv in invalid:
            with self.subTest(argv=argv), redirect_stderr(StringIO()), self.assertRaises(SystemExit):
                run.parse_options(argv)

    def test_lan_uses_one_explicit_case_and_the_requested_endpoint(self):
        for ip in ("10.0.0.10", "172.16.1.20", "192.168.10.1"):
            options = run.parse_options(["--lan-p1", ip + ":24761", "--network-case", "greenhouse"])
            self.assertEqual((options.lan_route, options.lan_step), ("p1", "greenhouse"))
            with patch("run.network_client", return_value="PASS LAN greenhouse") as client:
                run.lan_p1(Path("build"), Path("results"), {}, options.lan_p1, options.lan_step, route=options.lan_route)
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
