#!/bin/bash
set -euo pipefail
[[ "$ML_STAGE" == prod && "$ARCHIVE_ENABLED" == true ]] || exit 64
exec pgbackrest --stanza=mercanlink "$@"
