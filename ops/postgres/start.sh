#!/bin/bash
set -euo pipefail
case "$ML_STAGE" in dev|prod) ;; *) exit 64;; esac
install -d -o postgres -m 700 /run/ml
for f in server.crt server.key; do
  install -m 600 -o postgres "/tls/$f" "/run/ml/$f"
done
# Only personal accounts may enter through the connector. Application jobs
# use an isolated Docker network. No administrative network logins.
cat >/run/ml/hba <<EOF
local all postgres peer
local all all scram-sha-256
hostssl appdb +ml_developers $CONNECTOR_CIDR scram-sha-256
hostssl appdb ml_api,ml_migrate $APP_CIDR scram-sha-256
EOF
set -- postgres -c ssl=on -c ssl_cert_file=/run/ml/server.crt -c ssl_key_file=/run/ml/server.key \
  -c hba_file=/run/ml/hba -c password_encryption=scram-sha-256
if [[ "$ML_STAGE" == prod && "${ARCHIVE_ENABLED:-false}" == true ]]; then
  : "${PGBACKREST_REPO1_CIPHER_PASS:?}" "${PGBACKREST_REPO1_S3_KEY:?}" "${PGBACKREST_REPO1_S3_KEY_SECRET:?}"
  set -- "$@" -c archive_mode=on -c archive_timeout=300s -c 'archive_command=pgbackrest --stanza=mercanlink archive-push "%p"'
fi
exec docker-entrypoint.sh "$@"
