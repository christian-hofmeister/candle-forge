-- A composite FK enforces the supported provider without assuming its numeric ID.
-- Only the small provider lookup table gains an index; existing candle indexes are untouched.
ALTER TABLE providers ADD CONSTRAINT providers_id_code_key UNIQUE (id, code);

CREATE TABLE market_data_series (
    provider_id integer NOT NULL,
    provider_code text NOT NULL DEFAULT 'binance-spot' CHECK (provider_code = 'binance-spot'),
    instrument text NOT NULL CHECK (instrument ~ '^[A-Z0-9]{2,}$'),
    interval_seconds integer NOT NULL CHECK (interval_seconds = 60),
    requested_start timestamptz NOT NULL CHECK (isfinite(requested_start) AND
        requested_start >= '1970-01-01Z' AND requested_start = date_trunc('minute', requested_start, 'UTC')),
    onboarding_state text NOT NULL DEFAULT 'Pending' CHECK (onboarding_state IN ('Pending', 'Ready')),
    enabled boolean NOT NULL DEFAULT false,
    sync_enabled boolean NOT NULL DEFAULT true,
    verify_enabled boolean NOT NULL DEFAULT true,
    repair_enabled boolean NOT NULL DEFAULT true,
    status_enabled boolean NOT NULL DEFAULT true,
    onboarding_verified_at timestamptz,
    onboarding_verified_until timestamptz,
    onboarding_missing_intervals bigint CHECK (onboarding_missing_intervals >= 0),
    onboarding_unresolved_anomaly_intervals bigint CHECK (onboarding_unresolved_anomaly_intervals >= 0),
    onboarding_note text CHECK (length(trim(onboarding_note)) BETWEEN 1 AND 1024 AND length(onboarding_note) <= 1024),
    revision bigint NOT NULL DEFAULT 0 CHECK (revision >= 0),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (provider_id, instrument, interval_seconds),
    FOREIGN KEY (provider_id, provider_code) REFERENCES providers(id, code),
    CHECK (NOT enabled OR onboarding_state = 'Ready'),
    CHECK (
        (onboarding_state = 'Pending' AND onboarding_verified_at IS NULL AND
         onboarding_verified_until IS NULL AND onboarding_missing_intervals IS NULL AND
         onboarding_unresolved_anomaly_intervals IS NULL AND onboarding_note IS NULL)
        OR
        (onboarding_state = 'Ready' AND onboarding_verified_at IS NOT NULL AND
         isfinite(onboarding_verified_at) AND onboarding_verified_until IS NOT NULL AND
         isfinite(onboarding_verified_until) AND onboarding_verified_until > requested_start AND
         onboarding_verified_until <= onboarding_verified_at AND
         onboarding_verified_until = date_trunc('minute', onboarding_verified_until, 'UTC') AND
         onboarding_missing_intervals IS NOT NULL AND onboarding_unresolved_anomaly_intervals IS NOT NULL AND
         ((onboarding_missing_intervals = 0 AND onboarding_unresolved_anomaly_intervals = 0) OR onboarding_note IS NOT NULL))
    )
);

-- Run before the V5 audit trigger. Revision advances only for a real configuration
-- change, including readiness, even when an administrative SQL update omits it.
CREATE FUNCTION maintain_market_series_revision() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        NEW.revision := 0;
    ELSE
        IF OLD.onboarding_state = 'Ready' AND
            (NEW.requested_start IS DISTINCT FROM OLD.requested_start OR NEW.onboarding_state <> 'Ready') THEN
            RAISE EXCEPTION 'Ready market series require explicit re-onboarding to change their baseline or readiness state'
                USING ERRCODE = '23514';
        END IF;
        NEW.revision := OLD.revision;
        NEW.created_at := OLD.created_at;
        NEW.updated_at := OLD.updated_at;
        IF NEW IS DISTINCT FROM OLD THEN
            NEW.revision := OLD.revision + 1;
        END IF;
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER market_data_series_00_revision BEFORE INSERT OR UPDATE ON market_data_series
    FOR EACH ROW EXECUTE FUNCTION maintain_market_series_revision();
CREATE TRIGGER market_data_series_audit_timestamps BEFORE INSERT OR UPDATE ON market_data_series
    FOR EACH ROW EXECUTE FUNCTION maintain_metadata_audit_timestamps();

-- Rows are created on first dispatch. The table stores the latest attempt, not
-- unbounded job history or full verification reports.
CREATE TABLE market_series_maintenance (
    provider_id integer NOT NULL,
    instrument text NOT NULL,
    interval_seconds integer NOT NULL,
    operation text NOT NULL CHECK (operation IN ('Sync', 'Verify', 'Repair', 'Status')),
    attempt_id uuid NOT NULL,
    started_at timestamptz NOT NULL CHECK (isfinite(started_at)),
    finished_at timestamptz CHECK (isfinite(finished_at) AND finished_at >= started_at),
    outcome text NOT NULL CHECK (outcome IN ('Running', 'Succeeded', 'NoWork', 'Unresolved', 'Failed',
        'Deferred', 'Cancelled', 'Interrupted')),
    child_exit_code integer CHECK (child_exit_code >= 0),
    last_successful_at timestamptz CHECK (isfinite(last_successful_at) AND
        last_successful_at <= COALESCE(finished_at, started_at)),
    scope_start timestamptz,
    scope_end timestamptz,
    error_code text CHECK (length(trim(error_code)) BETWEEN 1 AND 128 AND length(error_code) <= 128),
    result_summary jsonb CHECK (jsonb_typeof(result_summary) = 'object' AND octet_length(result_summary::text) <= 8192),
    PRIMARY KEY (provider_id, instrument, interval_seconds, operation),
    FOREIGN KEY (provider_id, instrument, interval_seconds)
        REFERENCES market_data_series(provider_id, instrument, interval_seconds),
    CHECK ((outcome = 'Running') = (finished_at IS NULL)),
    CHECK (outcome <> 'Running' OR (child_exit_code IS NULL AND error_code IS NULL AND result_summary IS NULL)),
    CHECK (outcome NOT IN ('Succeeded', 'NoWork') OR
        (last_successful_at IS NOT NULL AND last_successful_at = finished_at)),
    CHECK ((scope_start IS NULL AND scope_end IS NULL) OR
        (scope_start IS NOT NULL AND scope_end IS NOT NULL AND isfinite(scope_start) AND isfinite(scope_end)
         AND scope_start < scope_end AND scope_start = date_trunc('minute', scope_start, 'UTC')
         AND scope_end = date_trunc('minute', scope_end, 'UTC')))
);
