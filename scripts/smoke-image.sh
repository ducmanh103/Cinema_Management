#!/usr/bin/env bash
# Smoke-test only disposable containers. No production env files, ports or volumes.
set -Eeuo pipefail
trap 'echo "Smoke check failed at line $LINENO" >&2' ERR
image=${1:?local image}
id=cinema-smoke-$(openssl rand -hex 6)
db=$id-db
web=$id-web
cleanup() {
  docker rm -fv "$web" "$db" "$id-missing" >/dev/null 2>&1 || true
  docker network rm "$id" >/dev/null 2>&1 || true
}
trap cleanup EXIT
docker network create --internal "$id" >/dev/null
export POSTGRES_PASSWORD=$(openssl rand -hex 24)
export ADMIN_INITIAL_PASSWORD=$(openssl rand -hex 24)
export QR_HMAC_SECRET=$(openssl rand -hex 32)
export PII_MASTER_KEY=$(openssl rand -hex 32)
export ConnectionStrings__DefaultConnection="Host=$db;Username=postgres;Database=postgres;Password=$POSTGRES_PASSWORD"
# Use the image's anonymous data volume so a database restart keeps the test schema.
# The cleanup trap removes this volume together with the temporary container.
docker run -d --name "$db" --network "$id" -e POSTGRES_PASSWORD postgres:16-alpine >/dev/null
for i in {1..45}; do
  if docker exec "$db" pg_isready -q -h 127.0.0.1 -U postgres; then break; fi
  sleep 1
done
docker exec -i -e PGOPTIONS=--client-min-messages=warning "$db" psql -Xq -v ON_ERROR_STOP=1 -U postgres < DB/CinemaManagement_PostgreSQL.sql >/dev/null
docker run -d --name "$id-missing" --network "$id" -e ConnectionStrings__DefaultConnection -e ADMIN_INITIAL_PASSWORD "$image" >/dev/null
[[ $(timeout 25 docker wait "$id-missing") == 1 ]]
docker logs "$id-missing" 2>&1 | grep 'Security:PiiMasterKey' >/dev/null
docker run -d --name "$web" --network "$id" -e ConnectionStrings__DefaultConnection -e ADMIN_INITIAL_PASSWORD -e QR_HMAC_SECRET -e PII_MASTER_KEY "$image" >/dev/null
check_web() {
  for i in {1..60}; do
    if docker exec "$web" curl -fsS --max-time 3 http://localhost:8080/ready 2>/dev/null | grep -qx Healthy; then
      docker exec "$web" sh -ec 'test "$(id -u)" = 1001; test -w /app/dp_keys; test -w /app/wwwroot/uploads'
      [[ $(docker exec "$web" curl -sS -H 'X-Forwarded-Proto: https' -o /dev/null -w '%{http_code}' http://localhost:8080/) == 200 ]]
      return
    fi
    sleep 1
  done
  echo 'Image readiness failed' >&2
  return 1
}
check_web
echo 'Startup OK'
docker restart "$web" >/dev/null
check_web
echo 'Restart OK'
docker stop "$db" >/dev/null
[[ $(docker exec "$web" curl -sS --max-time 25 -o /dev/null -w '%{http_code}' http://localhost:8080/ready) == 503 ]]
[[ $(docker exec "$web" curl -sS --max-time 5 -o /dev/null -w '%{http_code}' http://localhost:8080/health) == 200 ]]
docker start "$db" >/dev/null
check_web
echo 'Production image, restart, missing keys and database recovery OK'
