#!/usr/bin/env bash
# The public OneShield certificate is managed separately. Keep the origin key and subject.
set -euo pipefail
umask 077
[[ $# == 0 || ( $# == 1 && $1 == --dry-run ) ]] || exit 2
test -d nginx/certs
exec 8>.deploy.lock
flock -w 600 8
cd nginx/certs
cert=fullchain.pem
key=privkey.pem
if [[ $# == 0 ]] && openssl x509 -in "$cert" -noout -checkend $((30 * 86400)); then
  exit 0
fi

# Never replace a CA-managed chain or follow a Certbot symlink.
[[ -f $cert && ! -L $cert && -f $key && ! -L $key ]]
[[ $(grep -c 'BEGIN CERTIFICATE' "$cert") == 1 ]]
identity='CN=163.223.211.158,O=CinemaHub,L=Hanoi,ST=Hanoi,C=VN'
[[ $(openssl x509 -in "$cert" -noout -subject -nameopt RFC2253) == "subject=$identity" ]]
[[ $(openssl x509 -in "$cert" -noout -issuer -nameopt RFC2253) == "issuer=$identity" ]]
openssl verify -check_ss_sig -no_check_time -CAfile "$cert" "$cert"
work=$(mktemp -d .renew.XXXXXXXX)
trap 'rm -f "$work/new.pem"; rmdir "$work"' EXIT
openssl x509 -in "$cert" -signkey "$key" -sha256 -days 365 \
  -set_serial "0x$(openssl rand -hex 16)" -out "$work/new.pem"
openssl verify -check_ss_sig -CAfile "$work/new.pem" "$work/new.pem"
openssl x509 -in "$work/new.pem" -noout -checkend $((360 * 86400))
cmp <(openssl x509 -in "$cert" -pubkey -noout) <(openssl x509 -in "$work/new.pem" -pubkey -noout)
docker exec cinemahub_nginx nginx -t
if [[ $# == 1 ]]; then
  echo "Origin renewal dry run passed"
  exit 0
fi
reload() {
  docker exec cinemahub_nginx nginx -t && docker exec cinemahub_nginx nginx -s reload || return 1
  for i in {1..10}; do
    sleep 1
    if timeout 5 openssl s_client -connect 127.0.0.1:443 -servername cinemahubvn.io.vn </dev/null 2>/dev/null |
        openssl x509 -outform PEM | cmp -s - "$cert"; then
      return 0
    fi
  done
  return 1
}
cp -p "$cert" "$work/old.pem"
finish() {
  local status=$?
  trap - EXIT
  if (( status != 0 )); then
    echo "TLS reload failed. Restoring previous certificate." >&2
    mv "$work/old.pem" "$cert"
    reload || echo "Check Nginx manually" >&2
  fi
  rm -f "$work/old.pem" "$work/new.pem"
  rmdir "$work"
  exit "$status"
}
trap finish EXIT
chmod --reference="$cert" "$work/new.pem"
mv "$work/new.pem" "$cert"
reload
echo "Origin certificate renewed and verified"
