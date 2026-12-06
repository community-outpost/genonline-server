-- Run in the same PostgreSQL transaction as a populated pg_temp.imported_name_cohort
-- (id bigint PRIMARY KEY), exported from the immutable, verified import baseline.
-- The caller owns COMMIT and must use the designated staging database only.
LOCK TABLE public.users IN SHARE ROW EXCLUSIVE MODE;

DO $backfill$
DECLARE
    affected bigint;
BEGIN
    IF current_setting('genonline.imported_name_backfill_target', true) IS DISTINCT FROM current_database()
        OR current_database() !~ '^genonline_(keyed_stage|name_backfill_test)_' THEN
        RAISE EXCEPTION 'Specify the approved staging database before running the imported-name backfill';
    END IF;

    IF to_regclass('pg_temp.imported_name_cohort') IS NULL THEN
        RAISE EXCEPTION 'The imported-name cohort is required';
    END IF;

    IF NOT EXISTS (SELECT 1 FROM pg_temp.imported_name_cohort) THEN
        RAISE EXCEPTION 'The imported-name cohort is empty';
    END IF;

    CREATE TABLE IF NOT EXISTS public.imported_name_backfill_receipt (
        id integer PRIMARY KEY CHECK (id = 1),
        applied_at timestamp with time zone NOT NULL,
        affected bigint NOT NULL CHECK (affected >= 0)
    );

    IF EXISTS (SELECT 1 FROM public.imported_name_backfill_receipt WHERE id = 1) THEN
        RAISE NOTICE 'Imported-name backfill already applied';
        RETURN;
    END IF;

    UPDATE public.users AS u
       SET name_required_at = timestamp with time zone '1970-01-01 00:00:00+00'
      FROM pg_temp.imported_name_cohort AS cohort
     WHERE u.id = cohort.id AND u.name_required_at IS NULL AND u.state = 'active';

    GET DIAGNOSTICS affected = ROW_COUNT;
    INSERT INTO public.imported_name_backfill_receipt VALUES (1, clock_timestamp(), affected);
    RAISE NOTICE 'Imported-name confirmation queued for % users', affected;
END $backfill$;
