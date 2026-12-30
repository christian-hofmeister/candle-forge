CREATE TABLE market_coverage (
    provider_id integer NOT NULL REFERENCES providers(id),
    instrument text NOT NULL,
    interval_seconds integer NOT NULL CHECK (interval_seconds > 0),
    listed_at timestamptz NOT NULL,
    delisted_at timestamptz,
    documented_until timestamptz NOT NULL,
    evidence text NOT NULL CHECK (length(trim(evidence)) > 0),
    PRIMARY KEY (provider_id, instrument, interval_seconds),
    CHECK (documented_until > listed_at),
    CHECK (delisted_at IS NULL OR delisted_at > listed_at)
);

CREATE TABLE market_coverage_exceptions (
    provider_id integer NOT NULL,
    instrument text NOT NULL,
    interval_seconds integer NOT NULL,
    start_time timestamptz NOT NULL,
    end_time timestamptz NOT NULL CHECK (end_time > start_time),
    evidence text NOT NULL CHECK (length(trim(evidence)) > 0),
    PRIMARY KEY (provider_id, instrument, interval_seconds, start_time),
    FOREIGN KEY (provider_id, instrument, interval_seconds)
        REFERENCES market_coverage(provider_id, instrument, interval_seconds)
);
