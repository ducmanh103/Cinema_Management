"""Run on the administrator's PC. Only the encrypted archive touches local disk."""
import argparse
import os
from pathlib import Path
import re
import subprocess
import tempfile


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", help="cinemahub-YYYYMMDDTHHMMSSZ.tar.age")
    parser.add_argument("--tools", type=Path, default=Path(os.getenv("LOCALAPPDATA", ".")) / "CinemaHub")
    parser.add_argument("--host", default="root@163.223.211.158")
    args = parser.parse_args()
    if not re.fullmatch(r"cinemahub-[0-9]{8}T[0-9]{6}Z\.tar\.age", args.archive):
        parser.error("Expected a CinemaHub archive name, without a directory")
    directory = args.tools.resolve()
    extension = ".exe" if os.name == "nt" else ""
    age = directory / ("age" + extension)
    key = directory / "cinemahub.agekey"
    for path in (age, key):
        if not path.is_file():
            parser.error(f"Missing {path.name} in tools directory")
    ssh = ["ssh", "-T", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
           "-o", "ConnectTimeout=10", "--", args.host]
    with tempfile.TemporaryDirectory(prefix="cinema-restore-") as work:
        archive = Path(work) / args.archive
        # Use Drive credentials only where the backup job already runs.
        with archive.open("xb") as output:
            subprocess.run([*ssh, "rclone --config /etc/cinemahub/gdrive.conf cat "
                            "cinemahub:CinemaHub/Backups/" + args.archive], stdout=output, check=True)
        with subprocess.Popen([age, "-d", "-i", key, archive], stdout=subprocess.PIPE) as decrypt:
            try:
                restore = subprocess.run([
                    *ssh,
                    "bash /opt/cinemahub/scripts/test-restore-cinemahub.sh",
                ], stdin=decrypt.stdout)
            finally:
                decrypt.stdout.close()
            if decrypt.wait() or restore.returncode:
                raise SystemExit("Drive restore verification failed")
    print("Drive download, age decryption and isolated restore completed")


if __name__ == "__main__":
    main()
