#!/bin/bash
# Only run in an empty disposable test database as the postgres OS user.
set -euo pipefail
[[ "$CONNECTOR_CIDR" == 127.0.0.1/32 && "$1" == disposable ]] || exit 64
admin=(psql -X -v ON_ERROR_STOP=1 -d appdb)
provision.sh roles >/dev/null
export PGPASSWORD=$(openssl rand -hex 24)
"${admin[@]}" <<'SQL'
\getenv pass PGPASSWORD
CREATE ROLE dev_test LOGIN PASSWORD :'pass' IN ROLE ml_developers;
SET ROLE ml_owner;
CREATE TABLE check_access(id int);
INSERT INTO check_access VALUES(1);
SQL
client=(psql -X -v ON_ERROR_STOP=1 -U dev_test -d appdb -h 127.0.0.1)
export PGSSLMODE=require
[[ "$("${client[@]}" -Atc 'SELECT id FROM check_access')" == 1 ]]
if [[ $ML_STAGE == prod ]]; then
  for sql in 'UPDATE check_access SET id=2' 'DROP TABLE check_access' 'CREATE TABLE illegal(id int)' 'SET ROLE ml_owner'; do
    if "${client[@]}" -c "$sql"; then exit 1; fi
  done
else
  "${client[@]}" -c 'SET ROLE ml_owner; ALTER TABLE check_access ADD name text; UPDATE check_access SET id=2; DROP TABLE check_access'
fi
if PGSSLMODE=disable "${client[@]}" -c 'SELECT 1'; then exit 1; fi
provision.sh disable dev_test
if "${client[@]}" -c 'SELECT 1'; then exit 1; fi
echo "$ML_STAGE OK"
