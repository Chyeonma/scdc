-- ACC-W05: additive owner upgrade; never truncate or normalize existing user data silently.
CREATE OR REPLACE FUNCTION identity.trim_text(value text) RETURNS text
LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE AS $$
    SELECT btrim(value, chr(9) || chr(10) || chr(11) || chr(12) || chr(13) || chr(32) || chr(133) || chr(160) || chr(5760)
        || chr(8192) || chr(8193) || chr(8194) || chr(8195) || chr(8196) || chr(8197)
        || chr(8198) || chr(8199) || chr(8200) || chr(8201) || chr(8202)
        || chr(8232) || chr(8233) || chr(8239) || chr(8287) || chr(12288))
$$;
CREATE OR REPLACE FUNCTION identity.utf16_length(value text) RETURNS integer
LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE AS $$
    SELECT coalesce(sum(CASE WHEN ch='' THEN 0 WHEN ascii(ch)>65535 THEN 2 ELSE 1 END),0)::integer
    FROM regexp_split_to_table(value,'') AS chars(ch)
$$;
REVOKE ALL ON FUNCTION identity.trim_text(text), identity.utf16_length(text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION identity.trim_text(text), identity.utf16_length(text) TO scdc_identity;

DO $$ BEGIN
    IF EXISTS (SELECT 1 FROM identity.user_profiles
        WHERE display_name<>identity.trim_text(display_name) OR identity.utf16_length(display_name) NOT BETWEEN 1 AND 64
        OR (bio IS NOT NULL AND (bio<>identity.trim_text(bio) OR identity.utf16_length(bio) NOT BETWEEN 1 AND 500))
        OR locale<>identity.trim_text(locale) OR identity.utf16_length(locale) NOT BETWEEN 1 AND 16
        OR timezone<>identity.trim_text(timezone) OR identity.utf16_length(timezone) NOT BETWEEN 1 AND 64)
    THEN RAISE EXCEPTION 'ACC-W05 requires review of noncanonical or oversized profile rows; no user data has been changed';
    END IF;
END $$;
ALTER TABLE identity.user_profiles
    DROP CONSTRAINT IF EXISTS ck_user_profiles_display_name,
    DROP CONSTRAINT IF EXISTS ck_user_profiles_bio,
    ADD CONSTRAINT ck_user_profiles_display_name CHECK(display_name=identity.trim_text(display_name) AND identity.utf16_length(display_name) BETWEEN 1 AND 64),
    ADD CONSTRAINT ck_user_profiles_bio CHECK(bio IS NULL OR (bio=identity.trim_text(bio) AND identity.utf16_length(bio) BETWEEN 1 AND 500)),
    ADD CONSTRAINT ck_user_profiles_locale CHECK(locale=identity.trim_text(locale) AND identity.utf16_length(locale) BETWEEN 1 AND 16),
    ADD CONSTRAINT ck_user_profiles_timezone CHECK(timezone=identity.trim_text(timezone) AND identity.utf16_length(timezone) BETWEEN 1 AND 64);
