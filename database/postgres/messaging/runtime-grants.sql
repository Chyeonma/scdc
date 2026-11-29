-- Run as owner; runtime cannot create objects, edit lineage, lower fences or replace receipts.
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
REVOKE ALL ON SCHEMA messaging FROM PUBLIC;
REVOKE ALL ON ALL TABLES IN SCHEMA messaging FROM PUBLIC;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA messaging FROM PUBLIC;
REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA messaging FROM PUBLIC;
GRANT USAGE ON SCHEMA messaging TO scdc_messaging;
GRANT SELECT,INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA messaging TO scdc_messaging;
GRANT USAGE,SELECT ON ALL SEQUENCES IN SCHEMA messaging TO scdc_messaging;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA messaging TO scdc_messaging;
REVOKE ALL ON messaging.schema_migrations FROM scdc_messaging;
DO $$ BEGIN
 IF to_regclass('messaging.legacy_schema_migrations') IS NOT NULL THEN
  REVOKE ALL ON messaging.legacy_schema_migrations FROM scdc_messaging;
 END IF;
END $$;
REVOKE DELETE ON messaging.access_fences,messaging.channel_provisions FROM scdc_messaging;
REVOKE UPDATE,DELETE ON messaging.fence_receipts FROM scdc_messaging;
