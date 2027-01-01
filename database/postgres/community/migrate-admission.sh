#!/bin/sh
set -eu
case "$#:${1:-}" in
  '0:'|'1:--check'|'1:--check-upgrade') ;;
  *) echo 'Usage: migrate-admission.sh [--check|--check-upgrade]' >&2; exit 2 ;;
esac
# Runtime upgrades run after the frozen baseline has been transferred/cut over.
# The same script is also the final entrypoint on a fresh isolated preview DB.
export PGDATABASE="${COMMUNITY_DATABASE_NAME:-${POSTGRES_DB:-scdc_community}}"
export PGUSER="${PGUSER:-${POSTGRES_USER:-scdc}}"
migration_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
for migration in 2026113009:20261130_com-w09_admission.sql 2026113010:20261130_com-w10_invitations.sql; do
  version=${migration%%:*}
  migration_path=$migration_dir/${migration#*:}
  checksum=$(sha256sum "$migration_path" | cut -d ' ' -f 1)
  if [ "$#" -eq 1 ]; then
    ready=$(psql -XAt -v ON_ERROR_STOP=1 -v mode="$1" -v version="$version" -v checksum="$checksum" <<'SQL'
SELECT COALESCE((SELECT checksum IS NOT DISTINCT FROM :'checksum' FROM community.schema_migrations
  WHERE module='community' AND version=:'version'::integer), :'mode' = '--check-upgrade');
SQL
)
    test "$ready" = t || { echo 'Community admission schema is not current; run make migrate before starting writers.' >&2; exit 1; }
    continue
  fi
  psql -X -v ON_ERROR_STOP=1 -v version="$version" -v checksum="$checksum" -v migration_path="$migration_path" <<'SQL'
BEGIN;
SET LOCAL lock_timeout='5s';
SELECT pg_advisory_xact_lock(1935893324,2);
SELECT EXISTS(SELECT 1 FROM community.schema_migrations WHERE module='community' AND version=:'version'::integer) AS applied \gset
\if :applied
SELECT checksum=:'checksum' AS matching FROM community.schema_migrations WHERE module='community' AND version=:'version'::integer \gset
\if :matching
\else
DO $$ BEGIN RAISE EXCEPTION 'Community admission migration checksum differs'; END $$;
\endif
\else
DO $$ BEGIN
  IF NOT has_schema_privilege(current_user,'community','CREATE') THEN RAISE EXCEPTION 'Community owner credential is required'; END IF;
  IF EXISTS(SELECT 1 FROM pg_stat_activity WHERE datname=current_database() AND usename IN('scdc_community','scdc_community_service') AND pid<>pg_backend_pid())
  THEN RAISE EXCEPTION 'Stop and drain Community runtime connections before upgrading'; END IF;
END $$;
SELECT :'version'::integer <> 2026113010 OR EXISTS(SELECT 1 FROM community.schema_migrations WHERE module='community' AND version=2026113009) AS ordered \gset
\if :ordered
\else
DO $$ BEGIN RAISE EXCEPTION 'Apply Community admission before invitations'; END $$;
\endif
\i :migration_path
INSERT INTO community.schema_migrations(module,version,checksum) VALUES('community',:'version'::integer,:'checksum');
\endif
COMMIT;
SQL
done
