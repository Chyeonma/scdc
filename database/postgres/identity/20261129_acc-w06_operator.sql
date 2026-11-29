-- Minimal immutable receipt; decision/reason are retained in the bounded security audit.
CREATE TABLE identity.operator_requests (
    operation_id uuid PRIMARY KEY REFERENCES identity.access_changes(operation_id) DEFERRABLE INITIALLY DEFERRED,
    user_id uuid NOT NULL REFERENCES identity.users(id),
    fingerprint char(64) NOT NULL CHECK(fingerprint ~ '^[0-9a-f]{64}$'),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE INDEX ix_operator_requests_user ON identity.operator_requests(user_id,created_at);
REVOKE ALL ON identity.operator_requests FROM PUBLIC,scdc_identity;
GRANT SELECT,INSERT ON identity.operator_requests TO scdc_identity;
