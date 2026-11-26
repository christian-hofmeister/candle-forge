CREATE TABLE strategy_versions (
    id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code text NOT NULL,
    version text NOT NULL,
    description text NOT NULL,
    UNIQUE (code, version)
);

CREATE TABLE strategy_configurations (
    id uuid PRIMARY KEY,
    strategy_version_id integer NOT NULL REFERENCES strategy_versions(id),
    parameters jsonb NOT NULL CHECK (jsonb_typeof(parameters) = 'object'),
    UNIQUE (strategy_version_id, parameters)
);

CREATE TABLE simulation_runs (
    id uuid PRIMARY KEY,
    configuration_id uuid NOT NULL REFERENCES strategy_configurations(id),
    provider_id integer NOT NULL REFERENCES providers(id),
    instrument text NOT NULL,
    interval_seconds integer NOT NULL CHECK (interval_seconds > 0),
    start_time timestamptz NOT NULL,
    end_time timestamptz NOT NULL CHECK (end_time > start_time),
    initial_capital numeric NOT NULL CHECK (initial_capital > 0),
    fee_rate numeric NOT NULL CHECK (fee_rate >= 0 AND fee_rate < 1),
    slippage_rate numeric NOT NULL CHECK (slippage_rate >= 0 AND slippage_rate < 1),
    execution_model text NOT NULL,
    engine_version text NOT NULL,
    build_hash text NOT NULL,
    data_hash text NOT NULL,
    status text NOT NULL CHECK (status IN ('Running','Completed','Failed','Cancelled')),
    error_code text,
    created_at timestamptz NOT NULL,
    finished_at timestamptz,
    CHECK ((status = 'Running' AND finished_at IS NULL) OR (status <> 'Running' AND finished_at IS NOT NULL))
);

-- Run-owned copies deliberately do not reference mutable imported candles.
CREATE TABLE simulation_candles (
    run_id uuid NOT NULL REFERENCES simulation_runs(id),
    open_time timestamptz NOT NULL,
    open numeric NOT NULL,
    high numeric NOT NULL,
    low numeric NOT NULL,
    close numeric NOT NULL,
    volume numeric NOT NULL,
    PRIMARY KEY (run_id, open_time)
);

CREATE TABLE simulation_decisions (
    run_id uuid NOT NULL REFERENCES simulation_runs(id),
    sequence integer NOT NULL,
    time timestamptz NOT NULL,
    action text NOT NULL,
    reason text NOT NULL,
    budget numeric NOT NULL,
    quantity numeric NOT NULL,
    threshold numeric,
    signal_close numeric NOT NULL,
    cash numeric NOT NULL CHECK (cash >= 0),
    position_quantity numeric NOT NULL CHECK (position_quantity >= 0),
    PRIMARY KEY (run_id, sequence)
);

CREATE TABLE simulation_orders (
    run_id uuid NOT NULL,
    decision_sequence integer NOT NULL,
    side text NOT NULL,
    budget numeric NOT NULL,
    quantity numeric NOT NULL,
    status text NOT NULL CHECK (status IN ('Filled','Rejected','Cancelled')),
    reason text NOT NULL,
    PRIMARY KEY (run_id, decision_sequence),
    FOREIGN KEY (run_id, decision_sequence) REFERENCES simulation_decisions(run_id, sequence)
);

CREATE TABLE simulation_fills (
    run_id uuid NOT NULL,
    decision_sequence integer NOT NULL,
    time timestamptz NOT NULL,
    side text NOT NULL CHECK (side IN ('Buy','Sell')),
    price numeric NOT NULL CHECK (price > 0),
    quantity numeric NOT NULL CHECK (quantity > 0),
    fee numeric NOT NULL CHECK (fee >= 0),
    PRIMARY KEY (run_id, decision_sequence),
    FOREIGN KEY (run_id, decision_sequence) REFERENCES simulation_orders(run_id, decision_sequence)
);

CREATE TABLE simulation_equity (
    run_id uuid NOT NULL REFERENCES simulation_runs(id),
    time timestamptz NOT NULL,
    cash numeric NOT NULL CHECK (cash >= 0),
    quantity numeric NOT NULL CHECK (quantity >= 0),
    close numeric NOT NULL CHECK (close > 0),
    equity numeric NOT NULL CHECK (equity >= 0),
    PRIMARY KEY (run_id, time)
);

CREATE TABLE simulation_results (
    run_id uuid PRIMARY KEY REFERENCES simulation_runs(id),
    final_cash numeric NOT NULL CHECK (final_cash >= 0),
    final_quantity numeric NOT NULL CHECK (final_quantity >= 0),
    final_equity numeric NOT NULL CHECK (final_equity >= 0),
    return_percent numeric NOT NULL,
    max_drawdown_percent numeric NOT NULL CHECK (max_drawdown_percent >= 0),
    total_fees numeric NOT NULL CHECK (total_fees >= 0),
    fill_count integer NOT NULL CHECK (fill_count >= 0),
    metrics_version text NOT NULL
);

-- Equality on configuration/market followed by recent-run ordering.
CREATE INDEX simulation_runs_configuration_created_idx ON simulation_runs (configuration_id, created_at DESC);
CREATE INDEX simulation_runs_market_created_idx ON simulation_runs (provider_id, instrument, interval_seconds, created_at DESC);
CREATE INDEX simulation_runs_running_idx ON simulation_runs (created_at) WHERE status = 'Running';
CREATE INDEX simulation_decisions_time_idx ON simulation_decisions (run_id, time);
CREATE INDEX simulation_fills_time_idx ON simulation_fills (run_id, time);
-- Primary keys already cover ordered snapshot/equity retrieval; no duplicate indexes are needed.
