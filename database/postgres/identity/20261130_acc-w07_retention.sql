-- Owner-only upgrade. Runtime can invoke this bounded operation, never DELETE audit/ledger.
ALTER TABLE identity.auth_sessions ADD COLUMN details_purged_at timestamptz;
ALTER TABLE identity.outbox_events ADD COLUMN payload_purged_at timestamptz;
ALTER TABLE identity.access_changes ADD COLUMN payload_purged_at timestamptz;
ALTER TABLE identity.access_changes ADD COLUMN terminal_at timestamptz;
-- Old committed timestamps are authoritative; legacy aborted rows without a timestamp
-- retain their payload for an additional seven days rather than guessing an earlier end.
UPDATE identity.access_changes SET terminal_at=CASE WHEN phase=1 THEN coalesce(committed_at,clock_timestamp()) ELSE clock_timestamp() END,version=version+1 WHERE phase IN(1,2);
CREATE OR REPLACE FUNCTION identity.protect_access_change() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE purging boolean;
BEGIN
    purging:=has_table_privilege(current_user,'identity.access_changes','TRIGGER')
        AND OLD.phase IN(1,2) AND OLD.terminal_at<=clock_timestamp()-interval '168 hours'
        AND OLD.payload_purged_at IS NULL AND NEW.payload='{}'::jsonb AND NEW.payload_purged_at IS NOT NULL
        AND NEW.phase=OLD.phase AND NEW.terminal_at IS NOT DISTINCT FROM OLD.terminal_at;
    IF (NEW.operation_id,NEW.user_id,NEW.routing_generation,NEW.owners,NEW.command_fingerprint,NEW.created_at)
        IS DISTINCT FROM (OLD.operation_id,OLD.user_id,OLD.routing_generation,OLD.owners,OLD.command_fingerprint,OLD.created_at)
        OR (NOT purging AND (NEW.payload IS DISTINCT FROM OLD.payload OR NEW.payload_purged_at IS DISTINCT FROM OLD.payload_purged_at))
        OR (OLD.phase<>0 AND (NEW.phase<>OLD.phase OR NEW.terminal_at IS DISTINCT FROM OLD.terminal_at))
        OR (NEW.phase=0 AND NEW.terminal_at IS NOT NULL) OR NEW.version<=OLD.version THEN
        RAISE EXCEPTION 'Accepted Identity change is immutable and version must advance' USING ERRCODE='23514';
    END IF;
    RETURN NEW;
END $$;
CREATE FUNCTION identity.capture_change_terminal() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,identity AS $$
BEGIN
    IF NEW.phase IN(1,2) AND NEW.terminal_at IS NULL THEN NEW.terminal_at:=coalesce(NEW.committed_at,clock_timestamp()); END IF;
    RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION identity.capture_change_terminal() FROM PUBLIC;
CREATE TRIGGER access_changes_terminal BEFORE INSERT OR UPDATE OF phase ON identity.access_changes FOR EACH ROW EXECUTE FUNCTION identity.capture_change_terminal();
CREATE INDEX ix_retention_sessions ON identity.auth_sessions(user_id,LEAST(expires_at,revoked_at),id);
CREATE INDEX ix_retention_refresh_session ON identity.refresh_tokens(session_id,id);
CREATE INDEX ix_retention_tokens ON identity.account_tokens(user_id,LEAST(expires_at,consumed_at),id);
CREATE INDEX ix_retention_delivery_terminal ON identity.email_deliveries(user_id,terminal_at,id) WHERE status IN(3,4,5);
CREATE INDEX ix_retention_audit ON identity.security_events(occurred_at,id);
CREATE INDEX ix_retention_outbox ON identity.outbox_events(published_at,id) WHERE payload_purged_at IS NULL;
CREATE INDEX ix_retention_changes ON identity.access_changes(terminal_at,operation_id) WHERE phase IN(1,2) AND payload_purged_at IS NULL;

