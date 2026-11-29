-- Reviewed Messaging-only baseline from main schema, PostgreSQL 18.
--
-- PostgreSQL database dump
--


-- Dumped from database version 18.6
-- Dumped by pg_dump version 18.6

SET statement_timeout = 0;
SET lock_timeout = 0;
SET idle_in_transaction_session_timeout = 0;
SET transaction_timeout = 0;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SELECT pg_catalog.set_config('search_path', '', false);
SET check_function_bodies = false;
SET xmloption = content;
SET client_min_messages = warning;
SET row_security = off;

--
-- Name: messaging; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA messaging;


--
-- Name: assert_direct_conversation_membership(uuid); Type: FUNCTION; Schema: messaging; Owner: -
--

CREATE FUNCTION messaging.assert_direct_conversation_membership(target uuid) RETURNS void
    LANGUAGE plpgsql
    AS $$
DECLARE
    low_user uuid;
    high_user uuid;
    member_count integer;
    correct_count integer;
BEGIN
    -- Serialize final invariant checks for the same space without conflicting with FK KEY SHARE locks.
    PERFORM id FROM messaging.spaces WHERE id=target AND space_type=1 FOR NO KEY UPDATE;
    IF NOT FOUND THEN RETURN; END IF;
    SELECT user_low_id,user_high_id INTO low_user,high_user
    FROM messaging.direct_conversations WHERE space_id=target;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE='23514', CONSTRAINT='ck_dm_exact_pair_members',
            MESSAGE='A direct space requires its pair and exactly two active participants.';
    END IF;
    SELECT count(*),count(*) FILTER (WHERE user_id IN (low_user,high_user)
        AND membership_status=1 AND left_at IS NULL)
    INTO member_count,correct_count FROM messaging.space_members WHERE space_id=target;
    IF member_count<>2 OR correct_count<>2 THEN
        RAISE EXCEPTION USING ERRCODE='23514', CONSTRAINT='ck_dm_exact_pair_members',
            MESSAGE='A direct space requires its pair and exactly two active participants.';
    END IF;
END;
$$;


--
-- Name: check_direct_conversation_membership(); Type: FUNCTION; Schema: messaging; Owner: -
--

CREATE FUNCTION messaging.check_direct_conversation_membership() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE old_space uuid; new_space uuid;
BEGIN
    IF TG_TABLE_NAME='spaces' THEN
        IF TG_OP<>'INSERT' THEN old_space:=OLD.id; END IF;
        IF TG_OP<>'DELETE' THEN new_space:=NEW.id; END IF;
    ELSE
        IF TG_OP<>'INSERT' THEN old_space:=OLD.space_id; END IF;
        IF TG_OP<>'DELETE' THEN new_space:=NEW.space_id; END IF;
    END IF;
    IF old_space IS NOT NULL THEN PERFORM messaging.assert_direct_conversation_membership(old_space); END IF;
    IF new_space IS NOT NULL AND new_space IS DISTINCT FROM old_space THEN
        PERFORM messaging.assert_direct_conversation_membership(new_space);
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: protect_access_fence(); Type: FUNCTION; Schema: messaging; Owner: -
--

CREATE FUNCTION messaging.protect_access_fence() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
            BEGIN
                IF NEW.min_epoch<OLD.min_epoch OR
                    (NEW.authority,NEW.scope_kind,NEW.user_id,NEW.session_id,NEW.server_id,NEW.channel_id,NEW.membership_id,NEW.permission_code)
                    IS DISTINCT FROM
                    (OLD.authority,OLD.scope_kind,OLD.user_id,OLD.session_id,OLD.server_id,OLD.channel_id,OLD.membership_id,OLD.permission_code) THEN
                    RAISE EXCEPTION 'Fence key is immutable and epoch cannot decrease' USING ERRCODE='23514';
                END IF;
                NEW.updated_at:=clock_timestamp();
                RETURN NEW;
            END $$;


--
-- Name: protect_channel_provision(); Type: FUNCTION; Schema: messaging; Owner: -
--

CREATE FUNCTION messaging.protect_channel_provision() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF (NEW.operation_id,NEW.channel_id,NEW.server_id,NEW.actor_user_id,NEW.created_at,NEW.fingerprint,NEW.channel_epoch,NEW.routing_generation)
        IS DISTINCT FROM(OLD.operation_id,OLD.channel_id,OLD.server_id,OLD.actor_user_id,OLD.created_at,OLD.fingerprint,OLD.channel_epoch,OLD.routing_generation)
        OR(OLD.phase<>0 AND(NEW.phase,NEW.decision_version) IS DISTINCT FROM(OLD.phase,OLD.decision_version)) THEN
        RAISE EXCEPTION 'Owner channel identity/decision is immutable' USING ERRCODE='23514';
    END IF;
    RETURN NEW;
