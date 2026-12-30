"""CinemaHub host checks. Runs once per minute, independently of the web container."""
import http.client
import json
import os
from pathlib import Path
import shutil
import ssl
import subprocess
import sys
import time
import urllib.parse

APP = Path("/opt/cinemahub")
STATE = Path("/var/lib/cinemahub-ops")
DOMAIN = "cinemahubvn.io.vn"
DAY = 86400


def telegram_settings():
    # Use the same two settings as Compose, even if the web container is down.
    settings = {}
    for line in (APP / ".env.prod").read_text().splitlines():
        key, _, value = line.partition("=")
        if key in ("TELEGRAM_BOT_TOKEN", "TELEGRAM_ALERT_CHAT_ID"):
            settings[key] = value.strip().strip("'\"")
    return settings


def telegram(method, **params):
    settings = telegram_settings()
    params["chat_id"] = settings["TELEGRAM_ALERT_CHAT_ID"]
    conn = http.client.HTTPSConnection("api.telegram.org", timeout=8)
    try:
        conn.request("POST", "/bot" + settings["TELEGRAM_BOT_TOKEN"] + "/" + method,
                     urllib.parse.urlencode(params),
                     {"Content-Type": "application/x-www-form-urlencoded"})
        reply = conn.getresponse()
        return reply.status == 200 and json.load(reply).get("ok") is True
    finally:
        conn.close()


def command(*args):
    try:
        result = subprocess.run(args, capture_output=True, timeout=6, text=True)
        return result.stdout.strip() if result.returncode == 0 else None
    except (OSError, subprocess.TimeoutExpired):
        return None


def public_health():
    conn = http.client.HTTPSConnection(DOMAIN, timeout=7)
    expiry = None
    try:
        conn.connect()
        expiry = ssl.cert_time_to_seconds(conn.sock.getpeercert()["notAfter"])
        conn.request("GET", "/health", headers={"Cache-Control": "no-cache"})
        reply = conn.getresponse()
        return reply.status == 200 and reply.read(64).strip() == b"Healthy", expiry
    except (OSError, http.client.HTTPException):
        return False, expiry
    finally:
        conn.close()


def cpu_usage(state):
    # /proc/stat includes guest time in user/nice. Count only the first eight fields.
    fields = list(map(int, Path("/proc/stat").read_text().splitlines()[0].split()[1:9]))
    total, idle = sum(fields), fields[3] + fields[4]
    old_total, old_idle = state.get("cpu", (0, 0))
    state["cpu"] = [total, idle]
    if not old_total or total <= old_total or idle < old_idle:
        return None
    return 100 * (1 - (idle - old_idle) / (total - old_total))


def checks(state):
    ok, expiry = public_health()
    state["expiry"] = expiry
    yield "HTTPS /health", not ok, 3
    # A failed handshake is reported by /health. Do not falsely clear an expiry warning.
    if expiry is not None:
        yield "SSL công khai còn dưới 14 ngày", expiry - time.time() < 14 * DAY, 1
    cert = APP / "nginx/certs/fullchain.pem"
    yield "SSL gốc lỗi hoặc còn dưới 21 ngày", command(
        "openssl", "x509", "-in", str(cert), "-checkend", str(21 * DAY), "-noout") is None, 2
    yield "Nginx /health", command("curl", "-fsS", "--max-time", "4",
                                   "http://127.0.0.1/health") != "Healthy", 3
    yield "Web /ready", command("docker", "exec", "cinemahub_web", "curl", "-fsS",
                                "--max-time", "4", "http://localhost:8080/ready") != "Healthy", 3
    yield "PostgreSQL", command("docker", "inspect", "-f", "{{.State.Health.Status}}",
                                "cinemahub_postgres") != "healthy", 3
    cpu = cpu_usage(state)
    state["usage"] = cpu
    if cpu is not None:
        yield "CPU ≥ 90%", cpu >= 90, 5
    mem = {line.split(":")[0]: int(line.split()[1]) for line in Path("/proc/meminfo").read_text().splitlines()}
    yield "RAM ≥ 90%", mem["MemAvailable"] * 10 <= mem["MemTotal"], 5
    disk = shutil.disk_usage("/var/backups/cinemahub")
    yield "Ổ đĩa ≥ 85%", disk.free / disk.total <= 0.15, 2
    for job in ("backup", "origin"):
        unit = "cinemahub-" + job
        yield "Lịch " + job, command("systemctl", "is-active", unit + ".timer") != "active", 2
        yield "Tác vụ " + job, command("systemctl", "show", "-p", "Result", "--value",
                                       unit + ".service") != "success", 2
    stamp = STATE / "backup-ok"
    yield "Chưa xác nhận backup Drive trong 26 giờ", (
        not stamp.exists() or time.time() - stamp.stat().st_mtime > 26 * 3600), 2


