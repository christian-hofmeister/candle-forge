# Completed REST tail synchronization (B07)

Apply Flyway through V11 before running the current binaries. Existing migrations, archive source
offsets, Coinbase import syntax and simulation snapshots are unchanged.

## Commands and baseline

```sh
# First run: choose an explicit UTC baseline, normally the end of the archive range.
dotnet run --project src/CandleForge -- sync BTCUSDT 2025-02-01T00:00:00Z
# Later runs resume persisted processing progress and reconcile the configured overlap.
dotnet run --project src/CandleForge -- sync BTCUSDT
```

The first run requires the positional start or `RestSync__BootstrapStart`. It never
infers completeness from `MAX(candles.open_time)` or automatically jumps to an
archive's last candle. Choose the end of an audited archive range deliberately;
existing archive gap observations remain unchanged. An established baseline cannot
be changed by supplying a different start. Omit the positional argument on later runs.

`RestSync` settings:

| Setting | Default | Bounds / semantics |
| --- | --- | --- |
| `BootstrapStart` | absent | Explicit aligned UTC minute at/after Unix epoch for a new series |
| `OverlapMinutes` | 5 | 0–1440; replay before the committed cursor, limited by baseline |
| `PageMinutes` | 1000 | 1–1000; bounded time span and response size per page |
| `MaxAttempts` | 4 | 1–10; per-request attempts, including the first |

Each invocation captures one completed-minute cutoff from `TimeProvider` and uses
UTC `[start, end)` ranges. No forming candle is imported. A cursor already at the
cutoff returns no new data without fetching overlap; otherwise catch-up begins at
`max(baseline, cursor - overlap)` and continues in fixed time pages to the cutoff.
There is no per-run request/candle/duration budget and no scheduling in B07.

The Binance adapter calls `/api/v3/klines`, requests millisecond timestamps explicitly,
sets `interval=1m`, `timeZone=0`, `limit=1000`, and translates exclusive end to
`endTime=endMilliseconds-1`. It bounds the HTTP body to one MiB and JSON to 1000
twelve-field records. All records are validated before filtering range overlap or
forming candles: exact decimals, OHLC, nonnegative volume/trades, aligned opening
minute and expected inclusive close. Identical duplicate records collapse; conflicting
duplicates and ordering errors fail. Zero volume is valid.

Pagination advances to the **requested page end**, including empty/short responses.
Each such range is explicitly audited with expected minus returned unique candle
count as unresolved intervals. This records a completed observation of a range,
never verified coverage or confirmed lack of trading history. It cannot skip an
unrequested range or loop on a provider's last returned timestamp. Gaps outside the
overlap require B08 verification/B09 repair; old observations are never erased.

## Atomicity and recovery

Application ports `IRestCandleSource` and `ISyncProgressStore` separate retrieval
from persistence. `SynchronizeRestTail` acquires the same range-independent
provider/instrument/interval writer lease as archive imports. Its sync store uses
the physical session that owns that advisory lock and cannot reconnect after loss.

V6 adds a per-series `sync_progress` baseline, processed cursor and optimistic
revision, and append-only `sync_pages` observations with invocation UUID, market,
requested range, endpoint URL, observed instant, raw response SHA-256, candle and
missing counts. REST observations are mutable snapshots: hashes explain a response,
not an immutable archive identity; they have no archive source offsets. Progress
metadata uses the existing real-change audit timestamp trigger.

Each bounded page reuses the binary COPY/conflict-checking merge. Candles, observation
and cursor/revision commit in one transaction. Identical candles retain their values;
conflicting persisted OHLCV fails and rolls back the complete page. Authorized
replacement is B09. Empty pages commit an observation and unresolved counts. HTTP,
body reads, retries and admission waits have no import transaction open.

Cancellation/failure before commit advances no page state. On an uncertain commit
acknowledgement the invocation fails; rerun the command. The new invocation reacquires
the series lease and reloads authoritative PostgreSQL progress before replaying the
overlap. It never trusts a client-side guess about whether the last page committed.
Each retry invocation has a new run UUID; page observations may overlap, candles
remain unique. `sync_pages` missing counts are observations, not a series-wide
deduplicated quality report (B11).

## Automatic extension of documented coverage (V11)

