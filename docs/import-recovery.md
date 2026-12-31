# Import source provenance and recovery

B07 REST synchronization uses separate `sync_progress`/`sync_pages` records for
mutable request observations, not archive revisions or source row offsets. It shares
the B06 writer session and B05 conflict-checking COPY merge. A failed/uncertain page
commit is resolved by reloading durable progress on the next invocation and replaying
bounded overlap. Archive gaps/audits remain unchanged. See [REST recovery semantics](rest-sync.md#atomicity-and-recovery).

B02 adds storage contracts and migration V4 for the upcoming archive importer.
It does not add a Binance downloader, parser, console import or automatic restart loop.
Apply `flyway migrate` before running the updated application. V1–V3 remain unchanged.

## Identity and provenance

`import_sources` identifies an immutable archive revision by its canonical absolute
HTTP(S) origin URL and SHA-256 digest of the downloaded archive bytes. A URL alone
does not identify a revision. The [B04 downloader](binance-archive-downloads.md)
computes that digest and applies the configured published-checksum policy before
returning metadata for the recovery store.

The source retains its first observation time and explicit checksum availability:

- `Published`: a published SHA-256 value was supplied and matches the content identity.
- `Unavailable`: no published value was supplied; the locally computed content digest
  still identifies the revision. This does not claim independent integrity verification.

The store validates metadata consistency; it does not download bytes or verify them.
Checksum metadata is immutable for a registered URL/content pair. Re-registering the
same pair with different availability or checksum metadata fails explicitly rather
than rewriting provenance. A later policy for enriching unavailable metadata can be
introduced separately if needed.

An import work item reuses `import_runs.id`. Its identity is provider, instrument,
interval, exclusive UTC requested range `[start, end)` and source revision. Registering
the same identity returns the existing work item, including its state and checkpoint.
A changed digest at the same URL creates separate work with a zero checkpoint. A
different range or series also creates separate work. The old work remains inspectable.

Legacy runs have a null `source_id`; legacy pages have null source offsets. V4 never
infers provenance or resumable progress from old audits, candles or timestamps.
Existing simulation configurations, runs and snapshots remain unchanged.

## States and revision checks

| From | To | Meaning |
| --- | --- | --- |
| Pending | Running | Begin processing |
| Running | Running | Explicitly reclaim interrupted work, retaining committed progress |
| Running | Failed | Record a short error code, retaining committed progress |
| Running | Cancelled | Record graceful cancellation, retaining committed progress |
| Failed / Cancelled | Running | Retry from committed progress and clear the error code |
| Running | Completed | Commit a final source page atomically |

Completed work is terminal. Completion is not available as a standalone state update.
Every transition or page commit requires the caller's expected revision, locks the
work row and increments its revision. Stale callers must reload. Reclaiming Running
work invalidates the previous caller's revision. [B06](archive-import.md) supplies
orchestration and shared session-affine per-series locking. Revision checks alone
protect one work item, not competing work items for different sources or ranges.

## Checkpoint and atomic writes

`next_source_row` is a zero-based **data-record offset in the immutable source**.
It counts consumed source data records, including records filtered outside the requested
range or deduplicated by the parser; it is not the number of inserted candles, a CSV
byte offset or the latest candle timestamp. Structural records such as headers do not
count. The [B03 parser](binance-archive-parser.md) retains this interpretation in
source batches; the [B05 assembler](bulk-import-persistence.md) maps complete batches
to validated persistence time pages. B06 replays and validates the prefix before
emitting records at the exact committed offset, even with a different batch size.

`IImportRecoveryStore.CommitPageAsync` is the only Application operation that advances
the offset. In one PostgreSQL transaction it:

1. Locks the work item and checks Running state, revision and starting source offset.
2. Checks aligned UTC page boundaries, consecutive page ranges, ordered unique candles
   and reconciliation of candle/missing-interval counts.
3. Persists candles and the page audit, including `[source_row_start, source_row_end)`.
4. Advances the offset/revision and optionally marks the final page Completed.

Pages begin at the requested start, continue at the last committed page end, and the
final page ends at the requested end. A non-final page must consume source records
and end before that boundary so the work cannot become stuck without a final page.
A final page may consume zero records, for example to audit an empty remaining range.
The caller must validate source exhaustion before submitting a final page.

Failure or cancellation before commit rolls back data, page provenance and progress.
If the commit succeeds but its acknowledgement is lost, reload the work item. Do not
blindly replay the old revision: it is rejected. Reopen the same source revision,
skip exactly the committed data-record count and continue with the reloaded revision.
Never reuse an offset for changed bytes. The storage contract cannot validate parser
offsets against an archive; that is the parser/importer's responsibility.

Identical existing candle values can be associated with another source audit.
Conflicting values abort the source page without overwrite or checkpoint advancement;
explicit audited correction belongs to B09. Legacy Coinbase imports retain their
existing upsert behavior and cannot write pages into source-backed recovery runs.

Source-backed writes now use the [B05 bounded COPY/merge path](bulk-import-persistence.md)
with atomic audit/progress and explicit conflict rejection. Legacy imports retain
the per-candle upsert path. `ImportWork.LastPageEnd` is derived from existing page
audits; `NextPageStart` and `NextSourceRow` must both be reloaded after an uncertain
commit outcome. `PersistArchivePages` also checks the actual source identity against
the work item before consuming parser batches. No standalone checkpoint setter is
provided. Representative local throughput/memory measurements and rollback/replay
tests are documented; B06 supplies archive orchestration and lease-bound stores.
Audit candle/missing/page totals are read with committed boundaries so completed
work reuse retains unresolved gaps. Cancellation/failure cleanup reloads current
state before recording an outcome and never downgrades a completed final commit.

## Processing is not verified coverage

`Completed` means the caller finished processing the requested source work. Missing
intervals remain visible in page audits. Neither a checkpoint nor Completed establishes
complete or valid historical coverage. Historical verification remains B08; recovery
never fills gaps with invented candles.

## Verification

Unit tests cover source metadata, lifecycle transitions, offsets and page validation.
PostgreSQL tests use Flyway against disposable schemas and cover fresh migration,
V1/V3 upgrades, retained simulation snapshots, concurrent registration/commit attempts,
rollback after data/audit writes, cancellation, stale revisions, changed source content,
conflicting candles and completion with a documented missing interval. Use the existing
README test configuration (`CANDLE_FORGE_TEST_DATABASE` plus `FLYWAY_*`) to run them.
