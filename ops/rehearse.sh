#!/bin/bash
# Compare two trusted PostgreSQL custom dumps inside a disposable instance.
# No host files, published ports, external network or persistent volume.
set -euo pipefail
[[ -s $1 && -s $2 ]]
id=$(docker run -d --network none --tmpfs /var/lib/postgresql/data:rw,size="${ML_RESTORE_SIZE:-512m}" \
  -e POSTGRES_PASSWORD="$(openssl rand -hex 32)" postgres:17)
trap 'docker rm -f "$id" >/dev/null' EXIT
for i in {1..60}; do
  docker exec "$id" pg_isready -U postgres -h 127.0.0.1 >/dev/null && break
  sleep 1
done
report(){
  docker exec "$id" createdb -U postgres "$1"
  docker exec -i "$id" pg_restore -U postgres --no-owner --no-acl --exit-on-error -d "$1" <"$2"
  docker exec -i "$id" psql -X -U postgres -At -v ON_ERROR_STOP=1 -d "$1" <<'SQL'
SET TIME ZONE 'UTC';
SELECT format(
  'SELECT %L, count(*), md5(coalesce(string_agg(digest, '''' ORDER BY digest), '''')) FROM (SELECT md5(to_jsonb(t)::text) digest FROM %I.%I t) r',
  schemaname||'.'||tablename,schemaname,tablename)
FROM pg_tables WHERE schemaname NOT IN ('pg_catalog','information_schema') ORDER BY 1
\gexec
SELECT schemaname,sequencename,last_value FROM pg_sequences ORDER BY 1,2;
SELECT conname FROM pg_constraint WHERE NOT convalidated ORDER BY 1;
SQL
}
a=$(report source_a "$1")
b=$(report source_b "$2")
diff -u --label source_a --label source_b <(echo "$a") <(echo "$b") || {
  echo 'Data differ. Reconcile both sources before import.' >&2
  exit 2
}
echo 'Matching row fingerprints and sequence values. Review schema separately.'