Each committed REST page can advance an existing `market_coverage.documented_until`
for the same provider, instrument and interval to the committed cursor, capped at
the recorded delisting time. The cursor is bounded by the invocation's completed
minute cutoff. The documented boundary must be aligned and at or after the sync
baseline; an operator must review and connect coverage that ends before that baseline.
Sync does not create coverage records or infer the listing date, trading calendar,
exceptions or evidence. The existing calendar remains the basis for expected minutes.

The extension and its audit are committed atomically with the candles, page and
sync cursor under the series writer lease. Empty and short responses also advance
the expected coverage when committed, with missing candles still reported by
verification. A failed uncommitted page leaves the boundary unchanged, committed
pages survive a later failure, and replay never moves the boundary backwards.
A no-op invocation without a page makes no coverage change. Concurrent manual
corrections are taken into account by locking the coverage row before extending it.

V11 captures existing coverage and exceptions as baseline snapshots in
`market_coverage_changes`. Subsequent manual inserts, updates and deletes record
the previous and new values, database timestamp and role. Automatic extensions
also reference the committed `sync_pages` identity and log both boundaries.
`market_coverage.last_sync_page_id` links to the last automatic extension page;
the history retains subsequent manual corrections. To inspect the history:

```sql
SELECT c.changed_at, c.changed_by, c.record_kind, c.change_kind,
       c.previous_values->>'documented_until' AS previous_until,
       c.new_values->>'documented_until' AS new_until, c.sync_page_id
FROM market_coverage_changes c
JOIN providers p ON p.id = c.provider_id
WHERE p.code = 'binance-spot' AND c.instrument = 'BTCUSDT'
  AND c.interval_seconds = 60
ORDER BY c.id DESC;
```

Extend coverage deliberately via an operator-reviewed correction if the sync
baseline is disconnected. The next newly committed page resumes automatic
extension. Missing expected intervals remain visible to verification and repair.

## Shared provider throttle

All three host-created HTTP clients use `ProviderThrottleHandler` and the Application
ports `IRequestThrottle` / `IRequestPermit`. Every attempt, including ZIP, checksum,
REST page, Coinbase page and retries, obtains admission. Provider-specific HTTP
headers are normalized in the HTTP adapter; the throttle port has no HTTP types.
The permit covers body consumption, async disposal or early response abandonment.
An archive releases its body permit before requesting its checksum.

`Throttle:Policies` has three independent defaults:

| Policy | Provider / service | Cost | Min interval | Concurrency | Weighted windows |
| --- | --- | --- | --- | --- | --- |
| `BinanceRest` | binance-spot / rest | 2 | 250 ms | 1 | 1200 weight / 60 seconds |
| `BinanceArchives` | binance-spot / archives | 1 | 250 ms | 1 | none |
| `Coinbase` | coinbase-advanced / rest | 1 | 250 ms | 1 | none |

The REST default cost follows the documented kline weight; the deliberately low
budget is an operator policy, not a claim about Binance's current exchange-wide
capacity. Verify actual provider limits for the deployment. Archive hosting does
not inherit Spot REST weights. Coinbase keeps its former 250 ms pacing as a shared
policy instead of a separate per-adapter delay.

Every policy has `Provider`, `Service`, `Scope` (default `shared-egress`), `RequestCost`,
`MinimumInterval`, `MaxConcurrency`, `Windows` (each with `Seconds` and `Capacity`),
`MaxWait` (default one minute; maximum five), `FailureCooldown` (default two seconds),
and `MissingRetryAfterCooldown` (default five minutes). Windows are an indexed map
(`0`, `1`, …); configured entries update that index instead of appending to defaults.
Typed startup validation
rejects invalid limits and duplicate policy identities. For example:

```sh
export Throttle__Policies__BinanceRest__Scope=vps-egress
export Throttle__Policies__BinanceRest__MinimumInterval=00:00:00.500
export Throttle__Policies__BinanceRest__MaxConcurrency=2
export Throttle__Policies__BinanceRest__Windows__0__Seconds=60
export Throttle__Policies__BinanceRest__Windows__0__Capacity=1000
```

Scope identity combines provider, service and configured scope label, never instrument
or writer-lock identity. Use the same label and settings for all instruments/processes
sharing that provider/service/IP or account quota. Do not put credentials in the label.
Scopes and log identifiers are hashed. Independent egress/account quotas may use
different scope labels; changing a label is a real quota-boundary decision, not a
way to evade an existing cooldown.

