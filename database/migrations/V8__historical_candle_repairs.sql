CREATE TABLE repair_runs (
    id uuid PRIMARY KEY,
    provider_id integer NOT NULL REFERENCES providers(id),
    instrument text NOT NULL,
    interval_seconds integer NOT NULL CHECK (interval_seconds = 60),
    start_time timestamptz NOT NULL,
    end_time timestamptz NOT NULL CHECK (end_time > start_time),
    replace_invalid boolean NOT NULL,
    origin text NOT NULL,
    observed_at timestamptz NOT NULL,
    response_sha256 text NOT NULL CHECK (response_sha256 ~ '^[0-9a-f]{64}$'),
    committed_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE TABLE repair_changes (
    run_id uuid NOT NULL REFERENCES repair_runs(id),
    open_time timestamptz NOT NULL,
    action text NOT NULL CHECK (action IN ('Inserted', 'ReplacedInvalid')),
    before_values jsonb,
    after_values jsonb NOT NULL,
    PRIMARY KEY (run_id, open_time),
    CHECK ((action = 'Inserted' AND before_values IS NULL) OR
           (action = 'ReplacedInvalid' AND before_values IS NOT NULL))
);
