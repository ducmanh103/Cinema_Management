import json
from pathlib import Path
import tempfile
import time
import unittest
from unittest.mock import Mock, patch

import status


def request(text="/status", sender=123, kind="private", chat=123, **extra):
    return {"update_id": 7, "message": {"chat": {"id": chat, "type": kind},
            "from": {"id": sender}, "text": text, "date": time.time(), **extra}}


class StatusTests(unittest.TestCase):
    def test_only_fresh_private_admin_commands(self):
        self.assertTrue(status.authorized(request(), 123, time.time()))
        for item in [request("/ram"), request("/status extra"), request(sender=111),
                     request(kind="group"), request(chat=111), request(date=0),
                     request(forward_origin={}), {"edited_message": request()["message"]}]:
            self.assertFalse(status.authorized(item, 123, time.time()))

    def test_response_is_sent_only_to_admin(self):
        bot = status.Bot({"TELEGRAM_BOT_TOKEN": "dummy", "TELEGRAM_ALERT_CHAT_ID": "123"})
        bot.api = Mock(side_effect=[[request(sender=122)], [request()], True])
        self.assertEqual(bot.poll(0), 8)
        self.assertEqual(bot.api.call_count, 1)
        with patch.object(status, "status_text", return_value="report"):
            bot.poll(8)
        bot.api.assert_called_with("sendMessage", chat_id=123, text="report")

    def test_outdated_snapshot_cannot_show_green(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(status, "SUMMARY", Path(tmp) / "data"):
            snap = dict(checked=0, cpu=5, expiry=None, backup=None, failed=["PostgreSQL"])
            status.SUMMARY.write_text(json.dumps(snap))
            self.assertNotIn("✅", status.status_text())
            snap["checked"] = time.time()
            status.SUMMARY.write_text(json.dumps(snap))
            report = status.status_text()
            self.assertIn("RAM:", report)
            self.assertIn("✅ Website", report)
            self.assertIn("⚠️ PostgreSQL", report)


if __name__ == "__main__":
    unittest.main()