-- Supported audit read path masks personal fields at their deadline even if a worker is late.
CREATE VIEW identity.current_security_events WITH(security_barrier=true,security_invoker=true) AS
SELECT id,user_id,event_type,occurred_at,metadata,
    CASE WHEN occurred_at>clock_timestamp()-interval '168 hours' THEN ip_address END AS ip_address,
    CASE WHEN occurred_at>clock_timestamp()-interval '168 hours' THEN user_agent END AS user_agent
FROM identity.security_events WHERE occurred_at>clock_timestamp()-interval '2160 hours';
REVOKE ALL ON identity.current_security_events FROM PUBLIC;
GRANT SELECT ON identity.current_security_events TO scdc_identity;

CREATE FUNCTION identity.purge_technical_data(p_as_of timestamptz DEFAULT clock_timestamp(),p_batch integer DEFAULT 25)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,identity AS $$
DECLARE
    moment timestamptz; cutoff timestamptz; actor uuid; session_ids uuid[]; token_ids uuid[];
    affected integer; sessions_count integer:=0; refresh_count integer:=0; tokens_count integer:=0;
    deliveries_count integer:=0; audit_count integer:=0; personal_count integer:=0; outbox_count integer:=0; journal_count integer:=0;
BEGIN
    IF p_as_of IS NULL OR p_as_of>clock_timestamp() OR p_batch IS NULL OR p_batch NOT BETWEEN 1 AND 100 THEN
        RAISE EXCEPTION 'Invalid retention cutoff or batch size' USING ERRCODE='22023';
    END IF;
    moment:=p_as_of; cutoff:=moment-interval '168 hours';
    IF NOT pg_try_advisory_xact_lock(1935893324,7) THEN RETURN jsonb_build_object('acquired',false); END IF;
    -- Same user-first lock order as login, refresh and account commands. Never wait on active users.
    FOR actor IN SELECT u.id FROM identity.users u
        WHERE NOT EXISTS(SELECT 1 FROM identity.access_changes c WHERE c.user_id=u.id AND c.phase=0)
        AND (EXISTS(SELECT 1 FROM identity.auth_sessions s WHERE s.user_id=u.id AND LEAST(s.expires_at,s.revoked_at)<=cutoff
                AND (s.details_purged_at IS NULL OR EXISTS(SELECT 1 FROM identity.refresh_tokens r WHERE r.session_id=s.id)))
            OR EXISTS(SELECT 1 FROM identity.email_deliveries d WHERE d.user_id=u.id AND d.status IN(3,4,5) AND d.terminal_at<=cutoff)
            OR EXISTS(SELECT 1 FROM identity.account_tokens t WHERE t.user_id=u.id AND LEAST(t.expires_at,t.consumed_at)<=cutoff
                AND NOT EXISTS(SELECT 1 FROM identity.email_deliveries d WHERE d.account_token_id=t.id)))
        ORDER BY u.id LIMIT p_batch FOR NO KEY UPDATE OF u SKIP LOCKED
    LOOP
        SELECT array_agg(id) INTO session_ids FROM(SELECT s.id FROM identity.auth_sessions s
            WHERE s.user_id=actor AND LEAST(s.expires_at,s.revoked_at)<=cutoff
            AND (s.details_purged_at IS NULL OR EXISTS(SELECT 1 FROM identity.refresh_tokens r WHERE r.session_id=s.id))
            ORDER BY LEAST(s.expires_at,s.revoked_at),s.id LIMIT p_batch) chosen;
        UPDATE identity.auth_sessions SET device_name=NULL,user_agent=NULL,created_by_ip=NULL,last_seen_ip=NULL,details_purged_at=moment
            WHERE id=ANY(session_ids) AND details_purged_at IS NULL;
        GET DIAGNOSTICS affected=ROW_COUNT; sessions_count:=sessions_count+affected;
        SELECT array_agg(id) INTO token_ids FROM(SELECT r.id FROM identity.refresh_tokens r
            WHERE r.session_id=ANY(session_ids) ORDER BY r.id LIMIT p_batch) chosen;
        -- Composite FK enforces the same session on every edge. Cut only edges of ended chains,
        -- including incoming edges, then delete a bounded subset without a self-FK cascade.
        UPDATE identity.refresh_tokens SET parent_token_id=NULL,replaced_by_token_id=NULL
            WHERE id=ANY(token_ids) OR parent_token_id=ANY(token_ids) OR replaced_by_token_id=ANY(token_ids);
        DELETE FROM identity.refresh_tokens WHERE id=ANY(token_ids);
        GET DIAGNOSTICS affected=ROW_COUNT; refresh_count:=refresh_count+affected;
        DELETE FROM identity.email_deliveries WHERE id IN(SELECT id FROM identity.email_deliveries
            WHERE user_id=actor AND status IN(3,4,5) AND terminal_at<=cutoff
            AND protected_envelope IS NULL AND lease_owner IS NULL ORDER BY terminal_at,id LIMIT p_batch);
        GET DIAGNOSTICS affected=ROW_COUNT; deliveries_count:=deliveries_count+affected;
        DELETE FROM identity.account_tokens WHERE id IN(SELECT t.id FROM identity.account_tokens t
            WHERE t.user_id=actor AND LEAST(t.expires_at,t.consumed_at)<=cutoff
            AND NOT EXISTS(SELECT 1 FROM identity.email_deliveries d WHERE d.account_token_id=t.id)
            ORDER BY LEAST(t.expires_at,t.consumed_at),t.id LIMIT p_batch);
        -- FK SET NULL clears only active_token_id. last_issued_at/cooldown policy is never removed.
        GET DIAGNOSTICS affected=ROW_COUNT; tokens_count:=tokens_count+affected;
    END LOOP;
    DELETE FROM identity.security_events WHERE id IN(SELECT id FROM identity.security_events
        WHERE occurred_at<=moment-interval '2160 hours' ORDER BY occurred_at,id LIMIT p_batch);
    GET DIAGNOSTICS audit_count=ROW_COUNT;
    UPDATE identity.security_events SET ip_address=NULL,user_agent=NULL WHERE id IN(SELECT id FROM identity.security_events
        WHERE occurred_at<=cutoff AND(ip_address IS NOT NULL OR user_agent IS NOT NULL) ORDER BY occurred_at,id LIMIT p_batch);
    GET DIAGNOSTICS personal_count=ROW_COUNT;
    UPDATE identity.outbox_events SET payload='{}',last_error=NULL,lease_token=NULL,lease_expires_at=NULL,payload_purged_at=moment
        WHERE id IN(SELECT o.id FROM identity.outbox_events o WHERE o.published_at<=cutoff AND o.payload_purged_at IS NULL
            AND(o.lease_expires_at IS NULL OR o.lease_expires_at<=moment)
            AND NOT EXISTS(SELECT 1 FROM identity.email_deliveries d WHERE d.outbox_event_id=o.id AND d.status IN(0,1,2))
            ORDER BY o.published_at,o.id LIMIT p_batch);
    GET DIAGNOSTICS outbox_count=ROW_COUNT;
    UPDATE identity.access_changes SET payload='{}',payload_purged_at=moment,version=version+1 WHERE operation_id IN(SELECT operation_id FROM identity.access_changes
        WHERE phase IN(1,2) AND terminal_at<=cutoff AND payload_purged_at IS NULL AND(lease_until IS NULL OR lease_until<=moment)
        ORDER BY terminal_at,operation_id LIMIT p_batch);
    GET DIAGNOSTICS journal_count=ROW_COUNT;
    RETURN jsonb_build_object('acquired',true,'sessions',sessions_count,'refresh',refresh_count,'tokens',tokens_count,
        'deliveries',deliveries_count,'audit',audit_count,'personal',personal_count,'outbox',outbox_count,'journal',journal_count);
END $$;
REVOKE ALL ON FUNCTION identity.purge_technical_data(timestamptz,integer) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION identity.purge_technical_data(timestamptz,integer) TO scdc_identity;
