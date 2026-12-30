"""Read-only /status for CinemaHub's configured private Telegram chat."""
from datetime import datetime, timedelta, timezone
import http.client
import json
import os
from pathlib import Path
import shutil
import sys
import time
import urllib.parse

SUMMARY = Path("/run/cinemahub-monitor/summary.json")
VN = timezone(timedelta(hours=7))
MENU = [{"command": "status", "description": "Xem RAM và tình trạng CinemaHub"}]


def status_text():
    now = time.time()
    mem = {line.split(":")[0]: int(line.split()[1]) for line in Path("/proc/meminfo").read_text().splitlines()}
    total = mem["MemTotal"]
    used = total - mem["MemAvailable"]
    disk = shutil.disk_usage("/")
    lines = ["CinemaHub · " + datetime.fromtimestamp(now, VN).strftime("%H:%M:%S %d/%m"),
             f"RAM: {used/1024:.0f}/{total/1024:.0f} MiB ({100*used/total:.1f}%)",
             f"Còn dùng được: {mem['MemAvailable']/1024:.0f} MiB",
             f"Swap: {(mem['SwapTotal']-mem['SwapFree'])/1024:.0f}/{mem['SwapTotal']/1024:.0f} MiB",
             f"Ổ đĩa: {disk.used/2**30:.1f}/{disk.total/2**30:.1f} GiB"]
    try:
        snapshot = json.loads(SUMMARY.read_text())
        age = int(now - snapshot["checked"])
        if not 0 <= age <= 150:
            raise ValueError
    except (OSError, ValueError, KeyError):
        return "\n".join(lines + ["⚠️ Chưa có dữ liệu giám sát mới."])
    if snapshot["cpu"] is not None:
        lines.append(f"CPU trung bình: {snapshot['cpu']:.1f}%")
    lines.append(f"\nKiểm tra cách đây {age} giây")
    failed = snapshot["failed"]
    for label, keys in (("Website", ["HTTPS /health", "Nginx /health", "Web /ready"]),
                        ("PostgreSQL", ["PostgreSQL"])):
        lines.append(("⚠️ " if any(k in failed for k in keys) else "✅ ") + label)
    if snapshot["expiry"]:
        lines.append("SSL công khai đến " + datetime.fromtimestamp(snapshot["expiry"], VN).strftime("%d/%m/%Y"))
    if snapshot["backup"]:
        lines.append("Backup Drive gần nhất: " + datetime.fromtimestamp(snapshot["backup"], VN).strftime("%H:%M %d/%m"))
    if failed:
        lines.append("⚠️ " + ", ".join(failed))
    return "\n".join(lines)


def authorized(update, admin, now):
    message = update.get("message", {})
    chat = message.get("chat", {})
    sender = message.get("from", {})
    return (chat.get("type") == "private" and chat.get("id") == admin
            and sender.get("id") == admin and not sender.get("is_bot", False)
            and "forward_origin" not in message and "via_bot" not in message
            and message.get("text", "").strip() == "/status"
            and -10 <= now - message.get("date", 0) <= 120)


class Bot:
    def __init__(self, settings):
        self.token = settings["TELEGRAM_BOT_TOKEN"]
        self.admin = int(settings["TELEGRAM_ALERT_CHAT_ID"])
        if self.admin <= 0 or not self.token:
            raise ValueError
        self.conn = http.client.HTTPSConnection("api.telegram.org", timeout=45)

    def api(self, method, **params):
        self.conn.request("POST", "/bot" + self.token + "/" + method,
                          urllib.parse.urlencode(params),
                          {"Content-Type": "application/x-www-form-urlencoded"})
        reply = self.conn.getresponse()
        data = json.load(reply)
        if reply.status != 200 or not data.get("ok"):
            raise RuntimeError
        return data["result"]

    def setup(self):
        chat = self.api("getChat", chat_id=self.admin)
        if chat["type"] != "private" or chat["id"] != self.admin or self.api("getWebhookInfo")["url"]:
            raise ValueError
        scope = json.dumps({"type": "chat", "chat_id": self.admin})
        if self.api("getMyCommands", scope=scope) != MENU:
            self.api("setMyCommands", scope=scope, commands=json.dumps(MENU))
        if self.api("getMyCommands", scope=scope) != MENU:
            raise RuntimeError
        print("Private /status menu verified", flush=True)

    def poll(self, offset):
        batch = self.api("getUpdates", timeout=25, offset=offset, allowed_updates='["message"]')
        if any(authorized(update, self.admin, time.time()) for update in batch):
            self.api("sendMessage", chat_id=self.admin, text=status_text())
        return batch[-1]["update_id"] + 1 if batch else offset


def main():
    creds = Path(os.environ["CREDENTIALS_DIRECTORY"]) / "telegram"
    bot = Bot(json.loads(creds.read_text()))
    bot.setup()
    offset = 0
    ready = False
    while True:
        try:
            offset = bot.poll(offset)
            if not ready:
                print("Telegram polling OK", flush=True)
                ready = True
        except (OSError, http.client.HTTPException, ValueError, RuntimeError):
            bot.conn.close()
            print("Telegram request failed, retrying", file=sys.stderr, flush=True)
            time.sleep(10)


if __name__ == "__main__":
    try:
        main()
    except Exception:
        # Telegram errors may contain a token or chat details.
        sys.exit("Status listener unavailable. Check private chat configuration and connection.")
