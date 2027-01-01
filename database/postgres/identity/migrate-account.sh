#!/bin/sh
set -eu
case "$#:${1:-}" in
  '0:'|'1:--check'|'1:--check-upgrade') ;;
  *) echo 'Usage: migrate-account.sh [--check|--check-upgrade]' >&2; exit 2 ;;
esac
export PGPASSWORD="$(cat /run/secrets/identity_database_admin_password)"
for migration in 2026112901:20261129_acc-w05_validation.sql 2026112902:20261129_acc-w06_operator.sql 2026113001:20261130_acc-w07_retention.sql; do
  version=${migration%%:*}
  migration_path=/opt/scdc/identity/${migration#*:}
  checksum=$(sha256sum "$migration_path" | cut -d ' ' -f 1)
  if [ "$#" -eq 1 ]; then
    ready=$(psql -XAt -v ON_ERROR_STOP=1 -v mode="$1" -v version="$version" -v checksum="$checksum" <<'SQL'
SELECT COALESCE((SELECT checksum IS NOT DISTINCT FROM :'checksum' FROM identity.schema_migrations
  WHERE module='identity' AND version=:'version'::integer), :'mode' = '--check-upgrade');
SQL
)
    test "$ready" = t || { echo 'Identity account schema is not current; run make migrate before starting writers.' >&2; exit 1; }
    continue
  fi
  psql -X -v ON_ERROR_STOP=1 -v version="$version" -v checksum="$checksum" -v migration_path="$migration_path" <<'SQL'
BEGIN;
SET LOCAL lock_timeout='5s';
SELECT pg_advisory_xact_lock(1935893324,1);
SELECT EXISTS(SELECT 1 FROM identity.schema_migrations WHERE module='identity' AND version=:'version'::integer) AS applied \gset
\if :applied
SELECT checksum=:'checksum' AS matching FROM identity.schema_migrations WHERE module='identity' AND version=:'version'::integer \gset
\if :matching
\else
DO $$ BEGIN RAISE EXCEPTION 'Identity account migration checksum differs from the applied migration'; END $$;
\endif
\else
DO $$ BEGIN
  IF NOT has_schema_privilege(current_user,'identity','CREATE') THEN RAISE EXCEPTION 'Identity owner credential is required'; END IF;
  IF EXISTS(SELECT 1 FROM pg_stat_activity WHERE datname=current_database() AND usename='scdc_identity' AND pid<>pg_backend_pid())
  THEN RAISE EXCEPTION 'Stop and drain Identity runtime connections before the account upgrade'; END IF;
END $$;
\i :migration_path
INSERT INTO identity.schema_migrations(module,version,checksum) VALUES('identity',:'version'::integer,:'checksum');
\endif
COMMIT;
SQL
 done
unset PGPASSWORD
