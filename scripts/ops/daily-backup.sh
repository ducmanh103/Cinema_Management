#!/usr/bin/env bash
set -euo pipefail
umask 077
cd /opt/cinemahub
exec 8>.deploy.lock
flock -w 1200 8
test -s /etc/cinemahub/gdrive.conf
# A missing source image is a warning during deployment but needs operator attention here.
log=$(mktemp)
trap 'rm -f "$log"' EXIT
VERIFY_RESTORE=1 bash scripts/backup-cinemahub.sh 2>&1 | tee "$log"
grep -q '^Restore OK$' "$log"
grep -q '^Verified: cinemahub:CinemaHub/Backups/' "$log"
if grep -q 'missing source images' "$log"; then exit 1; fi
touch /var/lib/cinemahub-ops/backup-ok
