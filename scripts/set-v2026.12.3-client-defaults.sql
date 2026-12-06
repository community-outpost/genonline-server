\set ON_ERROR_STOP on
BEGIN;
SET LOCAL lock_timeout = '3s';

LOCK TABLE public.flag_revisions, public.flags IN SHARE ROW EXCLUSIVE MODE;

DO $$
DECLARE
    active_revision integer;
    active_document jsonb;
    flag_node jsonb;
    draft_document jsonb;
    variant text;
    live_value jsonb;
    draft_value jsonb;
    change record;
    changes integer := 0;
BEGIN
    IF current_database() <> 'genonline' THEN
        RAISE EXCEPTION 'Expected the genonline application database, got %', current_database();
    END IF;

    SELECT number, document::jsonb INTO STRICT active_revision, active_document
    FROM public.flag_revisions ORDER BY number DESC LIMIT 1;

    FOR change IN
        SELECT * FROM (VALUES
            ('client.lobby.host_migration', 'false'::jsonb, 'true'::jsonb),
            ('client.telemetry.screenshot_width', '1440'::jsonb, '960'::jsonb),
            ('client.telemetry.screenshot_height', '700'::jsonb, '540'::jsonb)
        ) AS defaults(flag_key, old_value, new_value)
    LOOP
        flag_node := active_document #> ARRAY['flags', change.flag_key];
        variant := flag_node ->> 'defaultVariant';
        SELECT definition::jsonb INTO STRICT draft_document
        FROM public.flags WHERE key = change.flag_key AND archived_at IS NULL;

        IF variant IS NULL OR flag_node ? 'targeting'
           OR draft_document -> 'custom' NOT IN ('null'::jsonb, '{}'::jsonb)
           OR coalesce(draft_document -> 'rules', '[]'::jsonb) NOT IN ('null'::jsonb, '[]'::jsonb)
           OR flag_node ->> 'state' IS DISTINCT FROM 'ENABLED'
           OR coalesce(draft_document -> 'enabled', 'true'::jsonb) <> 'true'::jsonb THEN
            RAISE EXCEPTION 'Expected a simple enabled flag with no targeting: %', change.flag_key;
        END IF;

        live_value := flag_node #> ARRAY['variants', variant];
        draft_value := draft_document -> 'value';

        IF live_value = change.new_value AND draft_value = change.new_value THEN
            CONTINUE;
        END IF;
        IF live_value IS DISTINCT FROM change.old_value OR draft_value IS DISTINCT FROM change.old_value THEN
            RAISE EXCEPTION 'Expected matching old defaults in the live and draft flag: %', change.flag_key;
        END IF;

        active_document := jsonb_set(active_document, ARRAY['flags', change.flag_key, 'variants', variant], change.new_value, false);
        UPDATE public.flags
        SET definition = jsonb_set(draft_document, '{value}', change.new_value, false)::text,
            version = version + 1,
            updated_at = timezone('UTC', now()),
            updated_by = 'system'
        WHERE key = change.flag_key AND archived_at IS NULL;
        changes := changes + 1;
    END LOOP;

    IF changes > 0 THEN
        INSERT INTO public.flag_revisions (number, created_at, created_by, comment, document)
        VALUES (active_revision + 1, timezone('UTC', now()), 'system', 'v2026.12.3 client defaults', active_document::text);
    END IF;
    RAISE NOTICE 'v2026.12.3 defaults: % flag(s) changed', changes;
END
$$;
COMMIT;

