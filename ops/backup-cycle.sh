#!/bin/bash
# Run every minute on the Dokploy host. Requires the PROD container name.
set -eu
: "${ML_CONTAINER:?}" "${ML_ALERT_URL:?}" "${ML_STATE_DIR:?}"
umask 077
mkdir -p "$ML_STATE_DIR"
cd "$ML_STATE_DIR"
alert() {
  curl --fail --silent --max-time 10 -H 'Content-Type: application/json' \
    --data '{"severity":"critical","service":"mercanlink-prod","message":"Backup or WAL verification failed"}' "$ML_ALERT_URL"
}
backup() { docker exec -u postgres "$ML_CONTAINER" backup.sh "$@"; }
now=$(date +%s)
last=$(cat verified 2>/dev/null || echo 0)
if (( now-last >= 600 )); then alert; fi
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
