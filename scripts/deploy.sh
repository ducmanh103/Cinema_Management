#!/usr/bin/env bash
# Update an existing CinemaHub stack without recreating PostgreSQL, its volumes or TLS services.
set -Eeuo pipefail
umask 077
cd /opt/cinemahub
exec 8>.deploy.lock
flock -w 30 8
stage=$(cd "$(dirname "$0")/.." && pwd)
files=(docker-compose.yml nginx/nginx.conf DB/CinemaManagement_PostgreSQL.sql scripts/backup-cinemahub.sh scripts/test-restore-cinemahub.sh scripts/backup-totals.sql scripts/deploy.sh)
compose=(docker compose --env-file .env.prod -f docker-compose.yml)
apply_files() {
  local src=$1 file
  for file in "${files[@]}"; do
    [[ -f "$src/$file" ]] || continue
    # Keep inode for files bind-mounted by the running containers.
    if ! cmp -s "$src/$file" "$file"; then cat "$src/$file" > "$file"; fi
  done
}
verify() {
  local image=$1
  [[ $(docker inspect -f '{{.Image}}' cinemahub_web) == "$(docker image inspect -f '{{.Id}}' "$image")" ]]
  [[ $(docker exec cinemahub_web curl -fsS --max-time 10 http://localhost:8080/ready) == Healthy ]]
  docker exec cinemahub_nginx nginx -t
  docker exec cinemahub_nginx nginx -s reload
  for n in {1..20}; do
    if [[ $(curl -sS --max-time 5 -o /dev/null -w '%{http_code}' http://127.0.0.1/health) == 200 ]] &&
       [[ $(curl -sS --max-time 8 -H 'Host: cinemahubvn.io.vn' -H 'X-Forwarded-Proto: https' -o /dev/null -w '%{http_code}' http://127.0.0.1/) == 200 ]]; then
      echo "Ready: $image"
      return 0
    fi
    sleep 1
  done
  echo "Proxy smoke test failed" >&2
  return 1
}
restore_release() {
  local old
  old=$(cat "$snapshot/image")
  echo "Rolling web back to $old. Database left intact."
  apply_files "$snapshot"
  cp -p "$snapshot/.env.prod" .env.prod
  # The first rollback may target the legacy compose file which hardcodes latest.
  printf 'services:\n  web_app:\n    image: "%s"\n' "$old" > "$snapshot/rollback.yml"
  "${compose[@]}" -f "$snapshot/rollback.yml" up --pull never -d --no-deps --wait --wait-timeout 120 web_app
  verify "$old"
}

if [[ ${1:-} == --rollback ]]; then
  snapshot=$(readlink -f releases/previous)
  [[ $snapshot == /opt/cinemahub/releases/* && -s $snapshot/image && -s $snapshot/.env.prod ]]
  restore_release
  exit 0
fi

[[ ${IMAGE:-} =~ ^ghcr\.io/[a-z0-9_.-]+/[a-z0-9_.-]+@sha256:[a-f0-9]{64}$ ]]
[[ ${REVISION:-} =~ ^[a-f0-9]{40}$ ]]
[[ $stage == /opt/cinemahub/incoming/* && -s .env.prod && -s /etc/cinemahub/backup-recipient ]]
for file in "${files[@]}"; do test -s "$stage/$file"; done
docker pull --quiet "$IMAGE"
[[ $(docker image inspect -f '{{index .Config.Labels "org.opencontainers.image.revision"}}' "$IMAGE") == "$REVISION" ]]
old_id=$(docker inspect -f '{{.Image}}' cinemahub_web)
old_ref=$(docker image inspect -f '{{index .RepoDigests 0}}' "$old_id")
[[ $old_ref == *@sha256:* ]]
docker image inspect "$old_ref" >/dev/null
mkdir -p releases
snapshot=$(mktemp -d "/opt/cinemahub/releases/$(date -u +%Y%m%dT%H%M%SZ).XXXXXX")
printf '%s\n' "$old_ref" > "$snapshot/image"
printf '%s\n' "$REVISION $IMAGE" > "$snapshot/target"
cp -p .env.prod "$snapshot/"
for file in "${files[@]}"; do
  if [[ -f $file ]]; then cp --parents -p "$file" "$snapshot/"; fi
done

# Only update once a complete encrypted backup has passed a disposable restore.
backup_args=()
if [[ ! -s /etc/cinemahub/gdrive.conf ]]; then
  echo "Offsite backup not configured. Local encrypted backup only."
  backup_args+=(--local-only)
fi
VERIFY_RESTORE=1 bash "$stage/scripts/backup-cinemahub.sh" "${backup_args[@]}"

env_file="$snapshot/new.env"
cp .env.prod "$env_file"
if [[ -n ${VPS_ENV_UPDATE_B64:-} ]]; then
  printf '%s' "$VPS_ENV_UPDATE_B64" | base64 -d | tr -d '\r' > "$snapshot/update"
  while IFS= read -r line || [[ -n $line ]]; do
    [[ $line == *=* && $line != \#* ]] || continue
    key=${line%%=*}
    [[ $key =~ ^[a-zA-Z_][a-zA-Z_0-9]*$ ]] || exit 1
    # A reused CI environment update may still contain the previous merchant.
    if [[ ${key^^} == VNPAY_* ]] && grep -Eq '^VNPAY_CONFIG_SOURCE=vps[[:space:]]*$' "$snapshot/.env.prod"; then
      continue
    fi
    sed -i "/^${key}=/d" "$env_file"
    printf '\n%s\n' "$line" >> "$env_file"
  done < "$snapshot/update"
  rm "$snapshot/update"
fi
sed -i '/^CINEMA_WEB_IMAGE=/d' "$env_file"
printf '\nCINEMA_WEB_IMAGE=%s\n' "$IMAGE" >> "$env_file"
chmod 600 "$env_file"
on_exit() {
  local rc=$?
  trap - EXIT
  if (( rc != 0 )); then
    echo "Release failed. Restoring saved files and image." >&2
    restore_release
  fi
  exit "$rc"
}
trap on_exit EXIT
apply_files "$stage"
mv "$env_file" .env.prod
"${compose[@]}" config --quiet
"${compose[@]}" up --pull never -d --no-deps --wait --wait-timeout 120 web_app
verify "$IMAGE"
ln -sfn "$snapshot" releases/previous
trap - EXIT
echo "Deployed $REVISION. Rollback image: $old_ref."
