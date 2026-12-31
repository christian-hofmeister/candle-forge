CREATE TABLE archive_rejections (
    source_id uuid NOT NULL REFERENCES import_sources(id),
    source_row bigint NOT NULL CHECK (source_row >= 0),
    run_id uuid NOT NULL REFERENCES import_runs(id),
    open_time timestamptz NOT NULL,
    close_time timestamptz NOT NULL,
    raw_record text NOT NULL CHECK (length(raw_record) <= 4096),
    reason text NOT NULL CHECK (reason IN ('InvalidMinuteAlignment', 'InvalidClosingTimestamp')),
    affected_start timestamptz NOT NULL,
    affected_end timestamptz NOT NULL CHECK (affected_end > affected_start),
    detected_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (source_id, source_row)
);
CREATE INDEX archive_rejections_run_idx ON archive_rejections(run_id);

CREATE TABLE archive_anomaly_intervals (
    provider_id integer NOT NULL REFERENCES providers(id),
    instrument text NOT NULL,
    interval_seconds integer NOT NULL CHECK (interval_seconds = 60),
    open_time timestamptz NOT NULL,
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending','Covered','Repaired','Unresolved','Failed','Excluded')),
    repair_run_id uuid REFERENCES repair_runs(id),
    attempted_at timestamptz,
    PRIMARY KEY (provider_id, instrument, interval_seconds, open_time)
);
CREATE INDEX archive_anomaly_pending_idx ON archive_anomaly_intervals(provider_id, instrument, interval_seconds, open_time)
    WHERE status IN ('Pending','Unresolved','Failed');

CREATE TABLE archive_anomaly_attempts (
    id uuid PRIMARY KEY,
    provider_id integer NOT NULL REFERENCES providers(id),
    instrument text NOT NULL,
    interval_seconds integer NOT NULL CHECK (interval_seconds = 60),
    start_time timestamptz NOT NULL,
    end_time timestamptz NOT NULL CHECK (end_time > start_time),
    attempted_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    repair_run_id uuid REFERENCES repair_runs(id),
    outcome text NOT NULL CHECK (outcome IN ('Succeeded','Unresolved','Failed'))
);
CREATE INDEX archive_anomaly_attempts_series_idx ON archive_anomaly_attempts(provider_id,instrument,interval_seconds,start_time);
CREATE INDEX repair_changes_open_time_idx ON repair_changes(open_time);
