# Database schema

The existing ER diagrams describe Flyway migrations V1–V12 in
[`database/migrations`](../database/migrations). Each environment has its own
database. See [ADR002](decisions/ADR002-postgresql-and-flyway.md) and
[ADR003](decisions/ADR003-provider-specific-market-data-identity.md).

V13 adds the [market series registry and maintenance metadata](market-series-persistence.md).
The full issue #63 delivery will extend the ER diagrams to include these new tables.

## Schema overview

![Logical database areas and their connections](diagrams/database-schema.svg)

[Mermaid source](diagrams/database-schema.mmd)

This overview shows logical data flow between areas. The ER diagrams below show
actual foreign keys, with selected columns and all primary key components for the
expanded tables. `PK` indicates a primary-key component, `FK` a foreign-key
component and `UK` uniqueness. Solid relationships identify a child through its primary key. Dashed relationships use a foreign key outside the child primary key. Composite keys apply together. Shared tables may
appear as compact reference entities across diagrams. Flyway SQL remains the
complete definition of columns, nullability, constraints, indexes and triggers.
Flyway's own `flyway_schema_history` bookkeeping table is omitted.

## Market data, ingestion and recovery

![Market data and ingestion entity relationships](diagrams/schema-ingestion.svg)

[Mermaid source](diagrams/schema-ingestion.mmd)

- Candle identity is `(provider_id, instrument, interval_seconds, open_time)`.
  Prices and amounts use PostgreSQL `numeric` and times use `timestamptz`.
- An archive revision is uniquely identified by `(origin, content_sha256)`.
  Import runs may have no source for legacy data. `import_work` records committed
  archive row offsets and `import_pages` records processed pages.
- REST sync maintains its own cursor and page observations. `sync_attempts` has
  a logical provider code and instrument, with no declared foreign key to
  `providers` or `sync_pages`. `sync_pages.run_id` similarly has no declared
  foreign key to an attempt or import run.
- Throttle scopes and their windows persist shared request admission state.

See [archive import](archive-import.md), [REST sync](rest-sync.md),
[ADR005](decisions/ADR005-atomic-resumable-imports.md) and
[ADR006](decisions/ADR006-writer-locks-and-provider-throttling.md).

## Coverage, verification and repair

![Coverage and verification entity relationships](diagrams/schema-quality.svg)

[Mermaid source](diagrams/schema-quality.mmd)

![Repair and archive anomaly entity relationships](diagrams/schema-repair.svg)

[Mermaid source](diagrams/schema-repair.mmd)

- Coverage records expected trading intervals, and exceptions document excluded
  periods. Coverage changes retain audit evidence, including REST sync page IDs.
  The coverage history's non-null `sync_page_id` is unique (partial index).
- Repairs retain response provenance and actual before/after changes. Archive
  rejections, affected intervals and attempts track malformed source records and
  automatic repair outcomes.
- Monthly verification facts are compact cached summaries. Candle writes invalidate
  touched months through database triggers. Verification progress records the last
  scope evaluated for each mode.

See [historical verification](historical-verification.md),
[archive anomaly recovery](archive-anomaly-recovery.md),
[verification performance](verification-performance.md),
[ADR007](decisions/ADR007-verification-coverage-and-repair.md) and
[ADR009](decisions/ADR009-incremental-verification.md).

## Strategy simulations

![Strategy configuration, simulation run and results entity relationships](diagrams/schema-simulation.svg)

[Mermaid source](diagrams/schema-simulation.mmd)

Each simulation run references its provider and a versioned strategy configuration.
Run-owned candle snapshots preserve reproducibility independently of later edits
or repairs to imported candles. Decisions, orders, fills, equity and results are
stored under the run identity. Orders and fills use composite foreign keys to the
matching decision and order respectively. A failed or still-running simulation
may have no results row.

See [strategy simulations](simulations.md) for execution assumptions and reports.
