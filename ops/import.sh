#!/bin/bash
# Accept a reviewed custom dump only. No overwrite, no schema cleanup.
set -euo pipefail
: "${ML_CONTAINER:?}" "${ML_STAGE:?}"
[[ $ML_STAGE == prod || $ML_STAGE == dev ]]
[[ $(docker exec "$ML_CONTAINER" printenv ML_STAGE) == "$ML_STAGE" ]]
[[ -s "$1" && "${2:-}" == "import-$ML_STAGE" ]]
run(){ docker exec -i -u postgres "$ML_CONTAINER" "$@"; }
sql(){ run psql -X -v ON_ERROR_STOP=1 -At -d appdb -c "$1"; }
[[ $(sql 'SELECT count(*) FROM pg_stat_user_tables') == 0 ]] || { echo 'Destination is not empty.' >&2; exit 1; }
[[ $(sql "SELECT count(*) FROM pg_roles WHERE rolcanlogin AND rolname <> 'postgres'") == 0 ]] || { echo 'Disable logins before import.' >&2; exit 1; }
run provision.sh roles
run pg_restore --single-transaction --exit-on-error --no-owner --no-acl --role=ml_owner -d appdb <"$1"
run provision.sh roles
sql 'SELECT count(*) FROM pg_stat_user_tables'
sql 'SELECT count(*) FROM "__EFMigrationsHistory"'
sql 'SELECT conname FROM pg_constraint WHERE NOT convalidated'