def update(state, readings, send):
    counts = state.setdefault("counts", {})
    active = set(state.get("active", []))
    reported = set(state.get("reported", []))
    pending = set(state.get("pending", []))
    for name, failed, limit in readings:
        counts[name] = min(limit, counts.get(name, 0) + 1) if failed else 0
        if counts[name] >= limit:
            active.add(name)
        elif not failed:
            active.discard(name)
    pending |= active - reported
    recovered = (pending | reported) - active
    lines = []
    if pending:
        lines.append("Cảnh báo: " + ", ".join(sorted(pending)))
    if recovered:
        lines.append("Đã phục hồi: " + ", ".join(sorted(recovered)))
    if lines:
        message = "CinemaHub VPS\n" + "\n".join(lines)
        print(message)
        if send(message):
            reported = active.copy()
            pending.clear()
    state.update(active=sorted(active), reported=sorted(reported), pending=sorted(pending))
    return not pending and active == reported


def notify(message):
    try:
        return telegram("sendMessage", text=message)
    except Exception:
        # Never log request URLs, response bodies or tokens.
        return False


def publish(state, readings, directory):
    # Root-owned tmpfs. Only the non-sensitive summary is readable by the status process.
    stamp = STATE / "backup-ok"
    summary = dict(checked=time.time(), cpu=state["usage"], expiry=state["expiry"],
                   backup=stamp.stat().st_mtime if stamp.exists() else None,
                   failed=[name for name, bad, _ in readings if bad])
    tmp = directory / "summary.tmp"
    tmp.write_text(json.dumps(summary))
    tmp.chmod(0o644)
    tmp.replace(directory / "summary.json")
    # systemd LoadCredential passes just these two fields to the isolated listener.
    creds = directory / "telegram.json"
    data = json.dumps(telegram_settings(), sort_keys=True)
    previous = creds.read_text() if creds.exists() else None
    if previous != data:
        tmp = directory / "telegram.tmp"
        tmp.write_text(data)
        tmp.chmod(0o600)
        tmp.replace(creds)
        if previous is not None:
            command("systemctl", "try-restart", "--no-block", "cinemahub-status.service")


def main():
    if sys.argv[1:] == ["--check"]:
        failed = [name for name, bad, _ in checks({}) if bad]
        print("Checks:", ", ".join(failed) if failed else "OK")
        try:
            chat = telegram("getChat")
        except Exception:
            chat = False
        print("Telegram getChat:", "OK" if chat else "FAILED")
        return int(bool(failed) or not chat)
    if len(sys.argv) != 1:
        return 2
    path = STATE / "monitor.json"
    state = json.loads(path.read_text()) if path.exists() else {}
    readings = list(checks(state))
    delivered = update(state, readings, notify)
    tmp = path.with_suffix(".tmp")
    tmp.write_text(json.dumps(state))
    os.replace(tmp, path)
    if os.getenv("RUNTIME_DIRECTORY"):
        publish(state, readings, Path(os.environ["RUNTIME_DIRECTORY"]))
    if not delivered:
        print("Telegram delivery failed. Retry at next check.", file=sys.stderr)
    return int(not delivered)


if __name__ == "__main__":
    sys.exit(main())
