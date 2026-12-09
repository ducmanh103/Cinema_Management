#!/usr/bin/env bash
set -euo pipefail

# Backup mã hóa PostgreSQL cho CinemaHub (chạy qua cron trên VPS: 0 3 * * * /opt/cinemahub/scripts/backup-postgres-encrypted.sh)
BACKUP_DIR="${BACKUP_DIR:-/opt/cinemahub/backups}"
CONTAINER_NAME="${CONTAINER_NAME:-cinemahub_postgres}"
DB_NAME="${DB_NAME:-CinemaManagement}"
DB_USER="${DB_USER:-postgres}"
RETENTION_DAYS="${RETENTION_DAYS:-14}"
PASS_FILE="${BACKUP_PASSPHRASE_FILE:-/opt/cinemahub/.backup.pass}"

if [ ! -s "$PASS_FILE" ]; then
  echo "Thiếu file mật khẩu backup mã hóa: $PASS_FILE" >&2
  exit 1
fi

umask 077
mkdir -p "$BACKUP_DIR"

STAMP="$(date +%Y%m%d-%H%M%S)"
OUT_FILE="$BACKUP_DIR/${DB_NAME}_${STAMP}.sql.gz.enc"

docker exec "$CONTAINER_NAME" pg_dump -U "$DB_USER" -d "$DB_NAME" --no-owner --no-privileges \
  | gzip -9 \
  | openssl enc -aes-256-cbc -pbkdf2 -salt -pass "file:$PASS_FILE" -out "$OUT_FILE"

chmod 600 "$OUT_FILE"
find "$BACKUP_DIR" -name "${DB_NAME}_*.sql.gz.enc" -type f -mtime +"$RETENTION_DAYS" -delete

echo "Đã tạo backup mã hóa: $OUT_FILE"
