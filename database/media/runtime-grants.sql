\set ON_ERROR_STOP on
CREATE ROLE scdc_media_service LOGIN PASSWORD :'media_runtime_password';
REVOKE ALL ON DATABASE scdc_media FROM PUBLIC;
GRANT CONNECT ON DATABASE scdc_media TO scdc_media_service;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA media TO scdc_media_service;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA media TO scdc_media_service;
