#!/usr/bin/env bash
# Isolated test with a disposable origin key. All Nginx operations are mocked.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
tmp=$(mktemp -d)
trap 'rm -rf -- "$tmp"' EXIT
cd "$tmp"
mkdir -p nginx/certs
cert=nginx/certs/fullchain.pem
openssl req -new -x509 -newkey rsa:2048 -nodes -days 2 \
  -subj '/C=VN/ST=Hanoi/L=Hanoi/O=CinemaHub/CN=163.223.211.158' \
  -keyout nginx/certs/privkey.pem -out "$cert" 2>/dev/null
cp "$cert" original.pem
docker() {
  [[ $1 == exec && $2 == cinemahub_nginx && $3 == nginx ]] || return 1
  if [[ $4 == -s && -e ../../simulate-failure ]]; then
    rm ../../simulate-failure
    return 1
  fi
}
timeout() { cat fullchain.pem; }
export -f docker timeout
bash "$here/renew-origin.sh" --dry-run
cmp original.pem "$cert"
touch simulate-failure
if bash "$here/renew-origin.sh"; then exit 1; fi
test ! -f simulate-failure
cmp original.pem "$cert"
bash "$here/renew-origin.sh"
openssl x509 -in "$cert" -noout -checkend $((360 * 86400))
cp "$cert" renewed.pem
bash "$here/renew-origin.sh"
cmp renewed.pem "$cert"
echo "Origin simulation passed"
