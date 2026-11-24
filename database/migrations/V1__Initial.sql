CREATE TABLE candles (
    provider text NOT NULL,
    instrument text NOT NULL,
    interval_seconds integer NOT NULL CHECK (interval_seconds > 0),
    open_time timestamptz NOT NULL,
    open numeric NOT NULL,
    high numeric NOT NULL,
    low numeric NOT NULL,
    close numeric NOT NULL,
    volume numeric NOT NULL,
    PRIMARY KEY (provider, instrument, interval_seconds, open_time),
    CHECK (low > 0 AND high >= low AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0)
);

-- A committed page is an audit record, not a promise that the provider returned every interval.
CREATE TABLE import_pages (
    run_id uuid NOT NULL,
    provider text NOT NULL,
    instrument text NOT NULL,
    interval_seconds integer NOT NULL,
    start_time timestamptz NOT NULL,
    end_time timestamptz NOT NULL,
    candle_count integer NOT NULL,
    missing_intervals integer NOT NULL,
    imported_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (run_id, start_time)
);
