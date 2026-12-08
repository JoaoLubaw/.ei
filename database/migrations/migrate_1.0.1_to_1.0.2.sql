-- ------------------------------------------------------------------------------
-- 1.0.1 → 1.0.2 — readable card colours for Esfera, Livelo and Latam Pass
--
-- The home card draws a radial gradient: secondary colour at the centre (behind the points
-- and the logo), primary colour at the edges. These three programs had a dark/saturated
-- centre that hid their logos (Esfera: black logo on black; Livelo: pink logo on pink/navy;
-- Latam Pass: navy logo on indigo/coral). They now follow the light style of the other cards:
-- white centre, light brand tint at the edges (the app switches the text to dark on light centres).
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

CALL check_my_db_version('1.0.1');

-- 2. CARD COLOURS (primary = edges, secondary = centre)
UPDATE public.loyalty_program
SET loyalty_program_brand_primary_color = '#F7C3C3', loyalty_program_brand_secondary_color = '#FFFFFF'
WHERE loyalty_program_name = 'Esfera';

UPDATE public.loyalty_program
SET loyalty_program_brand_primary_color = '#FFC2DE', loyalty_program_brand_secondary_color = '#FFFFFF'
WHERE loyalty_program_name = 'Livelo';

UPDATE public.loyalty_program
SET loyalty_program_brand_primary_color = '#CFC8F5', loyalty_program_brand_secondary_color = '#FFFFFF'
WHERE loyalty_program_name = 'Latam Pass';

-- 3. UPDATE DB VERSION
INSERT INTO public.db_version (version_number, version_notes) VALUES
    ('1.0.2', 'Readable card colours for Esfera, Livelo and Latam Pass')
;
