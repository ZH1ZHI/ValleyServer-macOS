import unittest

from host_usage import summarize


class HostUsageTests(unittest.TestCase):
    def test_excludes_startup_and_compares_disjoint_active_windows(self):
        samples = [(t * 5.0, t * 1024, 8 if 3 <= t <= 17 else 0) for t in range(21)]
        summary = summarize(samples, cpu_seconds=25, elapsed=100, players=8)
        self.assertEqual(summary["cpu_one_core_percent"], 25.0)
        self.assertEqual(summary["online_samples"], 15)
        self.assertEqual(summary["first_median_rss_bytes"], 5 * 1024)
        self.assertEqual(summary["last_median_rss_bytes"], 15 * 1024)
        self.assertEqual(summary["online_peak_rss_bytes"], 17 * 1024)

    def test_short_sessions_do_not_claim_a_trend(self):
        brief = summarize([(0, 1024, 0), (5, 2048, 8)], cpu_seconds=0.2, elapsed=6, players=8)
        self.assertEqual(brief["online_samples"], 1)
        self.assertNotIn("first_median_rss_bytes", brief)
        self.assertNotIn("last_median_rss_bytes", brief)
