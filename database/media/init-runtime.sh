#!/bin/sh
set -eu
media_runtime_password=$(cat /run/secrets/media_database_password)
psql -X -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
    --set=media_runtime_password="$media_runtime_password" -f /opt/scdc/media/runtime-grants.sql
unset media_runtime_password
