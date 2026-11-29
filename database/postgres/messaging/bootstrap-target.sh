#!/bin/sh
set -eu
# Administrator job only. Creates an empty target; never copies a used database.
: "${MESSAGING_DATABASE_NAME:=scdc_messaging}"
case "$MESSAGING_DATABASE_NAME" in ''|*[!a-z0-9_]*) echo 'Invalid Messaging database name' >&2; exit 1;; esac
test "$MESSAGING_DATABASE_NAME" != "$PGDATABASE"
export MESSAGING_SERVICE_PASSWORD="$(cat /run/secrets/messaging_database_password)"
exists=$(psql -XAt -v ON_ERROR_STOP=1 -v target="$MESSAGING_DATABASE_NAME" <<'SQL'
SELECT EXISTS(SELECT 1 FROM pg_database WHERE datname=:'target');
SQL
)
if [ "$exists" = t ]; then
  PGDATABASE="$MESSAGING_DATABASE_NAME" psql -XAt -v ON_ERROR_STOP=1 <<'SQL'
DO $$ BEGIN
  IF NOT EXISTS(SELECT 1 FROM scdc_migrations.service_baselines WHERE service='messaging' AND version=2026112908) THEN
    RAISE EXCEPTION 'Existing target has no matching Messaging baseline; no data was changed';
  END IF;
END $$;
SQL
  exit 0
fi
psql -X -v ON_ERROR_STOP=1 -v target="$MESSAGING_DATABASE_NAME" <<'SQL'
\getenv runtime_password MESSAGING_SERVICE_PASSWORD
BEGIN;
DO $$ BEGIN
 IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname='scdc_messaging_service') THEN
   RAISE EXCEPTION 'Messaging service role already exists without its database; review before provisioning';
 END IF;
END $$;
CREATE ROLE scdc_messaging_service NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS;
ALTER ROLE scdc_messaging_service PASSWORD :'runtime_password';
COMMIT;
CREATE DATABASE :"target";
SQL
unset MESSAGING_SERVICE_PASSWORD
export PGDATABASE="$MESSAGING_DATABASE_NAME"
psql -X -v ON_ERROR_STOP=1 -f /opt/scdc/messaging/schema.sql
psql -X -v ON_ERROR_STOP=1 -f /opt/scdc/messaging/baseline.sql
checksum=$(sha256sum /opt/scdc/messaging/schema.sql | cut -d ' ' -f 1)
psql -X -v ON_ERROR_STOP=1 -v baseline_checksum="$checksum" -v baseline_origin=transfer -v source_id='' -f /opt/scdc/messaging/service-baseline.sql
sed 's/scdc_messaging/scdc_messaging_service/g' /opt/scdc/messaging/runtime-grants.sql | psql -X -v ON_ERROR_STOP=1
echo 'Empty Messaging target initialized; runtime remains NOLOGIN until verified transfer.'
