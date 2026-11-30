-- Owner-only, offline Community upgrade. No reads or foreign keys into another owner.
CREATE TABLE community.join_requests (
    id uuid PRIMARY KEY,
    server_id uuid NOT NULL REFERENCES community.servers(id) ON DELETE RESTRICT,
    user_id uuid NOT NULL,
    status text NOT NULL DEFAULT 'pending',
    reason text,
    membership_id uuid,
    created_at timestamptz NOT NULL,
    resolved_at timestamptz,
    version integer NOT NULL DEFAULT 1 CHECK(version>=1),
    CONSTRAINT ck_join_request_state CHECK (
        (status='pending' AND reason IS NULL AND membership_id IS NULL AND resolved_at IS NULL)
        OR (status='approved' AND reason IN('reviewer_approved','joined_elsewhere') AND membership_id IS NOT NULL AND resolved_at IS NOT NULL)
        OR (status='rejected' AND reason='reviewer_rejected' AND membership_id IS NULL AND resolved_at IS NOT NULL)
        OR (status='cancelled' AND reason IN('sender_cancelled','server_private') AND membership_id IS NULL AND resolved_at IS NOT NULL))
);
-- A result membership is a historical epoch: it must not FK to the mutable current epoch.
CREATE UNIQUE INDEX ux_join_request_pending ON community.join_requests(server_id,user_id) WHERE status='pending';
CREATE INDEX ix_join_request_sender ON community.join_requests(server_id,user_id,id DESC);
CREATE INDEX ix_join_request_review ON community.join_requests(server_id,status,id DESC);
CREATE FUNCTION community.protect_join_request() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.id,NEW.server_id,NEW.user_id,NEW.created_at) IS DISTINCT FROM (OLD.id,OLD.server_id,OLD.user_id,OLD.created_at)
       OR OLD.status<>'pending' OR NEW.status='pending' OR NEW.version<>OLD.version+1 THEN
        RAISE EXCEPTION 'Join request identity and terminal decisions are immutable' USING ERRCODE='23514';
    END IF;
    RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION community.protect_join_request() FROM PUBLIC;
CREATE TRIGGER tr_join_request_transition BEFORE UPDATE ON community.join_requests
    FOR EACH ROW EXECUTE FUNCTION community.protect_join_request();
DO $$ DECLARE runtime text; BEGIN
    FOREACH runtime IN ARRAY ARRAY['scdc_community','scdc_community_service'] LOOP
        IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname=runtime) THEN
            EXECUTE format('GRANT SELECT,INSERT,UPDATE ON community.join_requests TO %I',runtime);
        END IF;
    END LOOP;
END $$;
