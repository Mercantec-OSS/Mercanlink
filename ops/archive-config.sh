#!/bin/bash
set -euo pipefail
umask 077
cd "${1:?archive directory}"
test -s client && test -s known_hosts && test -s cipher || exit 1
cat > pgbackrest.conf <<EOF
[global]
repo1-type=sftp
repo1-path=/data/mercanlink
repo1-sftp-host=${2:?private SFTP host}
repo1-sftp-host-port=21544
repo1-sftp-host-user=archive
repo1-sftp-private-key-file=/run/ml/client
repo1-sftp-known-host=/run/ml/known_hosts
repo1-sftp-host-key-check-type=strict
repo1-sftp-host-key-hash-type=sha256
repo1-cipher-type=aes-256-cbc
repo1-cipher-pass=$(cat cipher)
repo1-retention-full-type=time
repo1-retention-full=30
log-level-file=off
[mercanlink]
pg1-path=/var/lib/postgresql/data
EOF
