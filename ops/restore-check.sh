#!/bin/bash
# Isolated PITR rehearsal, no published port, no production data mount.
set -euo pipefail
: "${ML_CONTAINER:?}" "${ML_ARCHIVE_DIR:?}"
point=ml_$(date -u +%Y%m%d%H%M%S)
docker exec -u postgres "$ML_CONTAINER" psql -X -v ON_ERROR_STOP=1 -d appdb \
  -c "SELECT pg_create_restore_point('$point')" -c "SELECT pg_switch_wal()"
docker exec -u postgres "$ML_CONTAINER" backup.sh check
image=$(docker inspect "$ML_CONTAINER" --format '{{.Image}}')
docker run --rm --tmpfs /var/lib/postgresql/data:rw,size="${ML_RESTORE_SIZE:-512m}" \
  -v "$ML_ARCHIVE_DIR:/config:ro" --entrypoint bash "$image" -seu -c '
  mkdir -p /run/ml
  cp /config/{client,known_hosts,pgbackrest.conf} /run/ml/
  chown -R postgres /run/ml "$PGDATA"
  chmod 700 "$PGDATA"
  ln -sf /run/ml/pgbackrest.conf /etc/pgbackrest.conf
  gosu postgres pgbackrest --stanza=mercanlink --type=name --target="$1" --target-action=promote restore
  gosu postgres pg_ctl -D "$PGDATA" -o "-c listen_addresses= -c archive_mode=off" -w -t 180 start
  for i in {1..120}; do
    result=$(gosu postgres psql -d appdb -Atc "SELECT NOT pg_is_in_recovery()" || true)
    if [[ $result == t ]]; then
      gosu postgres psql -d appdb -Atc "SELECT count(*) FROM pg_stat_user_tables"
      gosu postgres pg_ctl -D "$PGDATA" -m fast stop
      echo "Recovery OK: $1"
      exit 0
    fi
    sleep 1
  done
  exit 1' -- "$point"