PostgreSQL coordinates admissions across processes using short transactions for
next-grant time, epoch-aligned fixed-window weight reservations and cooldowns, plus
separate session advisory slots for active-response concurrency. No HTTP work or
admission/cooldown sleep holds a database transaction open. Waiting is cancellable
and bounded by `MaxWait` (and the adapter/client attempt timeout). A required delay
beyond the remaining wait fails for later retry; it is never shortened. Each process
uses injected `TimeProvider` for UTC boundaries and waits; production hosts sharing
a scope must maintain synchronized UTC clocks. An aborted worker releases concurrency
when PostgreSQL detects the closed session; reservations/cooldowns remain durable.

The coordination guarantee covers participating workers using the **same PostgreSQL
database/schema**, matching settings and scope. Nonparticipating clients, other
schemas/databases or other programs on the same public IP are not automatically
controlled. Pool sizing must allow the writer connection, active HTTP permits and
ordinary database operations. Npgsql 11 removed multiplexing; omit its former
connection-string options. Session-affine connections remain required. All workers must deploy
identical policy settings. A stored fingerprint rejects disagreement, including
concurrency changes, before dispatch. To change a policy for an existing scope,
stop all workers, preserve active cooldowns, and update the scope policy deliberately;
see the operational procedure below.

`X-MBX-USED-WEIGHT-*` feedback raises the corresponding configured window's reserved
usage, with a conservative in-flight allowance. Missing/malformed usage never resets
local consumption or increases configured capacity. 429/418 publish `Retry-After`
delta/date as a shared cooldown; missing, invalid or expired instructions use the
five-minute fallback and fail the default one-minute admission rather than guess.
5xx and transport failures publish a shared short cooldown. Long bans remain stored
even after the current invocation fails. Bounded adapter retries re-enter admission;
archive exponential backoff and its retry-delay ceiling remain compatible. Its
elapsed retry delay counts toward the absolute shared cooldown, so admission waits
only for the outstanding remainder rather than adding the full cooldown again.

Policy changes require stopping all participating workers and waiting for active
requests to finish. If changing window definitions, also wait the longest old/new
window so historical usage is not lost when introducing a different window. Deploy
identical settings everywhere. With an administrative database session, permit a
single rebind for the intended scope (find its full hash in `throttle_scopes`):

```sql
UPDATE throttle_scopes SET policy_sha256 = '' WHERE scope = 'FULL_SCOPE_HASH';
```

The first new worker binds the new fingerprint under the state mutex, retaining
`next_at`, `cooldown_until` and window usage. Do not delete the scope to clear a ban.
This procedure guards against mixed settings; automatic hot reload is not supported.
Prefer defining policies before the first run.

## Outcomes and verification

| Exit code | Meaning |
| --- | --- |
| 0 | All selected REST ranges processed without new unresolved intervals |
| 2 | Cursor already at captured completed cutoff; no request made |
| 3 | Selected REST ranges processed with unresolved intervals |
| 4 | Writer-lock acquisition timed out |
| 130 | Cancellation; committed pages retained |
| 1 | Configuration/bootstrap/provider/throttle/persistence failure; rerun after resolving |

Structured progress includes provider, instrument, interval, invocation, requested
range and committed cursor. Throttle debug logs expose policy, hashed scope, cost
and wait. No outcome certifies whole-history coverage.

Deterministic tests use HTTP fixtures, controlled time, disposable PostgreSQL and a
separate worker process. They cover boundary translation, bounded pages/bodies,
forming/duplicate/invalid rows, partial catch-up, overlap, retained archive gaps,
rollback/cancellation, lost acknowledgement, writer ownership loss, shared spacing,
weighted windows, cooldowns and cross-process concurrency. No live Binance call is
required. See `docs/STATUS.md` for the executed verification results.

Provider contracts checked against the official [Spot REST specification](https://github.com/binance/binance-spot-api-docs/blob/master/rest-api.md)
and [kline endpoint documentation](https://developers.binance.com/en/docs/catalog/core-trading-spot-trading/api/rest-api/market#klinecandlestick-data).
Unlike archives, REST timestamp units are selected explicitly in every request.
