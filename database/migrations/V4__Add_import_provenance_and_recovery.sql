-- Source revisions are immutable. URL alone cannot identify the bytes that were processed.
CREATE TABLE import_sources (
    id uuid PRIMARY KEY,
    origin text NOT NULL CHECK (length(origin) BETWEEN 1 AND 2048),
    content_sha256 text NOT NULL CHECK (content_sha256 ~ '^[0-9a-f]{64}$'),
    checksum_status text NOT NULL CHECK (checksum_status IN ('Unavailable', 'Published')),
    published_sha256 text CHECK (published_sha256 ~ '^[0-9a-f]{64}$'),
    observed_at timestamptz NOT NULL,
    CHECK ((checksum_status = 'Unavailable' AND published_sha256 IS NULL) OR
           (checksum_status = 'Published' AND published_sha256 IS NOT NULL)),
    CHECK (published_sha256 IS NULL OR published_sha256 = content_sha256),
    UNIQUE (origin, content_sha256)
);

-- Legacy runs retain NULL provenance; do not infer source identity from old page audits.
ALTER TABLE import_runs ADD COLUMN source_id uuid REFERENCES import_sources(id);
CREATE UNIQUE INDEX import_runs_source_work_idx ON import_runs
    (provider_id, instrument, interval_seconds, requested_start, requested_end, source_id)
    WHERE source_id IS NOT NULL;
ALTER TABLE import_runs ADD CONSTRAINT import_runs_source_range_check
    CHECK (source_id IS NULL OR (requested_start IS NOT NULL AND requested_end IS NOT NULL));

CREATE TABLE import_work (
    run_id uuid PRIMARY KEY REFERENCES import_runs(id),
    state text NOT NULL CHECK (state IN ('Pending', 'Running', 'Failed', 'Cancelled', 'Completed')),
    -- Zero-based data-record offset in the immutable source, never an inferred candle count.
    next_source_row bigint NOT NULL DEFAULT 0 CHECK (next_source_row >= 0),
    revision bigint NOT NULL DEFAULT 0 CHECK (revision >= 0),
    updated_at timestamptz NOT NULL,
    error_code text CHECK (length(error_code) BETWEEN 1 AND 128),
    CHECK ((state = 'Failed' AND error_code IS NOT NULL) OR (state <> 'Failed' AND error_code IS NULL))
);

ALTER TABLE import_pages ADD COLUMN source_row_start bigint;
ALTER TABLE import_pages ADD COLUMN source_row_end bigint;
ALTER TABLE import_pages ADD CONSTRAINT import_pages_source_rows_check CHECK (
    (source_row_start IS NULL AND source_row_end IS NULL) OR
    (source_row_start IS NOT NULL AND source_row_end IS NOT NULL AND
     source_row_start >= 0 AND source_row_end >= source_row_start));

COMMENT ON TABLE import_work IS
    'Committed processing progress only. Neither Completed nor next_source_row establishes verified candle coverage.';
