-- This link identifies the most recent automatic extension, including after a
-- later manual correction. The change history records the actual chronology.
ALTER TABLE market_coverage
    ADD COLUMN last_sync_page_id uuid REFERENCES sync_pages(id);

CREATE TABLE market_coverage_changes (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    provider_id integer NOT NULL REFERENCES providers(id),
    instrument text NOT NULL,
    interval_seconds integer NOT NULL,
    record_kind text NOT NULL CHECK (record_kind IN ('Coverage','Exception')),
    change_kind text NOT NULL CHECK (change_kind IN ('Baseline','Manual','RestSync')),
    previous_values jsonb,
    new_values jsonb,
    sync_page_id uuid REFERENCES sync_pages(id),
    changed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    changed_by name NOT NULL DEFAULT current_user,
    CHECK (previous_values IS NOT NULL OR new_values IS NOT NULL),
    CHECK ((change_kind = 'RestSync') = (sync_page_id IS NOT NULL)),
    CHECK (change_kind <> 'RestSync' OR
        (record_kind = 'Coverage' AND previous_values IS NOT NULL AND new_values IS NOT NULL))
);

CREATE INDEX market_coverage_changes_series_idx
    ON market_coverage_changes(provider_id,instrument,interval_seconds,id);
CREATE UNIQUE INDEX market_coverage_changes_sync_page_idx
    ON market_coverage_changes(sync_page_id) WHERE sync_page_id IS NOT NULL;

-- Existing metadata has no historical edit trail. Capture its current state
-- without attributing earlier changes to the migration or to REST.
INSERT INTO market_coverage_changes(provider_id,instrument,interval_seconds,record_kind,change_kind,new_values)
SELECT provider_id,instrument,interval_seconds,'Coverage','Baseline',to_jsonb(m)
FROM market_coverage m;
INSERT INTO market_coverage_changes(provider_id,instrument,interval_seconds,record_kind,change_kind,new_values)
SELECT provider_id,instrument,interval_seconds,'Exception','Baseline',to_jsonb(e)
FROM market_coverage_exceptions e;

CREATE FUNCTION audit_market_coverage_change() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
    previous_row jsonb;
    new_row jsonb;
    identity_row jsonb;
    kind text := 'Manual';
    entity text := CASE WHEN TG_TABLE_NAME = 'market_coverage' THEN 'Coverage' ELSE 'Exception' END;
    page_id uuid;
BEGIN
    IF TG_OP = 'UPDATE' AND NEW IS NOT DISTINCT FROM OLD THEN
        RETURN NULL;
    END IF;
    IF TG_OP <> 'INSERT' THEN previous_row := to_jsonb(OLD); END IF;
    IF TG_OP <> 'DELETE' THEN new_row := to_jsonb(NEW); END IF;
    identity_row := COALESCE(new_row, previous_row);

    IF entity = 'Coverage' AND TG_OP <> 'DELETE' THEN
        IF TG_OP = 'INSERT' AND NEW.last_sync_page_id IS NOT NULL THEN
            RAISE EXCEPTION 'Coverage must be documented before REST synchronization can extend it';
        END IF;
        IF TG_OP = 'UPDATE' AND NEW.last_sync_page_id IS DISTINCT FROM OLD.last_sync_page_id
            AND NEW.last_sync_page_id IS NOT NULL THEN
            page_id := NEW.last_sync_page_id;
            -- Attribution must refer to a page from this series, committed with
            -- a connected cursor. A REST extension may change only the horizon
            -- and the provenance link.
            IF (new_row - 'documented_until' - 'last_sync_page_id') IS DISTINCT FROM
                (previous_row - 'documented_until' - 'last_sync_page_id')
                OR NEW.documented_until <= OLD.documented_until
                OR (NEW.delisted_at IS NOT NULL AND NEW.documented_until > NEW.delisted_at)
                OR NOT EXISTS (
                    SELECT 1 FROM sync_pages p JOIN sync_progress s
                        ON s.provider_id=p.provider_id AND s.instrument=p.instrument AND s.interval_seconds=p.interval_seconds
                    WHERE p.id=page_id AND p.provider_id=NEW.provider_id
                        AND p.instrument=NEW.instrument AND p.interval_seconds=NEW.interval_seconds
                        AND OLD.documented_until >= s.start_time
                        AND p.end_time <= s.cursor_time
                        AND NEW.documented_until = LEAST(s.cursor_time, COALESCE(NEW.delisted_at,s.cursor_time))
                ) THEN
                RAISE EXCEPTION 'Invalid REST coverage extension or sync page provenance';
            END IF;
            kind := 'RestSync';
        END IF;
    END IF;

    INSERT INTO market_coverage_changes(provider_id,instrument,interval_seconds,record_kind,
        change_kind,previous_values,new_values,sync_page_id)
    VALUES ((identity_row->>'provider_id')::integer, identity_row->>'instrument',
        (identity_row->>'interval_seconds')::integer, entity, kind, previous_row, new_row, page_id);
    RETURN NULL;
END;
$$;

CREATE TRIGGER market_coverage_change_history AFTER INSERT OR UPDATE OR DELETE ON market_coverage
    FOR EACH ROW EXECUTE FUNCTION audit_market_coverage_change();
CREATE TRIGGER market_coverage_exception_change_history AFTER INSERT OR UPDATE OR DELETE ON market_coverage_exceptions
    FOR EACH ROW EXECUTE FUNCTION audit_market_coverage_change();

COMMENT ON COLUMN market_coverage.last_sync_page_id IS
    'Most recent automatic extension page; later manual corrections are represented in market_coverage_changes.';
COMMENT ON TABLE market_coverage_changes IS
    'Coverage metadata snapshots and edits, including REST page provenance; not a record of verified candle completeness.';
