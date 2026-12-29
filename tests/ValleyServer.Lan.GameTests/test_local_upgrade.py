import unittest

from local_upgrade import check_sales


class UpgradeTests(unittest.TestCase):
    def test_rejects_replacement_stale_wallet_duplicate_and_lost_history(self):
        original = dict(WorldId="farm", Revision=5, ItemFlows=list(range(8)))
        current = dict(WorldId="farm", Revision=90, ItemFlows=list(range(20)),
                       Wallet={"Gold": {"0": 585}}, Calendar={"DayId": 4})
        check_sales(original, current)
        for delta in (dict(WorldId="elsewhere"), dict(Revision=5), dict(Wallet={"Gold": {"0": 195}}),
                      dict(ItemFlows=list(range(21))), dict(ItemFlows=list(range(1, 21))),
                      dict(Calendar={"DayId": 5})):
            with self.subTest(change=delta), self.assertRaises(RuntimeError):
                check_sales(original, dict(current, **delta))
