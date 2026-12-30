#!/usr/bin/env bash
# Nhận luồng tar đã giải mã qua SSH. Chỉ phục hồi vào PostgreSQL tạm, tách mạng.
set -euo pipefail
script_dir=$(cd "$(dirname "$0")" && pwd)
umask 077
work=$(mktemp -d /dev/shm/cinemahub-restore.XXXXXXXX)
db=
cleanup() {
  if [[ -n $db ]]; then docker rm -f "$db" >/dev/null; fi
  rm -rf -- "$work"
}
trap cleanup EXIT
cd "$work"
tar -xf - --no-same-owner --no-same-permissions
sha256sum --check --strict --quiet SHA256SUMS
test -s recovery.env
test -d dp_keys
test -d uploads
db=$(docker run --rm -d --network none --memory 256m --cpus 0.5 \
  --tmpfs /var/lib/postgresql/data:rw,size=160m --tmpfs /var/run/postgresql \
  -e POSTGRES_HOST_AUTH_METHOD=trust postgres:16-alpine)
for i in {1..60}; do
  if docker exec "$db" pg_isready -h 127.0.0.1 -U postgres -q; then break; fi
  sleep 1
done
docker exec -i "$db" pg_restore -U postgres -d postgres --exit-on-error --no-owner --no-acl < database.dump
if [[ -s expected-totals ]]; then
  docker exec -i "$db" psql -XAtq -U postgres -v ON_ERROR_STOP=1 < "$script_dir/backup-totals.sql" > actual-totals
  cmp -s expected-totals actual-totals || { echo "Orders, tickets or payments changed during backup. Retry before deployment." >&2; exit 1; }
  echo "Orders, tickets and completed payments verified"
fi
docker exec -i "$db" psql -XAtq -U postgres -v ON_ERROR_STOP=1 <<'SQL'
SELECT 'Tables: ' || count(*) FROM pg_tables WHERE schemaname = 'public';
SELECT 'Movies: ' || count(*) FROM "Movies";
SQL
docker exec -i "$db" psql -XAtq -U postgres -v ON_ERROR_STOP=1 > images <<'SQL'
SELECT url FROM (SELECT "PosterUrl" AS url FROM "Movies" UNION SELECT "BannerUrl" FROM "Movies") m
WHERE url LIKE '/img/movies/%' OR url LIKE '/uploads/%'
   OR url LIKE 'https://res.cloudinary.com/%/image/upload/%/cinemahub/movies/%';
SQL
verified=0
while IFS= read -r url; do
  if [[ -f missing-images.txt ]] && grep -Fqx -- "$url" missing-images.txt; then
    echo "Missing at source: $url" >&2
    continue
  fi
  case "$url" in
    /uploads/*|/img/movies/*) file=${url#/} ;;
    https://res.cloudinary.com/*) file="cloudinary/${url#https://res.cloudinary.com/}" ;;
    *) exit 1 ;;
  esac
  [[ $file != *..* && -s $file ]] || { echo "Missing movie image" >&2; exit 1; }
  ((verified+=1))
done < images
echo "Verified movie images: $verified of $(wc -l < images)"
echo "Restore OK"
