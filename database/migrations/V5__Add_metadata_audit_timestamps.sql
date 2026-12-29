-- Add nullable columns without defaults first: existing records have unknown audit
-- history. Setting defaults afterwards affects only future INSERTs, not old rows.
ALTER TABLE providers ADD COLUMN created_at timestamptz, ADD COLUMN updated_at timestamptz;
ALTER TABLE strategy_versions ADD COLUMN created_at timestamptz, ADD COLUMN updated_at timestamptz;
ALTER TABLE strategy_configurations ADD COLUMN created_at timestamptz, ADD COLUMN updated_at timestamptz;
ALTER TABLE simulation_runs ADD COLUMN updated_at timestamptz;
ALTER TABLE import_work ADD COLUMN created_at timestamptz;

ALTER TABLE providers ALTER COLUMN created_at SET DEFAULT clock_timestamp();
ALTER TABLE strategy_versions ALTER COLUMN created_at SET DEFAULT clock_timestamp();
ALTER TABLE strategy_configurations ALTER COLUMN created_at SET DEFAULT clock_timestamp();
ALTER TABLE simulation_runs ALTER COLUMN created_at SET DEFAULT clock_timestamp();
ALTER TABLE import_work ALTER COLUMN created_at SET DEFAULT clock_timestamp();

CREATE FUNCTION maintain_metadata_audit_timestamps() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        -- Preserve explicitly supplied creation instants (e.g. simulation contracts).
        -- Clients cannot supply a separate initial modification timestamp.
        NEW.created_at := COALESCE(NEW.created_at, clock_timestamp());
        NEW.updated_at := NEW.created_at;
    ELSE
        -- Restore audit fields before comparing the native row values. This makes
        -- null transitions significant and timestamp-only/no-op UPDATEs insignificant.
        NEW.created_at := OLD.created_at;
        NEW.updated_at := OLD.updated_at;
        IF NEW IS DISTINCT FROM OLD THEN
            NEW.updated_at := clock_timestamp();
        END IF;
    END IF;
    -- Do not suppress no-op rows: existing upserts depend on RETURNING and row counts.
    RETURN NEW;
END;
$$;

CREATE TRIGGER providers_audit_timestamps BEFORE INSERT OR UPDATE ON providers
    FOR EACH ROW EXECUTE FUNCTION maintain_metadata_audit_timestamps();
CREATE TRIGGER strategy_versions_audit_timestamps BEFORE INSERT OR UPDATE ON strategy_versions
    FOR EACH ROW EXECUTE FUNCTION maintain_metadata_audit_timestamps();
CREATE TRIGGER strategy_configurations_audit_timestamps BEFORE INSERT OR UPDATE ON strategy_configurations
    FOR EACH ROW EXECUTE FUNCTION maintain_metadata_audit_timestamps();
CREATE TRIGGER simulation_runs_audit_timestamps BEFORE INSERT OR UPDATE ON simulation_runs
    FOR EACH ROW EXECUTE FUNCTION maintain_metadata_audit_timestamps();
CREATE TRIGGER import_work_audit_timestamps BEFORE INSERT OR UPDATE ON import_work
    FOR EACH ROW EXECUTE FUNCTION maintain_metadata_audit_timestamps();

COMMENT ON FUNCTION maintain_metadata_audit_timestamps() IS
    'Database audit time: immutable creation instant, real non-audit value changes only; no-op upserts retain timestamps and RETURNING semantics.';
COMMENT ON COLUMN import_work.created_at IS
    'Database insertion time for new work. NULL for legacy work whose insertion time is unknown; not inferred from its run or last update.';
