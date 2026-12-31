CREATE TABLE sync_attempts (
    id uuid PRIMARY KEY,
    provider text NOT NULL,
    instrument text NOT NULL,
    started_at timestamptz NOT NULL,
    finished_at timestamptz,
    outcome text NOT NULL CHECK (outcome IN ('Running', 'Succeeded', 'Unresolved', 'Failed')),
    CHECK ((outcome = 'Running') = (finished_at IS NULL))
);

CREATE INDEX sync_attempts_series_idx ON sync_attempts(provider, instrument, started_at DESC, id DESC);
