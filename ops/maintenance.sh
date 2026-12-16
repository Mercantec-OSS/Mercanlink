#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
source ./maintenance.env
export ML_CONTAINER ML_ARCHIVE_DIR ML_STATE_DIR ML_ALERT_URL
case "$1" in
  backup) exec bash backup-cycle.sh ;;
  restore) bash restore-check.sh || { logger -p user.crit -t mercanlink-backup "Restore check failed"; exit 1; } ;;
  tls)
    if ! openssl x509 -in tls/prod/server.crt -noout -checkend 2592000 ||
       ! openssl x509 -in tls/dev/server.crt -noout -checkend 2592000; then
      bash issue-tls.sh tls "$ML_HOSTNAME"
    fi
    for stage in dev prod; do
      c="${ML_CONTAINER%prod-1}$stage-1"
      docker exec "$c" bash -ec 'for f in server.crt server.key; do
        if ! cmp -s "/tls/$f" "/run/ml/$f"; then install -m 600 -o postgres "/tls/$f" "/run/ml/$f"; fi
      done'
      docker exec -u postgres "$c" psql -d appdb -Atc 'SELECT pg_reload_conf()'
    done ;;
  *) exit 64 ;;
esac
