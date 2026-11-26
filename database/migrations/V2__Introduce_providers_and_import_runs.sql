CREATE TABLE providers (
    id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code text NOT NULL UNIQUE
);

INSERT INTO providers (code)
SELECT provider FROM candles
UNION
SELECT provider FROM import_pages;

-- A legacy run must describe one market series. Fail rather than silently discard conflicting metadata.
DO $$
BEGIN
    IF EXISTS (
        SELECT run_id FROM import_pages GROUP BY run_id
        HAVING count(DISTINCT (provider, instrument, interval_seconds)) > 1
    ) THEN
        RAISE EXCEPTION 'Legacy import pages contain inconsistent metadata for the same run';
    END IF;
END $$;

CREATE TABLE import_runs (
    id uuid PRIMARY KEY,
    provider_id integer NOT NULL REFERENCES providers(id),
    instrument text NOT NULL,
    interval_seconds integer NOT NULL CHECK (interval_seconds > 0),
    -- Legacy pages do not retain the originally requested range, especially after interrupted imports.
    requested_start timestamptz,
    requested_end timestamptz,
    created_at timestamptz NOT NULL DEFAULT now(),
    CHECK ((requested_start IS NULL AND requested_end IS NULL) OR
           (requested_start IS NOT NULL AND requested_end IS NOT NULL AND requested_start < requested_end))
);

INSERT INTO import_runs (id, provider_id, instrument, interval_seconds, created_at)
SELECT pages.run_id, providers.id, pages.instrument, pages.interval_seconds, min(pages.imported_at)
FROM import_pages AS pages
JOIN providers ON providers.code = pages.provider
GROUP BY pages.run_id, providers.id, pages.instrument, pages.interval_seconds;

ALTER TABLE candles ADD COLUMN provider_id integer;
UPDATE candles SET provider_id = providers.id FROM providers WHERE providers.code = candles.provider;
ALTER TABLE candles ALTER COLUMN provider_id SET NOT NULL;
ALTER TABLE candles ADD CONSTRAINT candles_provider_id_fkey FOREIGN KEY (provider_id) REFERENCES providers(id);
ALTER TABLE candles DROP CONSTRAINT candles_pkey;
ALTER TABLE candles ADD PRIMARY KEY (provider_id, instrument, interval_seconds, open_time);
ALTER TABLE candles DROP COLUMN provider;

ALTER TABLE import_pages ADD CONSTRAINT import_pages_run_id_fkey FOREIGN KEY (run_id) REFERENCES import_runs(id);
ALTER TABLE import_pages DROP COLUMN provider, DROP COLUMN instrument, DROP COLUMN interval_seconds;

CREATE INDEX import_runs_series_idx ON import_runs (provider_id, instrument, interval_seconds);