END $$;


--
-- Name: require_ready_channel_space(); Type: FUNCTION; Schema: messaging; Owner: -
--

CREATE FUNCTION messaging.require_ready_channel_space() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF EXISTS(SELECT 1 FROM messaging.spaces WHERE id=NEW.space_id AND space_type=3 AND provision_state<>1) THEN
        RAISE EXCEPTION 'Channel space is not ready' USING ERRCODE='23514';
    END IF;
    RETURN NEW;
END $$;


--
-- Name: touch_updated_at(); Type: FUNCTION; Schema: messaging; Owner: -
--

CREATE FUNCTION messaging.touch_updated_at() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    NEW.updated_at := clock_timestamp();
    RETURN NEW;
END;
$$;


--
-- Name: touch_updated_at_and_version(); Type: FUNCTION; Schema: messaging; Owner: -
--

CREATE FUNCTION messaging.touch_updated_at_and_version() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    NEW.updated_at := clock_timestamp();
    NEW.version := OLD.version + 1;
    RETURN NEW;
END;
$$;


SET default_tablespace = '';

SET default_table_access_method = heap;

--
-- Name: access_fences; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.access_fences (
    authority smallint NOT NULL,
    scope_kind smallint NOT NULL,
    user_id uuid DEFAULT '00000000-0000-0000-0000-000000000000'::uuid NOT NULL,
    session_id uuid DEFAULT '00000000-0000-0000-0000-000000000000'::uuid NOT NULL,
    server_id uuid DEFAULT '00000000-0000-0000-0000-000000000000'::uuid NOT NULL,
    channel_id uuid DEFAULT '00000000-0000-0000-0000-000000000000'::uuid NOT NULL,
    membership_id uuid DEFAULT '00000000-0000-0000-0000-000000000000'::uuid NOT NULL,
    permission_code character varying(100) DEFAULT ''::character varying NOT NULL,
    min_epoch bigint NOT NULL,
    updated_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    CONSTRAINT access_fences_min_epoch_check CHECK ((min_epoch > 0)),
    CONSTRAINT ck_fence_scope CHECK ((((authority = 1) AND (scope_kind = 1) AND (user_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (session_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (server_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (channel_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (membership_id = '00000000-0000-0000-0000-000000000000'::uuid) AND ((permission_code)::text = ''::text)) OR ((authority = 1) AND (scope_kind = 2) AND (user_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (session_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (server_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (channel_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (membership_id = '00000000-0000-0000-0000-000000000000'::uuid) AND ((permission_code)::text = ''::text)) OR ((authority = 2) AND (scope_kind = 3) AND (user_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (session_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (server_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (channel_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (membership_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND ((permission_code)::text = ''::text)) OR ((authority = 2) AND (scope_kind = 4) AND (user_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (session_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (server_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (channel_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (membership_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND ((permission_code)::text = ''::text)) OR ((authority = 2) AND (scope_kind = 5) AND (user_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (session_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (server_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (channel_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (membership_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND ((permission_code)::text ~ '^[a-z][a-z0-9_]*$'::text)) OR ((authority = 2) AND (scope_kind = 6) AND (user_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (session_id = '00000000-0000-0000-0000-000000000000'::uuid) AND (server_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (channel_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (membership_id = '00000000-0000-0000-0000-000000000000'::uuid) AND ((permission_code)::text = ''::text))))
);


--
-- Name: attachments; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.attachments (
    id uuid DEFAULT uuidv7() NOT NULL,
    message_id uuid NOT NULL,
    storage_provider character varying(20) NOT NULL,
    bucket_name character varying(100) NOT NULL,
    object_key character varying(500) NOT NULL,
    original_name character varying(255) NOT NULL,
    mime_type character varying(100) NOT NULL,
    size_bytes bigint NOT NULL,
    checksum_sha256 character(64) NOT NULL,
    width integer,
    height integer,
    duration_ms bigint,
    scan_status smallint DEFAULT 0 NOT NULL,
    created_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    deleted_at timestamp with time zone,
    CONSTRAINT ck_message_attachments_dimensions CHECK ((((width IS NULL) OR (width > 0)) AND ((height IS NULL) OR (height > 0)))),
    CONSTRAINT ck_message_attachments_duration CHECK (((duration_ms IS NULL) OR (duration_ms >= 0))),
    CONSTRAINT ck_message_attachments_name CHECK (((char_length(btrim((original_name)::text)) >= 1) AND (char_length(btrim((original_name)::text)) <= 255))),
    CONSTRAINT ck_message_attachments_scan CHECK ((scan_status = ANY (ARRAY[0, 1, 2, 3]))),
    CONSTRAINT ck_message_attachments_size CHECK ((size_bytes > 0))
);


--
-- Name: channel_provisions; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.channel_provisions (
    operation_id uuid NOT NULL,
    channel_id uuid NOT NULL,
    server_id uuid,
    actor_user_id uuid,
    created_at timestamp with time zone,
    fingerprint bytea NOT NULL,
    channel_epoch bigint NOT NULL,
    routing_generation bigint NOT NULL,
    phase smallint NOT NULL,
    decision_version bigint NOT NULL,
    CONSTRAINT channel_provisions_channel_epoch_check CHECK ((channel_epoch = 1)),
    CONSTRAINT channel_provisions_check CHECK ((((phase = 0) AND (decision_version = 0)) OR ((phase = ANY (ARRAY[1, 2])) AND (decision_version = 1)))),
    CONSTRAINT channel_provisions_check1 CHECK (((phase = 2) OR ((server_id IS NOT NULL) AND (actor_user_id IS NOT NULL) AND (created_at IS NOT NULL)))),
    CONSTRAINT channel_provisions_fingerprint_check CHECK ((octet_length(fingerprint) = 32)),
    CONSTRAINT channel_provisions_phase_check CHECK ((phase = ANY (ARRAY[0, 1, 2]))),
    CONSTRAINT channel_provisions_routing_generation_check CHECK ((routing_generation = 1))
);


--
-- Name: direct_conversations; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.direct_conversations (
    space_id uuid NOT NULL,
    space_type smallint GENERATED ALWAYS AS ((1)::smallint) STORED,
    user_low_id uuid NOT NULL,
    user_high_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    CONSTRAINT ck_direct_conversations_pair CHECK ((user_low_id < user_high_id))
);


--
-- Name: fence_receipts; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.fence_receipts (
    authority smallint NOT NULL,
    operation_id uuid NOT NULL,
    batch_id uuid NOT NULL,
    command_fingerprint character(64) NOT NULL,
    routing_generation bigint NOT NULL,
    installed_scopes jsonb NOT NULL,
    installed_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    CONSTRAINT ck_receipt_scopes CHECK (((jsonb_typeof(installed_scopes) = 'array'::text) AND ((authority = 2) OR (jsonb_array_length(installed_scopes) > 0)))),
    CONSTRAINT fence_receipts_authority_check CHECK ((authority = ANY (ARRAY[1, 2]))),
    CONSTRAINT fence_receipts_batch_id_check CHECK ((batch_id <> '00000000-0000-0000-0000-000000000000'::uuid)),
    CONSTRAINT fence_receipts_command_fingerprint_check CHECK ((command_fingerprint ~ '^[0-9a-f]{64}$'::text)),
    CONSTRAINT fence_receipts_operation_id_check CHECK ((operation_id <> '00000000-0000-0000-0000-000000000000'::uuid)),
    CONSTRAINT fence_receipts_routing_generation_check CHECK ((routing_generation > 0))
);


--
-- Name: group_conversations; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.group_conversations (
    space_id uuid NOT NULL,
    space_type smallint GENERATED ALWAYS AS ((2)::smallint) STORED,
    name character varying(100) NOT NULL,
    avatar_object_key character varying(500),
    owner_user_id uuid NOT NULL,
    max_members integer,
    created_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    updated_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    CONSTRAINT ck_group_conversations_max_members CHECK (((max_members IS NULL) OR (max_members >= 3))),
    CONSTRAINT ck_group_conversations_name CHECK (((char_length(btrim((name)::text)) >= 1) AND (char_length(btrim((name)::text)) <= 100)))
);


--
-- Name: inbox_events; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.inbox_events (
    consumer_name character varying(100) NOT NULL,
    event_id uuid NOT NULL,
    received_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    processed_at timestamp with time zone,
    payload_hash character(64),
    last_error text
);


--
-- Name: mentions; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.mentions (
    message_id uuid NOT NULL,
    mentioned_user_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL
);


--
-- Name: message_edits; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.message_edits (
    id uuid DEFAULT uuidv7() NOT NULL,
    message_id uuid NOT NULL,
    version integer NOT NULL,
    previous_content text,
    edited_by_user_id uuid NOT NULL,
    edited_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    CONSTRAINT ck_message_edits_content CHECK (((previous_content IS NULL) OR (char_length(previous_content) <= 10000))),
    CONSTRAINT ck_message_edits_version CHECK ((version >= 1))
);


--
-- Name: messages; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.messages (
    id uuid DEFAULT uuidv7() NOT NULL,
    sequence_no bigint NOT NULL,
    space_id uuid NOT NULL,
    author_user_id uuid,
    client_message_id uuid,
    message_type smallint DEFAULT 1 NOT NULL,
    content text,
    reply_to_message_id uuid,
    thread_root_id uuid,
    metadata jsonb DEFAULT '{}'::jsonb NOT NULL,
    search_vector tsvector GENERATED ALWAYS AS (to_tsvector('simple'::regconfig, COALESCE(content, ''::text))) STORED,
    version integer DEFAULT 1 NOT NULL,
    created_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    edited_at timestamp with time zone,
    deleted_at timestamp with time zone,
    deleted_by_user_id uuid,
    conversation_sequence bigint NOT NULL,
    CONSTRAINT ck_messages_author CHECK (((message_type = 2) OR (author_user_id IS NOT NULL))),
    CONSTRAINT ck_messages_client_id CHECK (((message_type = 2) OR (client_message_id IS NOT NULL))),
    CONSTRAINT ck_messages_content_length CHECK (((content IS NULL) OR (char_length(content) <= 10000))),
    CONSTRAINT ck_messages_conversation_sequence CHECK ((conversation_sequence > 0)),
    CONSTRAINT ck_messages_deleted CHECK (((deleted_at IS NULL) OR (deleted_at >= created_at))),
    CONSTRAINT ck_messages_edited CHECK (((edited_at IS NULL) OR (edited_at >= created_at))),
    CONSTRAINT ck_messages_metadata CHECK ((jsonb_typeof(metadata) = 'object'::text)),
    CONSTRAINT ck_messages_text CHECK (((message_type <> 1) OR ((deleted_at IS NULL) AND (content IS NOT NULL) AND (char_length(content) > 0)) OR ((deleted_at IS NOT NULL) AND (content IS NULL)))),
    CONSTRAINT ck_messages_type CHECK ((message_type = ANY (ARRAY[1, 2, 3, 4]))),
    CONSTRAINT ck_messages_version CHECK ((version >= 1))
);


--
-- Name: messages_sequence_no_seq; Type: SEQUENCE; Schema: messaging; Owner: -
--

ALTER TABLE messaging.messages ALTER COLUMN sequence_no ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME messaging.messages_sequence_no_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: outbox_events; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.outbox_events (
    id uuid DEFAULT uuidv7() NOT NULL,
    event_type character varying(100) NOT NULL,
    aggregate_type character varying(50) NOT NULL,
    aggregate_id uuid NOT NULL,
    aggregate_version integer,
    space_id uuid,
    payload jsonb NOT NULL,
    occurred_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    available_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    published_at timestamp with time zone,
    attempt_count integer DEFAULT 0 NOT NULL,
    last_error text,
    lease_token uuid,
    lease_expires_at timestamp with time zone,
    CONSTRAINT ck_outbox_events_attempts CHECK ((attempt_count >= 0)),
    CONSTRAINT ck_outbox_events_available CHECK ((available_at >= occurred_at)),
    CONSTRAINT ck_outbox_events_lease CHECK (((lease_token IS NULL) = (lease_expires_at IS NULL))),
    CONSTRAINT ck_outbox_events_payload CHECK ((jsonb_typeof(payload) = 'object'::text))
);


--
-- Name: pinned_messages; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.pinned_messages (
    space_id uuid NOT NULL,
    message_id uuid NOT NULL,
    pinned_by_user_id uuid NOT NULL,
    pinned_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL
);


--
-- Name: reactions; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.reactions (
    message_id uuid NOT NULL,
    user_id uuid NOT NULL,
    reaction_key character varying(100) NOT NULL,
    created_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    CONSTRAINT ck_message_reactions_key CHECK (((char_length((reaction_key)::text) >= 1) AND (char_length((reaction_key)::text) <= 100)))
);


--
-- Name: receipts; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.receipts (
    message_id uuid NOT NULL,
    user_id uuid NOT NULL,
    delivered_at timestamp with time zone,
    read_at timestamp with time zone,
    CONSTRAINT ck_message_receipts_read CHECK (((read_at IS NULL) OR (delivered_at IS NULL) OR (read_at >= delivered_at)))
);


--
-- Name: schema_migrations; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.schema_migrations (
    module character varying(50) NOT NULL,
    version integer NOT NULL,
    checksum character(64) NOT NULL,
    applied_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL
);


--
-- Name: send_operations; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.send_operations (
    space_id uuid NOT NULL,
    author_user_id uuid NOT NULL,
    client_message_id uuid NOT NULL,
    message_id uuid NOT NULL,
    fingerprint_version integer,
    key_id character varying(64),
    fingerprint bytea,
    created_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    CONSTRAINT ck_send_operations_fingerprint CHECK ((((fingerprint_version IS NULL) AND (key_id IS NULL) AND (fingerprint IS NULL)) OR ((fingerprint_version IS NOT NULL) AND (fingerprint_version = 1) AND (key_id IS NOT NULL) AND (fingerprint IS NOT NULL) AND (octet_length(fingerprint) = 32))))
);


--
-- Name: space_members; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.space_members (
    space_id uuid NOT NULL,
    user_id uuid NOT NULL,
    member_role smallint DEFAULT 1 NOT NULL,
    membership_status smallint DEFAULT 1 NOT NULL,
    joined_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    left_at timestamp with time zone,
    removed_by_user_id uuid,
    CONSTRAINT ck_chat_space_members_left CHECK ((((membership_status = 1) AND (left_at IS NULL)) OR ((membership_status = ANY (ARRAY[2, 3])) AND (left_at IS NOT NULL)))),
    CONSTRAINT ck_chat_space_members_role CHECK ((member_role = ANY (ARRAY[1, 2, 3]))),
    CONSTRAINT ck_chat_space_members_status CHECK ((membership_status = ANY (ARRAY[1, 2, 3])))
);


--
-- Name: space_user_states; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.space_user_states (
    space_id uuid NOT NULL,
    user_id uuid NOT NULL,
    last_read_sequence bigint,
    last_read_at timestamp with time zone,
    notification_level smallint DEFAULT 2 NOT NULL,
    muted_until timestamp with time zone,
    is_hidden boolean DEFAULT false NOT NULL,
    is_pinned boolean DEFAULT false NOT NULL,
    updated_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    CONSTRAINT ck_chat_space_user_states_notification CHECK ((notification_level = ANY (ARRAY[0, 1, 2]))),
    CONSTRAINT ck_chat_space_user_states_read CHECK (((last_read_sequence IS NULL) OR (last_read_sequence > 0)))
);


--
-- Name: spaces; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.spaces (
    id uuid DEFAULT uuidv7() NOT NULL,
    space_type smallint NOT NULL,
    status smallint DEFAULT 1 NOT NULL,
    created_by_user_id uuid,
    last_message_id uuid,
    last_message_sequence bigint DEFAULT 0 NOT NULL,
    last_activity_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    updated_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    archived_at timestamp with time zone,
    deleted_at timestamp with time zone,
    version integer DEFAULT 1 NOT NULL,
    provision_operation_id uuid,
    provision_state smallint DEFAULT 1 NOT NULL,
    CONSTRAINT ck_chat_spaces_archived CHECK (((archived_at IS NULL) OR (status = ANY (ARRAY[2, 3])))),
    CONSTRAINT ck_chat_spaces_deleted CHECK (((deleted_at IS NULL) OR (status = 3))),
    CONSTRAINT ck_chat_spaces_status CHECK ((status = ANY (ARRAY[1, 2, 3]))),
    CONSTRAINT ck_chat_spaces_type CHECK ((space_type = ANY (ARRAY[1, 2, 3]))),
    CONSTRAINT ck_chat_spaces_version CHECK ((version >= 1)),
    CONSTRAINT spaces_check CHECK (((provision_state = 1) OR ((space_type = 3) AND (provision_operation_id IS NOT NULL)))),
    CONSTRAINT spaces_provision_state_check CHECK ((provision_state = ANY (ARRAY[0, 1])))
);


--
-- Name: user_blocks; Type: TABLE; Schema: messaging; Owner: -
--

CREATE TABLE messaging.user_blocks (
    blocker_user_id uuid NOT NULL,
    blocked_user_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT clock_timestamp() NOT NULL,
    CONSTRAINT ck_user_blocks_self CHECK ((blocker_user_id <> blocked_user_id))
);


--
-- Name: access_fences access_fences_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.access_fences
    ADD CONSTRAINT access_fences_pkey PRIMARY KEY (authority, scope_kind, user_id, session_id, server_id, channel_id, membership_id, permission_code);


--
-- Name: attachments attachments_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.attachments
    ADD CONSTRAINT attachments_pkey PRIMARY KEY (id);


--
-- Name: channel_provisions channel_provisions_channel_id_key; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.channel_provisions
    ADD CONSTRAINT channel_provisions_channel_id_key UNIQUE (channel_id);


--
-- Name: channel_provisions channel_provisions_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.channel_provisions
    ADD CONSTRAINT channel_provisions_pkey PRIMARY KEY (operation_id);


--
-- Name: direct_conversations direct_conversations_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.direct_conversations
    ADD CONSTRAINT direct_conversations_pkey PRIMARY KEY (space_id);


--
-- Name: fence_receipts fence_receipts_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.fence_receipts
    ADD CONSTRAINT fence_receipts_pkey PRIMARY KEY (authority, operation_id, batch_id);


--
-- Name: group_conversations group_conversations_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.group_conversations
    ADD CONSTRAINT group_conversations_pkey PRIMARY KEY (space_id);


--
-- Name: inbox_events inbox_events_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.inbox_events
    ADD CONSTRAINT inbox_events_pkey PRIMARY KEY (consumer_name, event_id);


--
-- Name: mentions mentions_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.mentions
    ADD CONSTRAINT mentions_pkey PRIMARY KEY (message_id, mentioned_user_id);


--
-- Name: message_edits message_edits_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.message_edits
    ADD CONSTRAINT message_edits_pkey PRIMARY KEY (id);


--
-- Name: messages messages_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.messages
    ADD CONSTRAINT messages_pkey PRIMARY KEY (id);


--
-- Name: outbox_events outbox_events_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.outbox_events
    ADD CONSTRAINT outbox_events_pkey PRIMARY KEY (id);


--
-- Name: pinned_messages pinned_messages_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.pinned_messages
    ADD CONSTRAINT pinned_messages_pkey PRIMARY KEY (space_id, message_id);


--
-- Name: reactions reactions_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.reactions
    ADD CONSTRAINT reactions_pkey PRIMARY KEY (message_id, user_id, reaction_key);


--
-- Name: receipts receipts_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.receipts
    ADD CONSTRAINT receipts_pkey PRIMARY KEY (message_id, user_id);


--
-- Name: schema_migrations schema_migrations_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.schema_migrations
    ADD CONSTRAINT schema_migrations_pkey PRIMARY KEY (module, version);


--
-- Name: send_operations send_operations_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.send_operations
    ADD CONSTRAINT send_operations_pkey PRIMARY KEY (space_id, author_user_id, client_message_id);


--
-- Name: space_members space_members_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.space_members
    ADD CONSTRAINT space_members_pkey PRIMARY KEY (space_id, user_id);


--
-- Name: space_user_states space_user_states_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.space_user_states
    ADD CONSTRAINT space_user_states_pkey PRIMARY KEY (space_id, user_id);


--
-- Name: spaces spaces_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.spaces
    ADD CONSTRAINT spaces_pkey PRIMARY KEY (id);


--
-- Name: spaces uq_chat_spaces_id_type; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.spaces
    ADD CONSTRAINT uq_chat_spaces_id_type UNIQUE (id, space_type);


--
-- Name: messages uq_messages_sequence; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.messages
    ADD CONSTRAINT uq_messages_sequence UNIQUE (sequence_no);


--
-- Name: messages uq_messages_space_id; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.messages
    ADD CONSTRAINT uq_messages_space_id UNIQUE (space_id, id);


--
-- Name: user_blocks user_blocks_pkey; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.user_blocks
    ADD CONSTRAINT user_blocks_pkey PRIMARY KEY (blocker_user_id, blocked_user_id);


--
-- Name: direct_conversations ux_direct_conversations_pair; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.direct_conversations
    ADD CONSTRAINT ux_direct_conversations_pair UNIQUE (user_low_id, user_high_id);


--
-- Name: attachments ux_message_attachments_object; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.attachments
    ADD CONSTRAINT ux_message_attachments_object UNIQUE (storage_provider, bucket_name, object_key);


--
-- Name: message_edits ux_message_edits_version; Type: CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.message_edits
    ADD CONSTRAINT ux_message_edits_version UNIQUE (message_id, version);


--
-- Name: inbox_events_consumer_name_received_at_idx; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX inbox_events_consumer_name_received_at_idx ON messaging.inbox_events USING btree (consumer_name, received_at) WHERE (processed_at IS NULL);


--
-- Name: ix_chat_space_members_active_user; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_chat_space_members_active_user ON messaging.space_members USING btree (user_id, space_id) WHERE (membership_status = 1);


--
-- Name: ix_chat_space_user_states_user; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_chat_space_user_states_user ON messaging.space_user_states USING btree (user_id, is_pinned DESC, updated_at DESC) WHERE (NOT is_hidden);


--
-- Name: ix_chat_spaces_recent; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_chat_spaces_recent ON messaging.spaces USING btree (last_activity_at DESC NULLS LAST) WHERE (status = 1);


--
-- Name: ix_dm_inbox_order; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_dm_inbox_order ON messaging.spaces USING btree (((last_activity_at IS NOT NULL)) DESC, last_activity_at DESC, id) WHERE ((space_type = 1) AND (status <> 3) AND (deleted_at IS NULL));


--
-- Name: ix_message_attachments_message; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_message_attachments_message ON messaging.attachments USING btree (message_id);


--
-- Name: ix_message_edits_message; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_message_edits_message ON messaging.message_edits USING btree (message_id, version DESC);


--
-- Name: ix_message_mentions_user; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_message_mentions_user ON messaging.mentions USING btree (mentioned_user_id, created_at DESC);


--
-- Name: ix_message_reactions_message; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_message_reactions_message ON messaging.reactions USING btree (message_id, reaction_key);


--
-- Name: ix_messages_author; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_messages_author ON messaging.messages USING btree (author_user_id, sequence_no DESC) WHERE (author_user_id IS NOT NULL);


--
-- Name: ix_messages_conversation_history; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_messages_conversation_history ON messaging.messages USING btree (space_id, conversation_sequence DESC);


--
-- Name: ix_messages_created_brin; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_messages_created_brin ON messaging.messages USING brin (created_at);


--
-- Name: ix_messages_reply; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_messages_reply ON messaging.messages USING btree (reply_to_message_id) WHERE (reply_to_message_id IS NOT NULL);


--
-- Name: ix_messages_search; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_messages_search ON messaging.messages USING gin (search_vector) WHERE (deleted_at IS NULL);


--
-- Name: ix_messages_space_history; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_messages_space_history ON messaging.messages USING btree (space_id, sequence_no DESC);


--
-- Name: ix_messages_thread; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_messages_thread ON messaging.messages USING btree (thread_root_id, sequence_no) WHERE (thread_root_id IS NOT NULL);


--
-- Name: ix_user_blocks_blocked; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX ix_user_blocks_blocked ON messaging.user_blocks USING btree (blocked_user_id, blocker_user_id);


--
-- Name: outbox_events_aggregate_type_aggregate_id_aggregate_version_idx; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX outbox_events_aggregate_type_aggregate_id_aggregate_version_idx ON messaging.outbox_events USING btree (aggregate_type, aggregate_id, aggregate_version);


--
-- Name: outbox_events_available_at_lease_expires_at_occurred_at_id_idx; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX outbox_events_available_at_lease_expires_at_occurred_at_id_idx ON messaging.outbox_events USING btree (available_at, lease_expires_at, occurred_at, id) WHERE ((published_at IS NULL) AND ((event_type)::text = 'Messaging.MessageChanged'::text));


--
-- Name: outbox_events_available_at_occurred_at_idx; Type: INDEX; Schema: messaging; Owner: -
--

CREATE INDEX outbox_events_available_at_occurred_at_idx ON messaging.outbox_events USING btree (available_at, occurred_at) WHERE (published_at IS NULL);


--
-- Name: ux_messages_client_id; Type: INDEX; Schema: messaging; Owner: -
--

CREATE UNIQUE INDEX ux_messages_client_id ON messaging.messages USING btree (space_id, author_user_id, client_message_id) WHERE ((author_user_id IS NOT NULL) AND (client_message_id IS NOT NULL));


--
-- Name: ux_messages_conversation_sequence; Type: INDEX; Schema: messaging; Owner: -
--

CREATE UNIQUE INDEX ux_messages_conversation_sequence ON messaging.messages USING btree (space_id, conversation_sequence);


--
-- Name: space_user_states tr_chat_space_user_states_touch; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE TRIGGER tr_chat_space_user_states_touch BEFORE UPDATE ON messaging.space_user_states FOR EACH ROW EXECUTE FUNCTION messaging.touch_updated_at();


--
-- Name: spaces tr_chat_spaces_touch; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE TRIGGER tr_chat_spaces_touch BEFORE UPDATE ON messaging.spaces FOR EACH ROW EXECUTE FUNCTION messaging.touch_updated_at_and_version();


--
-- Name: space_members tr_dm_member_membership; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE CONSTRAINT TRIGGER tr_dm_member_membership AFTER INSERT OR DELETE OR UPDATE ON messaging.space_members DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION messaging.check_direct_conversation_membership();


--
-- Name: direct_conversations tr_dm_pair_membership; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE CONSTRAINT TRIGGER tr_dm_pair_membership AFTER INSERT OR DELETE OR UPDATE ON messaging.direct_conversations DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION messaging.check_direct_conversation_membership();


--
-- Name: spaces tr_dm_space_membership; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE CONSTRAINT TRIGGER tr_dm_space_membership AFTER INSERT OR DELETE OR UPDATE ON messaging.spaces DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION messaging.check_direct_conversation_membership();


--
-- Name: group_conversations tr_group_conversations_touch; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE TRIGGER tr_group_conversations_touch BEFORE UPDATE ON messaging.group_conversations FOR EACH ROW EXECUTE FUNCTION messaging.touch_updated_at();


--
-- Name: space_members tr_member_ready_channel; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE TRIGGER tr_member_ready_channel BEFORE INSERT OR UPDATE ON messaging.space_members FOR EACH ROW EXECUTE FUNCTION messaging.require_ready_channel_space();


--
-- Name: messages tr_message_ready_channel; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE TRIGGER tr_message_ready_channel BEFORE INSERT OR UPDATE ON messaging.messages FOR EACH ROW EXECUTE FUNCTION messaging.require_ready_channel_space();


--
-- Name: outbox_events tr_outbox_ready_channel; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE TRIGGER tr_outbox_ready_channel BEFORE INSERT OR UPDATE ON messaging.outbox_events FOR EACH ROW EXECUTE FUNCTION messaging.require_ready_channel_space();


--
-- Name: access_fences tr_protect_access_fence; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE TRIGGER tr_protect_access_fence BEFORE UPDATE ON messaging.access_fences FOR EACH ROW EXECUTE FUNCTION messaging.protect_access_fence();


--
-- Name: channel_provisions tr_protect_channel_provision; Type: TRIGGER; Schema: messaging; Owner: -
--

CREATE TRIGGER tr_protect_channel_provision BEFORE UPDATE ON messaging.channel_provisions FOR EACH ROW EXECUTE FUNCTION messaging.protect_channel_provision();


--
-- Name: space_members fk_chat_space_members_space; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.space_members
    ADD CONSTRAINT fk_chat_space_members_space FOREIGN KEY (space_id) REFERENCES messaging.spaces(id) ON DELETE CASCADE;


--
-- Name: space_user_states fk_chat_space_user_states_space; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.space_user_states
    ADD CONSTRAINT fk_chat_space_user_states_space FOREIGN KEY (space_id) REFERENCES messaging.spaces(id) ON DELETE CASCADE;


--
-- Name: direct_conversations fk_direct_conversations_space; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.direct_conversations
    ADD CONSTRAINT fk_direct_conversations_space FOREIGN KEY (space_id, space_type) REFERENCES messaging.spaces(id, space_type) ON DELETE CASCADE;


--
-- Name: group_conversations fk_group_conversations_space; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.group_conversations
    ADD CONSTRAINT fk_group_conversations_space FOREIGN KEY (space_id, space_type) REFERENCES messaging.spaces(id, space_type) ON DELETE CASCADE;


--
-- Name: attachments fk_message_attachments_message; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.attachments
    ADD CONSTRAINT fk_message_attachments_message FOREIGN KEY (message_id) REFERENCES messaging.messages(id) ON DELETE CASCADE;


--
-- Name: message_edits fk_message_edits_message; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.message_edits
    ADD CONSTRAINT fk_message_edits_message FOREIGN KEY (message_id) REFERENCES messaging.messages(id) ON DELETE CASCADE;


--
-- Name: mentions fk_message_mentions_message; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.mentions
    ADD CONSTRAINT fk_message_mentions_message FOREIGN KEY (message_id) REFERENCES messaging.messages(id) ON DELETE CASCADE;


--
-- Name: reactions fk_message_reactions_message; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.reactions
    ADD CONSTRAINT fk_message_reactions_message FOREIGN KEY (message_id) REFERENCES messaging.messages(id) ON DELETE CASCADE;


--
-- Name: receipts fk_message_receipts_message; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.receipts
    ADD CONSTRAINT fk_message_receipts_message FOREIGN KEY (message_id) REFERENCES messaging.messages(id) ON DELETE CASCADE;


--
-- Name: messages fk_messages_reply; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.messages
    ADD CONSTRAINT fk_messages_reply FOREIGN KEY (space_id, reply_to_message_id) REFERENCES messaging.messages(space_id, id) ON DELETE RESTRICT;


--
-- Name: messages fk_messages_space; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.messages
    ADD CONSTRAINT fk_messages_space FOREIGN KEY (space_id) REFERENCES messaging.spaces(id) ON DELETE RESTRICT;


--
-- Name: messages fk_messages_thread_root; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.messages
    ADD CONSTRAINT fk_messages_thread_root FOREIGN KEY (space_id, thread_root_id) REFERENCES messaging.messages(space_id, id) ON DELETE RESTRICT;


--
-- Name: pinned_messages fk_pinned_messages_message; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.pinned_messages
    ADD CONSTRAINT fk_pinned_messages_message FOREIGN KEY (space_id, message_id) REFERENCES messaging.messages(space_id, id) ON DELETE CASCADE;


--
-- Name: send_operations fk_send_operations_message; Type: FK CONSTRAINT; Schema: messaging; Owner: -
--

ALTER TABLE ONLY messaging.send_operations
    ADD CONSTRAINT fk_send_operations_message FOREIGN KEY (space_id, message_id) REFERENCES messaging.messages(space_id, id) ON DELETE RESTRICT;


--
-- PostgreSQL database dump complete
--
