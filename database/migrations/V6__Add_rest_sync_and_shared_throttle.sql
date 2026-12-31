-- REST observations are mutable snapshots, not archive revisions or source row offsets.
CREATE TABLE sync_progress (
    provider_id integer NOT NULL REFERENCES providers(id),
    instrument text NOT NULL,
    interval_seconds integer NOT NULL CHECK (interval_seconds = 60),
    start_time timestamptz NOT NULL,
    cursor_time timestamptz NOT NULL,
    revision bigint NOT NULL CHECK (revision >= 0),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    updated_at timestamptz NOT NULL,
    PRIMARY KEY (provider_id, instrument, interval_seconds),
    CHECK (cursor_time >= start_time)
);
CREATE TRIGGER sync_progress_audit_timestamps BEFORE INSERT OR UPDATE ON sync_progress
    FOR EACH ROW EXECUTE FUNCTION maintain_metadata_audit_timestamps();
CREATE TABLE sync_pages (
    id uuid PRIMARY KEY,
    run_id uuid NOT NULL,
    provider_id integer NOT NULL REFERENCES providers(id),
    instrument text NOT NULL,
    interval_seconds integer NOT NULL CHECK (interval_seconds = 60),
    start_time timestamptz NOT NULL,
    end_time timestamptz NOT NULL CHECK (end_time > start_time),
    origin text NOT NULL,
    observed_at timestamptz NOT NULL,
    response_sha256 text NOT NULL CHECK (response_sha256 ~ '^[0-9a-f]{64}$'),
    candle_count integer NOT NULL CHECK (candle_count >= 0),
    missing_intervals integer NOT NULL CHECK (missing_intervals >= 0),
    committed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    UNIQUE (run_id, start_time)
);
COMMENT ON TABLE sync_progress IS 'Processed REST request ranges, not verified historical coverage. Gaps remain in immutable page observations.';
CREATE INDEX sync_pages_series_idx ON sync_pages(provider_id, instrument, interval_seconds, start_time);

-- Scope identifiers are hashes; no account/IP credentials are retained here.
CREATE TABLE throttle_scopes (
    scope text PRIMARY KEY,
    policy_sha256 text NOT NULL,
    next_at timestamptz NOT NULL DEFAULT '-infinity',
    cooldown_until timestamptz NOT NULL DEFAULT '-infinity'
);
CREATE TABLE throttle_windows (
    scope text NOT NULL REFERENCES throttle_scopes(scope),
    seconds integer NOT NULL CHECK (seconds > 0),
    window_start timestamptz NOT NULL,
    used bigint NOT NULL CHECK (used >= 0),
    PRIMARY KEY (scope, seconds)
);
