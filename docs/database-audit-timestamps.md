# Database audit timestamps

Migration V5 adds database-maintained metadata audit timestamps. Apply it with
`flyway migrate` and `flyway validate` before running the updated application.
V1–V4 are unchanged. The existing deployment pipeline packages the migration and
applies it before starting the new API version. Stop manual import/simulation writers
and retain an appropriate backup when applying migrations outside that pipeline.

## Selected tables and historical data

| Table | `created_at` | `updated_at` |
| --- | --- | --- |
| `providers` | Added | Added |
| `strategy_versions` | Added | Added |
| `strategy_configurations` | Added | Added |
| `simulation_runs` | Existing values preserved; default added | Added |
| `import_work` | Added | Existing values preserved; maintained by PostgreSQL |

V6 adds `sync_progress` as a new mutable workflow table with the same real-change
`created_at`/`updated_at` trigger. Its revision/cursor remain the recovery contract.
Append-only `sync_pages` observations instead retain `observed_at` and `committed_at`;
shared throttle bookkeeping uses its own admission/window/cooldown instants.

These are relatively small metadata/configuration and mutable workflow tables.
Audit fields do not authorize rewriting retained strategy configurations or versions;
existing reproducibility and source-identity rules still apply.

Columns are first added without defaults; defaults/triggers are installed afterwards.
Existing rows therefore keep `NULL` for unknown historical timestamps. Work creation
is not inferred from its run or last update. A legacy simulation's last modification
is not guessed from its business `finished_at`. Known simulation creation and work
update values are preserved. `NULL` means unknown history, not never changed.

Candles, run-owned snapshots, import pages/sources, decisions, orders, fills, equity
and results retain their existing domain timestamps and audit records. No extra
columns are added to these large time-series or immutable event/provenance tables.
`import_runs` retains its existing `created_at`; its immutable request identity does
not gain a redundant last-modified field. Authentication remains unchanged.

## INSERT and UPDATE rules

- New rows default `created_at` to PostgreSQL `clock_timestamp()` and initialize
  `updated_at` to the creation value. Explicit creation instants are retained for
  existing contracts such as application-supplied simulation creation times. Explicit
  NULL on a new INSERT is replaced with the database time.
- After insertion, `created_at` is immutable, including legacy NULLs.
- Before UPDATE, the trigger restores both old audit fields, then compares native
  row values using `IS DISTINCT FROM`. Only a change to another column sets
  `updated_at` to PostgreSQL `clock_timestamp()`.
- Null-to-value/value-to-null changes count. JSONB uses semantic equality, so object
  key order or equal numeric representations do not create a modification timestamp.
- Identical `ON CONFLICT DO UPDATE`, `SET column=column` and timestamp-only writes
  leave both audit fields unchanged. Timestamp overrides on real changes are replaced
  with database time.
- The trigger always returns NEW. No-op upserts still return IDs and retain affected-
  row counts; the trigger does not suppress physical UPDATEs or alter idempotency.

`import_work` no longer supplies an application-generated `updated_at`. A revision
increment, checkpoint advancement, lifecycle change or changed error code is a real
stored-value change, even if the state label stays Running. Domain clocks such as
source `observed_at` and simulation `finished_at` retain their existing application/
`TimeProvider` semantics.

All audit columns are `timestamptz`: instants displayed in the client's session time
zone. Database wall-clock times are not commit timestamps, monotonic counters or a
replacement for change history. They roll back with their transaction. Use existing
revisions/checkpoints for concurrency and recovery.

See PostgreSQL's native [row-trigger behavior](https://www.postgresql.org/docs/current/plpgsql-trigger.html)
and [wall-clock timestamp semantics](https://www.postgresql.org/docs/current/functions-datetime.html).

## Inspection

```sql
SELECT id, code, created_at, updated_at
FROM providers
ORDER BY created_at DESC NULLS LAST;

SELECT run_id, state, revision, created_at, updated_at
FROM import_work
ORDER BY updated_at DESC;
```

There is deliberately no fabricated backfill or new index on every audit column.
Do not edit applied migrations or rewrite timestamps to hide unknown history.

## Verification

PostgreSQL tests cover fresh V5 installation, repeated Flyway migration, populated
V4-to-V5 upgrades, unknown-history preservation, unchanged event-table schemas,
timestamp-only writes, real changes, null transitions, idempotent upserts/JSONB
equality and `RETURNING` behavior. A recovery test uses a different application clock
and forces a page failure to verify database ownership and timestamp rollback.

With the existing disposable PostgreSQL test environment configured:

```sh
dotnet test CandleForge.slnx --configuration Release --filter "FullyQualifiedName~AuditTimestamps|FullyQualifiedName~V5Upgrade|FullyQualifiedName~RecoveryAudit"
```

Jenkins and the complete solution suite discover these tests automatically. No live
market-data provider is required.
