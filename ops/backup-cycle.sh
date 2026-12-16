#!/bin/bash
# Run every minute on the Dokploy host. Requires the PROD container name.
set -eu
: "${ML_CONTAINER:?}" "${ML_STATE_DIR:?}"
umask 077
mkdir -p "$ML_STATE_DIR"
cd "$ML_STATE_DIR"
alert() {
  logger -p user.crit -t mercanlink-backup "Backup or WAL verification failed on $ML_CONTAINER"
  [[ -n "${ML_ALERT_URL:-}" ]] || return 0
  curl --fail --silent --max-time 10 -H 'Content-Type: application/json' \
    --data '{"severity":"critical","service":"mercanlink-prod","message":"Backup or WAL verification failed"}' "$ML_ALERT_URL" || logger -p user.crit -t mercanlink-backup "Webhook failed"
}
backup() { docker exec -u postgres "$ML_CONTAINER" backup.sh "$@"; }
now=$(date +%s)
last=$(cat verified 2>/dev/null || echo 0)
failed=$(docker exec -u postgres "$ML_CONTAINER" psql -X -At -d appdb -c 'SELECT failed_count FROM pg_stat_archiver')
if (( failed > $(cat failures 2>/dev/null || echo 0) )); then alert; fi
echo "$failed" >failures
if (( last > 0 && now-last >= 600 )); then alert; fi
if (( now-last >= 240 )); then
  if timeout 110 docker exec -u postgres "$ML_CONTAINER" backup.sh check; then
    echo "$now" >verified
  else
    alert
    exit 1
  fi
fi
# Do not lock out archive checks during a long backup.
exec 9>backup.lock
flock -n 9 || exit 0
today=$(date -u +%F)
if [[ $(cat daily 2>/dev/null || true) != "$today" ]]; then
  type=diff
  if [[ ! -s daily || $(date -u +%u) == 7 ]]; then type=full; fi
  backup --type="$type" backup || { alert; exit 1; }
  echo "$today" >daily
fi
