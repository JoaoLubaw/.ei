-- ------------------------------------------------------------------------------
-- 1.0.0 → 1.0.1 — timestamp → timestamptz
--
-- Every date-time column was "timestamp without time zone": it stores a wall-clock value
-- with no zone, and the API (Npgsql) sends UTC instants that Postgres converted using the
-- session time zone. If that time zone ever changed (another image/server, a manual SET),
-- new values would be silently shifted. timestamptz stores an absolute instant instead,
-- and matches how the EF Core model maps DateTime.
--
-- Existing values were written in UTC, so they are reinterpreted AT TIME ZONE 'UTC'.
-- Date-only columns (transaction dates) stay as "date".
-- ------------------------------------------------------------------------------

-- 1. VERIFY CURRENT VERSION
CREATE OR REPLACE PROCEDURE check_my_db_version
(
    IN expected_version VARCHAR(20)
)
LANGUAGE 'plpgsql'
AS $BODY$
BEGIN
    IF expected_version <> (SELECT version_number FROM public.db_version ORDER BY db_version_id DESC LIMIT 1) THEN
        RAISE EXCEPTION USING MESSAGE = 'This migration script can''t be applied on current database. Expected: ' || expected_version;
    END IF;
END
$BODY$;

CALL check_my_db_version('1.0.0');

-- 2. DATE-TIME COLUMNS → timestamptz
ALTER TABLE public.db_version
    ALTER COLUMN row_creation_time TYPE timestamptz USING row_creation_time AT TIME ZONE 'UTC',
    ALTER COLUMN row_update_time   TYPE timestamptz USING row_update_time   AT TIME ZONE 'UTC';

ALTER TABLE public.configuration
    ALTER COLUMN row_creation_time TYPE timestamptz USING row_creation_time AT TIME ZONE 'UTC',
    ALTER COLUMN row_update_time   TYPE timestamptz USING row_update_time   AT TIME ZONE 'UTC';

ALTER TABLE public."user"
    ALTER COLUMN user_email_verified_at TYPE timestamptz USING user_email_verified_at AT TIME ZONE 'UTC',
    ALTER COLUMN user_accepted_terms_at TYPE timestamptz USING user_accepted_terms_at AT TIME ZONE 'UTC',
    ALTER COLUMN row_creation_time      TYPE timestamptz USING row_creation_time      AT TIME ZONE 'UTC',
    ALTER COLUMN row_update_time        TYPE timestamptz USING row_update_time        AT TIME ZONE 'UTC';

ALTER TABLE public.user_session
    ALTER COLUMN user_session_refresh_token_expires_at TYPE timestamptz USING user_session_refresh_token_expires_at AT TIME ZONE 'UTC',
    ALTER COLUMN row_creation_time                     TYPE timestamptz USING row_creation_time                     AT TIME ZONE 'UTC',
    ALTER COLUMN row_update_time                       TYPE timestamptz USING row_update_time                       AT TIME ZONE 'UTC';

ALTER TABLE public.verification_code
    ALTER COLUMN verification_code_expires_at TYPE timestamptz USING verification_code_expires_at AT TIME ZONE 'UTC',
    ALTER COLUMN verification_code_used_at    TYPE timestamptz USING verification_code_used_at    AT TIME ZONE 'UTC',
    ALTER COLUMN row_creation_time            TYPE timestamptz USING row_creation_time            AT TIME ZONE 'UTC',
    ALTER COLUMN row_update_time              TYPE timestamptz USING row_update_time              AT TIME ZONE 'UTC';

ALTER TABLE public.loyalty_program
    ALTER COLUMN row_creation_time TYPE timestamptz USING row_creation_time AT TIME ZONE 'UTC',
    ALTER COLUMN row_update_time   TYPE timestamptz USING row_update_time   AT TIME ZONE 'UTC';

ALTER TABLE public.user_loyalty_program
    ALTER COLUMN row_creation_time TYPE timestamptz USING row_creation_time AT TIME ZONE 'UTC',
    ALTER COLUMN row_update_time   TYPE timestamptz USING row_update_time   AT TIME ZONE 'UTC';

ALTER TABLE public.transaction
    ALTER COLUMN row_creation_time TYPE timestamptz USING row_creation_time AT TIME ZONE 'UTC',
    ALTER COLUMN row_update_time   TYPE timestamptz USING row_update_time   AT TIME ZONE 'UTC';

ALTER TABLE public.transaction_media
    ALTER COLUMN row_creation_time TYPE timestamptz USING row_creation_time AT TIME ZONE 'UTC',
    ALTER COLUMN row_update_time   TYPE timestamptz USING row_update_time   AT TIME ZONE 'UTC';

ALTER TABLE public.notification
    ALTER COLUMN notification_read_at TYPE timestamptz USING notification_read_at AT TIME ZONE 'UTC',
    ALTER COLUMN row_creation_time    TYPE timestamptz USING row_creation_time    AT TIME ZONE 'UTC',
    ALTER COLUMN row_update_time      TYPE timestamptz USING row_update_time      AT TIME ZONE 'UTC';

-- 3. UPDATE DB VERSION
INSERT INTO public.db_version (version_number, version_notes) VALUES
    ('1.0.1', 'Date-time columns converted to timestamptz')
;
