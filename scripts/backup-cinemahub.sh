#!/usr/bin/env bash
set -euo pipefail
umask 077
[[ $# == 0 || ( $# == 1 && $1 == --local-only ) ]] || { echo "Usage: $0 [--local-only]" >&2; exit 2; }

out=/var/backups/cinemahub
config=/etc/cinemahub
mkdir -p "$out"
exec 9>"$out/.lock"
flock -n 9 || { echo "Backup already running" >&2; exit 1; }
name="cinemahub-$(date -u +%Y%m%dT%H%M%SZ).tar.age"
work=$(mktemp -d /dev/shm/cinemahub.XXXXXXXX)
trap 'rm -rf -- "$work"; rm -f -- "$out/$name.part"' EXIT

docker exec cinemahub_postgres sh -ec '
  exec pg_dump -Fc --no-owner --no-privileges -U "$POSTGRES_USER" -d "$POSTGRES_DB"
' > "$work/database.dump"
docker exec -i cinemahub_postgres pg_restore --list < "$work/database.dump" >/dev/null
if [[ ${VERIFY_RESTORE:-0} == 1 ]]; then
  # Compare aggregate values only. Never emit sales totals into public CI logs.
  docker exec -i cinemahub_postgres sh -ec '
    exec psql -XAtq -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"
  ' < "$(dirname "$0")/backup-totals.sql" > "$work/expected-totals"
fi
docker cp cinemahub_web:/app/wwwroot/uploads "$work/uploads"
docker cp cinemahub_web:/app/dp_keys "$work/dp_keys"
# Chỉ giữ các khóa cần cho dữ liệu đã mã hóa và vé đã phát hành.
docker exec cinemahub_web sh -ec '
  printf "PII_MASTER_KEY=%s\nQR_HMAC_SECRET=%s\n" "${Security__PiiMasterKey:-${PII_MASTER_KEY:?}}" "${Security__QrSecret:-${QR_HMAC_SECRET:?}}"
  blind=${Security__BlindIndexKey:-${BLIND_INDEX_KEY:-}}
  if [ -n "$blind" ]; then printf "BLIND_INDEX_KEY=%s\n" "$blind"; fi
' > "$work/recovery.env"

# Sao lưu ảnh gốc của CinemaHub kể cả khi URL trong DB trỏ sang Cloudinary.
docker exec -i cinemahub_postgres sh -ec '
  exec psql -XAtq -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"
' > "$work/movie-images.txt" <<'SQL'
SELECT url FROM (SELECT "PosterUrl" AS url FROM "Movies" UNION SELECT "BannerUrl" FROM "Movies") m
WHERE url LIKE '/img/movies/%' OR url LIKE '/uploads/%'
   OR url LIKE 'https://res.cloudinary.com/%/image/upload/%/cinemahub/movies/%';
SQL
if grep -q '^/img/movies/' "$work/movie-images.txt"; then
  mkdir "$work/img"
  docker cp cinemahub_web:/app/wwwroot/img/movies "$work/img/movies"
fi
while IFS= read -r url; do
  if [[ $url == /uploads/* || $url == /img/movies/* ]]; then
    if [[ $url == *..* || ! -s $work$url ]]; then
      printf '%s\n' "$url" >> "$work/missing-images.txt"
    fi
    continue
  fi
  [[ $url =~ ^https://res\.cloudinary\.com/[a-z0-9_-]+/image/upload/v[0-9]+/cinemahub/movies/[a-zA-Z0-9_-]+\.(jpg|jpeg|webp|png|gif|avif)$ ]] || exit 1
  dest="$work/cloudinary/${url#https://res.cloudinary.com/}"
  mkdir -p "$(dirname "$dest")"
  # Giữ đường dẫn theo URL trong DB nhưng lấy bản gốc chưa bị CDN nén.
  original=${url/\/image\/upload\//\/image\/upload\/fl_original\/}
  if ! curl -fsS --max-time 60 --max-filesize 15728640 --retry 2 "$original" -o "$dest" || ! test -s "$dest"; then
    rm -f "$dest"
    printf '%s\n' "$url" >> "$work/missing-images.txt"
  elif [[ ${url##*/} =~ ^([a-f0-9]{64})\. ]] && [[ ${BASH_REMATCH[1]} != "$(sha256sum "$dest" | cut -d' ' -f1)" ]]; then
    echo "Cloudinary original checksum mismatch: ${url##*/}" >&2
    exit 1
  fi
done < "$work/movie-images.txt"
if [[ -f $work/missing-images.txt ]]; then
  echo "Warning: $(wc -l < "$work/missing-images.txt") missing source images. See missing-images.txt." >&2
fi

if [[ ${VERIFY_RESTORE:-0} == 1 ]]; then
  (cd "$work" && find . -type f ! -name SHA256SUMS -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS)
  tar -C "$work" -cf - . | bash "$(dirname "$0")/test-restore-cinemahub.sh"
fi
(
  cd "$work"
  find . -type f ! -name SHA256SUMS -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS
  tar -cf - .
) | age -R "$config/backup-recipient" -o "$out/$name.part"
mv "$out/$name.part" "$out/$name"
echo "Encrypted: $out/$name"
if [[ ${1:-} != --local-only ]]; then
  remote="cinemahub:CinemaHub/Backups/$name"
  export RCLONE_CONFIG="$config/gdrive.conf"
  test -s "$RCLONE_CONFIG" || { echo "Google Drive is not configured" >&2; exit 1; }
  rclone copyto --immutable --checksum "$out/$name" "$remote"
  remote_hash=$(rclone md5sum "$remote" | awk '{print $1}')
  [[ "$remote_hash" == "$(md5sum "$out/$name" | awk '{print $1}')" ]] || { echo "Drive checksum mismatch" >&2; exit 1; }
  echo "Verified: $remote"
  if [[ ! -f $work/missing-images.txt ]]; then
    find "$out" -maxdepth 1 -name 'cinemahub-????????T??????Z.tar.age' -type f -mtime +14 -delete
  fi
fi
