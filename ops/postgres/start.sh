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
hostssl appdb ml_api,ml_migrate $APP_CIDR scram-sha-256
EOF
web_roles=ml_web_dev,ml_web_dev_read
if [[ "$ML_STAGE" == prod ]]; then web_roles=ml_web_prod,ml_web_prod_edit; fi
if [[ -n "${ADMINER_IP:-}" ]]; then
  [[ $ADMINER_IP =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]] || exit 64
  echo "hostssl appdb $web_roles $ADMINER_IP/32 scram-sha-256" >> /run/ml/hba
  echo "hostssl postgres ml_studio_issuer $ADMINER_IP/32 scram-sha-256" >> /run/ml/hba
fi
echo "host all $web_roles all reject" >> /run/ml/hba
echo "hostssl appdb +ml_studio_clients $CONNECTOR_CIDR scram-sha-256" >> /run/ml/hba
echo "hostssl appdb +ml_developers $CONNECTOR_CIDR scram-sha-256" >> /run/ml/hba
set -- postgres -c ssl=on -c ssl_cert_file=/run/ml/server.crt -c ssl_key_file=/run/ml/server.key \
  -c hba_file=/run/ml/hba -c password_encryption=scram-sha-256
if [[ "$ML_STAGE" == prod && "${ARCHIVE_ENABLED:-false}" == true ]]; then
  for f in client known_hosts pgbackrest.conf; do
    install -m 600 -o postgres "/archive-config/$f" "/run/ml/$f"
  done
  mkdir -p /etc/pgbackrest
  ln -sf /run/ml/pgbackrest.conf /etc/pgbackrest/pgbackrest.conf
  ln -sf /run/ml/pgbackrest.conf /etc/pgbackrest.conf
  set -- "$@" -c archive_mode=on -c archive_timeout=300s -c 'archive_command=pgbackrest --stanza=mercanlink archive-push "%p"'
fi
exec docker-entrypoint.sh "$@"
