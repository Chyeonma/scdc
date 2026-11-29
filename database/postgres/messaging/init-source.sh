#!/bin/sh
set -eu
# Entrypoint only, on a NEW source volume after schema/seed; never used for dev migration.
export PGUSER="$POSTGRES_USER" PGDATABASE="$POSTGRES_DB"
unset PGHOST
export PGPASSWORD="${POSTGRES_PASSWORD:-}"
export MESSAGING_DATABASE_NAME="${MESSAGING_DATABASE_NAME:-scdc_messaging}"
existing=$(psql -XAt -v ON_ERROR_STOP=1 -v target="$MESSAGING_DATABASE_NAME" <<'SQL'
SELECT EXISTS(SELECT 1 FROM pg_database WHERE datname=:'target');
SQL
)
test "$existing" = f || { echo 'Fresh initializer refuses an existing Messaging target.' >&2; exit 1; }
sh /opt/scdc/messaging/bootstrap-target.sh
psql -X -v ON_ERROR_STOP=1 -c 'ALTER ROLE scdc_messaging NOLOGIN'
source_id=$(psql -XAt -v ON_ERROR_STOP=1 -c "SELECT system_identifier::text||':'||(SELECT oid::text FROM pg_database WHERE datname=current_database())||':'||current_database() FROM pg_control_system()")
umask 077
archive=$(mktemp)
trap 'rm -f "$archive"' EXIT HUP INT TERM
pg_dump -Fc --schema=messaging --no-owner --no-privileges > "$archive"
export PGDATABASE="$MESSAGING_DATABASE_NAME"
psql -X -v ON_ERROR_STOP=1 -c 'DROP SCHEMA messaging CASCADE'
pg_restore --single-transaction --exit-on-error --no-owner --no-privileges --dbname="$PGDATABASE" "$archive"
sed 's/scdc_messaging/scdc_messaging_service/g' /opt/scdc/messaging/runtime-grants.sql | psql -X -v ON_ERROR_STOP=1
psql -X -v ON_ERROR_STOP=1 -v source_id="$source_id" <<'SQL'
BEGIN;
UPDATE scdc_migrations.service_baselines SET origin='fresh',source_id=:'source_id' WHERE service='messaging';
ALTER ROLE scdc_messaging_service LOGIN;
COMMIT;
SQL
echo 'Fresh Messaging seed copied to its own database; legacy writer frozen.'
