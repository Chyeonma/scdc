-- Preserve legacy metadata; never silently reinterpret a custom-role invitation.
DO $$ BEGIN
    IF EXISTS(SELECT 1 FROM community.invites i JOIN community.roles r ON r.id=i.default_role_id
        WHERE NOT(r.is_default AND r.is_system)) THEN
        RAISE EXCEPTION 'Legacy invitations with custom roles require a reviewed data mapping before upgrade';
    END IF;
END $$;
UPDATE community.invites SET default_role_id=NULL WHERE default_role_id IS NOT NULL;
ALTER TABLE community.invites ADD COLUMN version integer NOT NULL DEFAULT 1 CHECK(version>=1);
ALTER TABLE community.invites ADD COLUMN protected_token text;
-- Exact decimal counters avoid an int32 exhaustion condition for unlimited links.
-- The API serializes this counter as decimal text; JavaScript never rounds it.
ALTER TABLE community.invites ALTER COLUMN use_count TYPE numeric USING use_count::numeric;
ALTER TABLE community.invites ADD CONSTRAINT ck_invites_finite_counter
    CHECK(use_count NOT IN('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric) AND trunc(use_count)=use_count);
ALTER TABLE community.operations DROP CONSTRAINT ck_community_operations_kind;
ALTER TABLE community.operations ADD CONSTRAINT ck_community_operations_kind CHECK (
    (kind='create_server' AND scope_id='00000000-0000-0000-0000-000000000000')
    OR (kind IN('create_role','create_channel','create_invite','create_member_invitation') AND scope_id<>'00000000-0000-0000-0000-000000000000'));
CREATE TABLE community.member_invitations (
    id uuid PRIMARY KEY,
    server_id uuid NOT NULL REFERENCES community.servers(id) ON DELETE RESTRICT,
    recipient_user_id uuid NOT NULL,
    created_by_user_id uuid NOT NULL,
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL CHECK(expires_at>created_at),
    status text NOT NULL DEFAULT 'pending',
    reason text,
    membership_id uuid,
    resolved_at timestamptz,
    version integer NOT NULL DEFAULT 1 CHECK(version>=1),
    CONSTRAINT ck_member_invitation_state CHECK (
        (status='pending' AND reason IS NULL AND membership_id IS NULL AND resolved_at IS NULL)
        OR (status='accepted' AND reason='recipient_accepted' AND membership_id IS NOT NULL AND resolved_at IS NOT NULL)
        OR (status='rejected' AND reason='recipient_rejected' AND membership_id IS NULL AND resolved_at IS NOT NULL)
        OR (status='cancelled' AND reason IN('manager_cancelled','joined_elsewhere') AND membership_id IS NULL AND resolved_at IS NOT NULL)
        OR (status='expired' AND reason='expired' AND membership_id IS NULL AND resolved_at IS NOT NULL))
);
CREATE UNIQUE INDEX ux_member_invitation_pending ON community.member_invitations(server_id,recipient_user_id) WHERE status='pending';
CREATE INDEX ix_member_invitation_inbox ON community.member_invitations(recipient_user_id,id DESC);
CREATE INDEX ix_member_invitation_server ON community.member_invitations(server_id,status,id DESC);
CREATE INDEX ix_member_invitation_expiry ON community.member_invitations(expires_at,server_id) WHERE status='pending';
CREATE INDEX ix_invite_secret_expiry ON community.invites(server_id,expires_at) WHERE protected_token IS NOT NULL;
CREATE FUNCTION community.protect_member_invitation() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.id,NEW.server_id,NEW.recipient_user_id,NEW.created_by_user_id,NEW.created_at,NEW.expires_at)
        IS DISTINCT FROM (OLD.id,OLD.server_id,OLD.recipient_user_id,OLD.created_by_user_id,OLD.created_at,OLD.expires_at)
        OR OLD.status<>'pending' OR NEW.status='pending' OR NEW.version<>OLD.version+1 THEN
        RAISE EXCEPTION 'Invitation identity, expiry and terminal decisions are immutable' USING ERRCODE='23514';
    END IF;
    RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION community.protect_member_invitation() FROM PUBLIC;
CREATE TRIGGER tr_member_invitation_transition BEFORE UPDATE ON community.member_invitations
    FOR EACH ROW EXECUTE FUNCTION community.protect_member_invitation();
CREATE FUNCTION community.protect_invite_secret() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.id,NEW.server_id,NEW.code_hash,NEW.created_by_user_id,NEW.created_at,NEW.expires_at,NEW.max_uses,NEW.default_role_id)
        IS DISTINCT FROM (OLD.id,OLD.server_id,OLD.code_hash,OLD.created_by_user_id,OLD.created_at,OLD.expires_at,OLD.max_uses,OLD.default_role_id)
        OR NEW.use_count<OLD.use_count
        OR (OLD.revoked_at IS NOT NULL AND NEW.revoked_at IS DISTINCT FROM OLD.revoked_at)
        OR (OLD.protected_token IS NULL AND NEW.protected_token IS NOT NULL)
        OR (NEW.protected_token IS NOT NULL AND NEW.protected_token IS DISTINCT FROM OLD.protected_token)
        OR NEW.version<>OLD.version+(CASE WHEN OLD.revoked_at IS NULL AND NEW.revoked_at IS NOT NULL THEN 1 ELSE 0 END) THEN
        RAISE EXCEPTION 'Issued invitation identity and secret cannot be replaced' USING ERRCODE='23514';
    END IF;
    RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION community.protect_invite_secret() FROM PUBLIC;
CREATE TRIGGER tr_invite_secret_update BEFORE UPDATE ON community.invites
    FOR EACH ROW EXECUTE FUNCTION community.protect_invite_secret();
DO $$ DECLARE runtime text; BEGIN
    FOREACH runtime IN ARRAY ARRAY['scdc_community','scdc_community_service'] LOOP
        IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname=runtime) THEN
            EXECUTE format('GRANT SELECT,INSERT,UPDATE ON community.member_invitations TO %I',runtime);
            EXECUTE format('REVOKE DELETE ON community.join_requests,community.member_invitations,community.invites FROM %I',runtime);
            EXECUTE format('GRANT EXECUTE ON FUNCTION community.protect_member_invitation(),community.protect_invite_secret() TO %I',runtime);
        END IF;
    END LOOP;
END $$;
