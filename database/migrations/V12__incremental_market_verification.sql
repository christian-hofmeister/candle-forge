-- Reuse the candle identity index. Keep only compact verification facts per UTC
-- month, rather than a second index or copy of all historical candle rows.
CREATE TABLE market_verification_months (
    provider_id integer NOT NULL REFERENCES providers(id) ON DELETE CASCADE,
    instrument text NOT NULL,
    interval_seconds integer NOT NULL,
    month_start timestamptz NOT NULL,
    revision bigint NOT NULL DEFAULT 0,
    verified_start timestamptz,
    verified_end timestamptz,
    verified_at timestamptz,
    facts jsonb,
    PRIMARY KEY (provider_id, instrument, interval_seconds, month_start),
    CHECK (facts IS NULL OR (verified_start IS NOT NULL AND verified_end IS NOT NULL AND verified_at IS NOT NULL))
);

CREATE TABLE market_verification_progress (
    provider_id integer NOT NULL REFERENCES providers(id) ON DELETE CASCADE,
    instrument text NOT NULL,
    interval_seconds integer NOT NULL,
    mode text NOT NULL CHECK (mode IN ('Full','Incremental')),
    scope_start timestamptz NOT NULL,
    scope_end timestamptz NOT NULL,
    verified_at timestamptz NOT NULL,
    PRIMARY KEY (provider_id, instrument, interval_seconds, mode)
);

-- Statement transition tables keep invalidation proportional to touched months,
-- including manual SQL, legacy ingestion, repairs and both sides of identity edits.
CREATE FUNCTION invalidate_market_verification() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    changed_rows text;
BEGIN
    changed_rows := CASE TG_OP
        WHEN 'INSERT' THEN 'SELECT provider_id,instrument,interval_seconds,open_time FROM new_candles'
        WHEN 'DELETE' THEN 'SELECT provider_id,instrument,interval_seconds,open_time FROM old_candles'
        ELSE 'SELECT provider_id,instrument,interval_seconds,open_time FROM old_candles UNION ALL SELECT provider_id,instrument,interval_seconds,open_time FROM new_candles'
    END;
    EXECUTE 'INSERT INTO market_verification_months(provider_id,instrument,interval_seconds,month_start,revision)
        SELECT DISTINCT provider_id,instrument,interval_seconds,date_trunc(''month'',open_time,''UTC''),1
        FROM (' || changed_rows || ') changed
        ORDER BY provider_id,instrument,interval_seconds,4
        ON CONFLICT (provider_id,instrument,interval_seconds,month_start) DO UPDATE
        SET revision=market_verification_months.revision+1, facts=NULL';
    RETURN NULL;
END;
$$;

CREATE TRIGGER invalidate_verification_insert AFTER INSERT ON candles
    REFERENCING NEW TABLE AS new_candles FOR EACH STATEMENT EXECUTE FUNCTION invalidate_market_verification();
CREATE TRIGGER invalidate_verification_update AFTER UPDATE ON candles
    REFERENCING OLD TABLE AS old_candles NEW TABLE AS new_candles FOR EACH STATEMENT EXECUTE FUNCTION invalidate_market_verification();
CREATE TRIGGER invalidate_verification_delete AFTER DELETE ON candles
    REFERENCING OLD TABLE AS old_candles FOR EACH STATEMENT EXECUTE FUNCTION invalidate_market_verification();

CREATE FUNCTION invalidate_all_market_verification() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    UPDATE market_verification_months SET revision=revision+1, facts=NULL;
    RETURN NULL;
END;
$$;
CREATE TRIGGER invalidate_verification_truncate AFTER TRUNCATE ON candles
    FOR EACH STATEMENT EXECUTE FUNCTION invalidate_all_market_verification();
