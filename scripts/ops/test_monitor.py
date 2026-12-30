import unittest
from unittest.mock import Mock

import monitor


class MonitorTests(unittest.TestCase):
    def setUp(self):
        self.state = {}
        self.send = Mock(return_value=True)

    def tick(self, bad, name="web", limit=3):
        return monitor.update(self.state, [(name, bad, limit)], self.send)

    def test_debounce_dedup_and_recovery(self):
        self.tick(True)
        self.tick(True)
        self.tick(False)
        self.send.assert_not_called()
        for _ in range(10):
            self.tick(True)
        self.send.assert_called_once()
        self.tick(False)
        self.tick(False)
        self.assertEqual(self.send.call_count, 2)
        self.assertIn("Đã phục hồi", self.send.call_args.args[0])

    def test_delivery_failure_and_delayed_recovery(self):
        self.send.return_value = False
        self.assertFalse(self.tick(True, limit=1))
        self.send.return_value = True
        self.assertTrue(self.tick(False))
        self.assertIn("Cảnh báo: web", self.send.call_args.args[0])
        self.assertIn("Đã phục hồi: web", self.send.call_args.args[0])
        self.tick(False)
        self.assertEqual(self.send.call_count, 2)

    def test_failed_recovery_is_retried(self):
        self.tick(True, limit=1)
        self.send.return_value = False
        self.assertFalse(self.tick(False))
        self.send.return_value = True
        self.assertTrue(self.tick(False))
        self.assertEqual(self.send.call_count, 3)

    def test_unknown_reading_never_clears_alert(self):
        self.tick(True, name="ssl", limit=1)
        self.tick(False)
        self.send.assert_called_once()
        self.assertEqual(self.state["active"], ["ssl"])


if __name__ == "__main__":
    unittest.main()
