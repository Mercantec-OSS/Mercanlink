#!/bin/bash
set -euo pipefail
psql=(psql -X -U postgres -d appdb -v ON_ERROR_STOP=1)
dev=false
[[ "$ML_STAGE" == dev ]] && dev=true
case "${1:-}" in
  roles) "${psql[@]}" -v dev="$dev" -f /opt/mercanlink/roles.sql ;;
  add|disable)
    [[ "$2" =~ ^dev_[a-z][a-z0-9_]{1,39}$ ]] || exit 64
    if [[ $1 == disable ]]; then
      "${psql[@]}" -c "ALTER ROLE $2 NOLOGIN" -c "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE usename='$2'"
    else
      "${psql[@]}" -c "CREATE ROLE $2 NOLOGIN IN ROLE ml_developers"
      if $dev; then "${psql[@]}" -c "ALTER ROLE $2 IN DATABASE appdb SET role=ml_owner"; fi
      "${psql[@]}" -c "\\password $2" -c "ALTER ROLE $2 LOGIN"
    fi ;;
  service)
    [[ "$2" == ml_api || "$2" == ml_migrate ]] || exit 64
    "${psql[@]}" -c "\\password $2" -c "ALTER ROLE $2 LOGIN" ;;
  *) echo 'roles | add dev_name | disable dev_name | service ml_api|ml_migrate' >&2; exit 64 ;;
esac
