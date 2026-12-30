# Binance Spot archive downloads (B04)

B07 adds shared proactive admission to the host's HTTP clients, including every ZIP,
checksum and retry attempt. Archives use a separate service policy from Spot REST;
response bodies retain concurrency permits until consumed/disposed. Retry-After also
publishes a durable scope-wide cooldown. Existing bounded archive backoff/attempts
remain; the shared absolute cooldown waits only for its outstanding remainder.
See [throttle policies and cross-process coordination](rest-sync.md#shared-provider-throttle).

`BinanceArchivePlanner` and `IArchiveDownloader` provide source planning, bounded
HTTP downloads and disposable local artifacts for the B03 parser. They do not
persist candles/checkpoints or enable the Binance console import command. B05 adds
[bulk persistence](bulk-import-persistence.md); [B06 supplies resumable orchestration](archive-import.md).
No migration is required.

Provider conventions were checked against the
[official Binance public-data specification](https://github.com/binance/binance-public-data):
daily/monthly Spot archives, publication days, adjacent `.CHECKSUM` files in
`sha256sum` format and the possibility of later archive replacements.

## Planning and overlap

Supply a validated Binance Spot one-minute `ImportRequest` with an instrument and
UTC `[start, end)` range. `Plan` returns a lazy sequence and captures the injected
`TimeProvider` time when called, so enumeration does not change planning decisions.

- Prefer monthly files for months whose publication window has ended, including
  partially selected boundary months. Download the complete file but retain the
  selected candle range separately in `ArchiveDownloadRequest.Market`.
- Otherwise use daily files, including the recent tail. A daily file covers a UTC
  day; the selected range can cover only part of that day.
- Selected market ranges are consecutive and do not overlap. The planner does not
  select daily files for a month already assigned to a monthly source. It does not
  automatically fall back to daily files if a selected monthly file is missing.

The provider documents a publication day, not a guaranteed instant: daily archives
appear the following day and monthly archives on the following month's first Monday.
The implementation conservatively treats the whole publication day as a window:
daily windows end at the next day's end; monthly windows end after that Monday.
These are classification/planning estimates, not evidence that a file must exist.
Incomplete source periods produce `NotYetPublished` without an HTTP request.

URLs are canonical HTTPS paths under `https://data.binance.vision/data/spot/`, e.g.
`monthly/klines/ETHUSDT/1m/ETHUSDT-1m-2025-01.zip`. The adapter rejects noncanonical
requests. The host HTTP handler disables redirects and automatic decompression;
unexpected statuses or encoded responses cannot silently change byte identity.

## Availability and failures

| Outcome | Meaning |
| --- | --- |
| `Available` | A complete artifact satisfies the configured integrity policy. The caller must dispose it. |
| `NotYetPublished` | Source period is unfinished, or a 404 occurred before its publication window ended. |
| `Missing` | A 404 occurred after the estimated publication window. Coverage remains unknown. |
| `ConfirmedNoTradingHistory` | A distinct contract value requiring independent authoritative evidence. The HTTP adapter never emits it. |

No 404 proves that an instrument had no trades, was not listed, or has complete
coverage. B04 does not fetch authoritative listing-history metadata. An informed
caller can represent confirmed absence separately; it must never derive that
outcome from missing archive responses alone.

HTTP 429, 418, 5xx, network interruptions, partial bodies and attempt timeouts are
retried within the configured attempt limit. Each retry truncates the private file
and downloads the entire archive again, including when a checksum request failed.
Other unexpected HTTP statuses fail immediately. A permanent 404 is not retried.
Exhausted transient attempts throw `HttpRequestException`; integrity/format failures
throw `InvalidDataException`. Errors/logs carry provider, instrument, interval,
selected range and canonical source context without credential material.

Retry delays use exponential backoff and the injected `TimeProvider`. `Retry-After`
delta/date values take precedence. If the requested delay exceeds the configured
maximum, the adapter fails for later retry instead of contacting the provider early.
Cancellation applies to HTTP requests, streaming copies, checksum reads, attempt
deadlines and retry delays. The caller owns a longer overall orchestration deadline.

## Integrity and revision identity

Archive bytes stream into a private file while SHA-256 is computed incrementally.
Declared and actual lengths are checked, and the archive byte limit also applies
when no `Content-Length` is supplied. Every invocation downloads fresh bytes using
`Cache-Control: no-store, no-cache`; there is no conditional request or cache reuse.
Changed bytes at the same URL therefore produce a new B02 content identity.

The adjacent `.CHECKSUM` response is limited to 4,096 bytes. It must contain exactly
one SHA-256 record naming the expected archive, with the usual text or binary marker.
Malformed records, filename mismatches and differing digests fail before exposure.
Only a checksum HTTP 404 qualifies as unavailable metadata; transient checksum
failures and permission errors cannot be downgraded to unavailable.

Default policy requires a matching published checksum. An explicit
`AllowUnavailableChecksum=true` permits a checksum 404, retaining the local digest
and `PublishedSha256=null` / `ChecksumStatus=Unavailable`. This establishes content
identity without claiming independent integrity verification. The existing B02 rule
still rejects changing checksum availability for an already registered URL/digest;
B04 does not silently enrich immutable provenance.

The downloader also reuses B03's bounded ZIP directory, single-CSV and entry-opening
checks before exposing the file, rejecting truncated containers or HTML error pages
even if their bytes match a supplied digest. Full CSV validation and decompressed
entry CRC verification remain part of B03 consumption. A downloaded artifact alone
does not establish valid candles or complete historical coverage.

## Configuration and temporary storage

The console host registers a typed HTTP client, planner and singleton temporary
storage. Settings bind to `BinanceArchives` and validate at startup. Defaults:

These options are also used by the B06 archive CLI. Downloader artifacts do not
persist progress themselves; the orchestrator binds them to the writer lease.

| Setting | Default | Constraint |
| --- | --- | --- |
| `TemporaryDirectory` | `candle-forge-archives` under the OS temporary directory | Absolute, dedicated writable path |
| `MaxArchiveBytes` | 268435456 (256 MiB) | Positive |
| `MaxStorageBytes` | 536870912 (512 MiB) | At least `MaxArchiveBytes` |
| `MaxAttempts` | 4 | 1–10 |
| `BaseRetryDelay` | `00:00:01` | Nonnegative; no greater than maximum delay |
| `MaxRetryDelay` | `00:01:00` | Nonnegative; at most five minutes |
| `AttemptTimeout` | `00:02:00` | Positive; at most thirty minutes |
| `AllowUnavailableChecksum` | `false` | Explicit opt-in only |

For example, set `BinanceArchives__TemporaryDirectory=/var/lib/candleforge/archives`
in the future importer service's environment, with that directory writable by its
service user. These options do not activate a Binance CLI command.

The singleton storage reserves a full `MaxArchiveBytes` per outstanding artifact,
including downloads and files currently consumed by parsers. If the budget is full,
new downloads fail without HTTP access. This conservative per-process bound includes
concurrent requests; the default allows two outstanding artifacts. All downloader
instances within the host share that singleton. Separate processes need separate
directory/budget provisioning; this is not a machine-wide disk quota.

Files use unpredictable names, exclusive access, asynchronous I/O and delete-on-close.
New Unix directories/files use owner-only permissions. Existing directory permissions
remain the operator's responsibility. The raw path is not returned, files are never
treated as cache entries, and partial files are not exposed as artifacts. The returned
`Content` stream is read-only and seekable, positioned at zero.

On success, ownership transfers to `IArchiveArtifact`; `await using` it closes/deletes
the file and releases the reservation. Missing responses, integrity failures, retry
exhaustion and cancellation dispose the lease automatically. Disposing only `Content`
does not release the storage reservation: always dispose the artifact itself.
There is no background cache sweeper. After a crash, inspect the dedicated directory
while all users are stopped and remove abandoned `archive-*.partial` files if the OS
did not remove them. Such files are never resumed or trusted by this adapter.

## Parser handoff

```csharp
foreach (var archiveRequest in planner.Plan(market))
{
    var result = await downloader.DownloadAsync(archiveRequest, cancellationToken);
    if (result.Availability != ArchiveAvailability.Available)
        continue; // Record the unresolved outcome; do not acknowledge coverage.

    await using var artifact = result.Artifact!;
    var unit = archiveRequest.SourceStart.Year >= 2025
        ? BinanceArchiveTimestampUnit.Microseconds
        : BinanceArchiveTimestampUnit.Milliseconds;
    await foreach (var batch in parser.ParseAsync(artifact.Content, artifact.Source.Origin,
        archiveRequest.Market, unit, completedThrough, cancellationToken: cancellationToken))
    {
        // Feed batches incrementally into the B05 page assembly/persistence pipeline.
    }
}
```

## Verification

```sh
dotnet test CandleForge.slnx --configuration Release --filter FullyQualifiedName~BinanceArchiveDownloadTests
```

Tests use local ZIP/checksum fixtures, stub HTTP handlers, temporary directories and
a manually advanced `TimeProvider`. They cover partial-month/year/leap-day planning,
publication windows, checksums, changed sources, parser handoff, file ownership,
byte/storage bounds, partial bodies, cleanup, cancellation, retry delays and exhaustion.
No live Binance dependency or full-history throughput claim is introduced.
