-- ------------------------------------------------------------------------------
-- 1.0.2 → 1.0.3 — receipt retention
--
-- Receipts (transaction_media) are only needed while the points can still be disputed, so
-- they are deleted after the transaction is closed: 60 days after "Received", 180 days after
-- "Disputed" (complaints with the program take longer). The user gets an in-app/push notice
-- 7 days before, and never less than 7 days before the files are removed.
--
--   transaction_closed_at             when the status became Received/Disputed (server time; the
--                                     status date the user picks may be backdated, so it can't
--                                     drive the deletion)
--   transaction_media_purge_warned_at when the 7-day notice was sent
--   transaction_media_purged_at       when the receipts were deleted
--
-- Transactions closed before this version get their last update time as closing time; the
-- notice rule still gives every one of them 7 days before anything is deleted.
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

CALL check_my_db_version('1.0.2');

-- 2. NEW COLUMNS
ALTER TABLE public.transaction
    ADD COLUMN transaction_closed_at timestamptz NULL,
    ADD COLUMN transaction_media_purge_warned_at timestamptz NULL,
    ADD COLUMN transaction_media_purged_at timestamptz NULL
;

COMMENT ON COLUMN public.transaction.transaction_closed_at
    IS 'When the status became Received or Disputed (server time). Starts the receipt retention period.'
;

COMMENT ON COLUMN public.transaction.transaction_media_purge_warned_at
    IS 'When the user was notified that the receipts will be deleted (7 days before).'
;

COMMENT ON COLUMN public.transaction.transaction_media_purged_at
    IS 'When the receipts were deleted at the end of the retention period.'
;

-- 3. BACKFILL CLOSED TRANSACTIONS
UPDATE public.transaction
SET transaction_closed_at = row_update_time
WHERE transaction_status IN (1, 2)
  AND transaction_closed_at IS NULL
;

-- 4. INDEX FOR THE DAILY RETENTION JOB (closed transactions whose receipts are still stored)
CREATE INDEX transaction_media_retention_idx ON public.transaction (transaction_closed_at)
    WHERE transaction_closed_at IS NOT NULL AND transaction_media_purged_at IS NULL
;

-- 5. UPDATE DB VERSION
INSERT INTO public.db_version (version_number, version_notes) VALUES
    ('1.0.3', 'Receipt retention: closed_at, purge notice and purge dates on transaction')
;
