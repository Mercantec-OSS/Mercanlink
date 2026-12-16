#!/bin/bash
set -euo pipefail
umask 077
cd "${1:?TLS directory}"
host=${2:?DNS hostname}
[[ $host =~ ^[a-z0-9.-]+$ ]]
if [[ ! -e ca.key && ! -e ca.crt ]]; then
  openssl req -new -x509 -nodes -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 \
    -days 3650 -subj '/CN=Mercanlink PostgreSQL CA' -addext 'basicConstraints=critical,CA:TRUE' \
    -keyout ca.key -out ca.crt
fi
for stage in dev prod; do
  mkdir -p "$stage"
  openssl req -new -nodes -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 \
    -subj "/CN=$host" -keyout "$stage/new.key" -out "$stage/server.csr"
  openssl x509 -req -in "$stage/server.csr" -CA ca.crt -CAkey ca.key -CAcreateserial \
    -days 180 -extfile <(printf 'subjectAltName=DNS:%s,DNS:ml-%s\nextendedKeyUsage=serverAuth\n' "$host" "$stage") -out "$stage/new.crt"
  openssl verify -CAfile ca.crt -verify_hostname "$host" "$stage/new.crt"
  mv "$stage/new.key" "$stage/server.key"
  mv "$stage/new.crt" "$stage/server.crt"
done
