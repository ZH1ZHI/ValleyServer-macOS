"""Negative checks for the short, independent two-player race receipt."""
from copy import deepcopy
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from audit_race import STAGES, race_receipts, report, traffic


class RaceAuditTests(unittest.TestCase):
    def test_requires_both_links_for_each_player_and_real_impairment(self):
        link = dict(received=41, dropped=1, forwarded=40, duplicates=1, delayed=2)
        two = [dict(up=link, down=link) for _ in range(2)]
        self.assertEqual(traffic(two), {key: 4 * count for key, count in link.items()})
        for bad in (two[:1], two + two[:1], [two[0], dict(up=link)],
                    [dict(up=dict(link, delayed=0), down=dict(link, delayed=0))] * 2):
            with self.subTest(bad=bad), self.assertRaises(RuntimeError):
                traffic(bad)
        for change in (dict(forwarded=41), dict(forwarded=0, received=1), dict(received=-1),
                       dict(delayed=41), dict(duplicates=True), dict(name="redacted")):
            peer = deepcopy(two[1])
            peer["down"] = dict(link, **change)
            with self.subTest(change=change), self.assertRaises(RuntimeError):
                traffic([two[0], peer])

    def test_both_winner_orders_match_client_bags_and_experience(self):
        def line(player, qty):
            return f"RACE player {player} silver {qty} XP {14 + 7 * qty}\n"
        for winner in (1, 2):
            first = line(1, 2 - winner) + line(2, winner - 1)
            both = line(1, 1) + line(2, 1)
            owners = [winner, 3 - winner]
            race_receipts("race-confirm", first, [winner])
            race_receipts("race-refresh", first + both, owners)
            race_receipts("race-return", both, owners)
            for bad in (first, both, both + both, first + both + both, (first + both).replace("21", "28")):
                with self.subTest(winner=winner, bad=bad), self.assertRaisesRegex(RuntimeError, "XP"):
                    race_receipts("race-refresh", bad, owners)

    def test_incomplete_or_reordered_stops_do_not_pass(self):
        with TemporaryDirectory() as temp:
            folder = Path(temp)
            for steps in (STAGES[:-1], STAGES + STAGES[-1:], STAGES[::-1]):
                (folder / "journey.jsonl").write_text("".join(json.dumps(dict(case=s)) + "\n" for s in steps))
                with self.assertRaisesRegex(RuntimeError, "incomplete|reordered"):
                    report(folder)
