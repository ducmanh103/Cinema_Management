#!/usr/bin/env bash
# Run from an administrator-owned staging directory on the CinemaHub host.
set -euo pipefail
[[ $EUID == 0 ]]
cd "$(dirname "$0")"
src=$PWD
dest=/usr/local/lib/cinemahub-ops
test -s /etc/cinemahub/gdrive.conf
test -s /etc/cinemahub/backup-recipient
test -s /opt/cinemahub/scripts/backup-cinemahub.sh
for script in daily-backup.sh renew-origin.sh; do bash -n "$script"; done
systemd-analyze verify ./cinemahub-*.service ./cinemahub-*.timer
python3 -B test_monitor.py
python3 -B test_status.py
bash test-origin.sh
(cd /opt/cinemahub && bash "$src/renew-origin.sh" --dry-run)
install -d -m 0700 "$dest"
install -m 0700 daily-backup.sh renew-origin.sh monitor.py "$dest/"
install -D -m 0755 status.py /usr/local/lib/cinemahub-status/status.py
install -m 0644 cinemahub-*.service cinemahub-*.timer /etc/systemd/system/
systemctl daemon-reload
systemctl enable --now cinemahub-backup.timer cinemahub-origin.timer
systemctl start cinemahub-origin.service
if ! test -e /var/lib/cinemahub-ops/backup-ok; then
  systemctl start cinemahub-backup.service
fi
systemctl enable --now cinemahub-monitor.timer
systemctl start cinemahub-monitor.service
systemctl enable cinemahub-status.service
systemctl restart cinemahub-status.service
systemctl list-timers 'cinemahub-*' --all --no-pager
python3 -I "$dest/monitor.py" --check
