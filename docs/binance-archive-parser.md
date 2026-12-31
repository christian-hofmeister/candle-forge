# Binance Spot archive parsing (B03)

`BinanceArchiveParser` is an Infrastructure adapter for local one-minute Spot
ZIP/CSV archives. It produces Application `ArchiveCandleBatch` values without
network access or database writes. [Downloading/checksum verification is B04](binance-archive-downloads.md),
[bulk persistence is B05](bulk-import-persistence.md), and [B06 supplies the resumable console command](archive-import.md).
Existing Coinbase behavior and V1–V4 migrations are unchanged.

## Input and resource limits

Supply a readable, seekable stream positioned at the start of a complete ZIP,
a source description for diagnostics, a Binance Spot one-minute `ImportRequest`,
an explicit `BinanceArchiveTimestampUnit`, a UTC `completedThrough` instant and
a batch size (default 1,000; allowed 1–100,000 consumed data records).

The caller owns the archive stream; the parser leaves it open. It disposes entry
streams and ZIP resources on completion, failure, cancellation or early iterator
disposal. The future downloader should supply a local file, not a nonseekable HTTP
stream: `ZipArchive` would otherwise buffer the complete archive.

Only single-disk, single-CSV-entry ZIP archives are supported. ZIP64 is unsupported.
The end directory is inspected in a bounded 65,557-byte buffer before `ZipArchive`
opens; the central directory is limited to 4,096 bytes. CSV data uses a 4,096-byte
read buffer and records are capped at 4,096 ASCII bytes. Data is never extracted to
disk or loaded as a complete CSV. Memory is bounded by these buffers, one previous
provider record and the configured batch size, independently of archive length.
Consumers must also process batches incrementally rather than collecting them all.

## Provider format and timestamps

The [official Binance public-data specification](https://github.com/binance/binance-public-data)
defines twelve kline columns and the Spot timestamp change on January 1, 2025.
Use milliseconds for archives before that date and microseconds from that date.
The parser checks the supplied unit against each decoded opening date; it never
guesses from the number of digits. All twelve columns are parsed; only OHLC and
base volume become Domain candle values. Other provider fields remain internal
and participate in duplicate comparison.

Headerless CSV is the normal input. An optional first line is accepted only when
it exactly equals:

```text
open_time,open,high,low,close,volume,close_time,quote_volume,count,taker_buy_volume,taker_buy_quote_volume,ignore
```

LF, CRLF and a final record without a newline are supported. Blank lines, repeated
headers, quoted fields, non-ASCII input and unexpected field counts are rejected.
Decimals use an unsigned invariant fixed-point representation. Overflow, underflow
or rounding that would change the numeric value fail explicitly. Additional trailing
fractional zeros are allowed when the numeric value remains exactly representable.

Opening times must align to UTC minutes. Closing times must equal the following
minute minus one source timestamp unit (one millisecond or microsecond), or the
exact following minute boundary. The latter occurs in the September 2017 BTCUSDT
Spot monthly archive. The original source close timestamp remains part of duplicate
comparison; the exclusive completion cutoff and candle identity remain unchanged.
Invalid minute alignment and closing duration are audited as rejected source records,
and excluded from emitted candles. Other record validation remains strict.
See [archive anomaly recovery](archive-anomaly-recovery.md).
Domain OHLC rules apply; all quantity fields are nonnegative and trade counts are
nonnegative integers. Zero-volume candles are valid.

Only candles opened within `[request.Start, request.End)` whose exclusive minute end
is at or before `completedThrough` are emitted. Every record is validated, including
filtered records. The cutoff is an explicit input, so tests and later replay runs are
deterministic. No clock or implicit current-time dependency is used.

## Ordering, batching and recovery

Records must be ordered by opening timestamp. Adjacent duplicates are consumed but
emitted once only when all parsed provider values are equal. Conflicting duplicates
and out-of-order records fail, including across batch boundaries. Retaining one
previous provider record suffices because the input must be ordered.

`SourceRowStart` and `SourceRowEnd` describe a zero-based half-open range of consumed
data records, including filtered, rejected and duplicate records. Headers do not count.
Each batch consumes at most the configured number of records and can contain zero
candles. The final batch may also consume zero records for an empty source.

The parser retains a full batch until the next record validates or source exhaustion
validates the entry length and CRC32. Only validated exhaustion emits `IsFinal=true`.
This detects structural ZIP corruption; published archive checksum verification is
still a separate B04 responsibility. An invalid later record may follow already
emitted non-final batches; unrecoverable record failures must never be treated as
successful source completion.

Cancellation is checked during reading, parsing and iterator resumption. Errors carry
the source, CSV entry and zero-based data-record position where available. Entry or
directory failures have source-level context. CLI failure diagnostics include a
zero-based record offset and fixed validation reason for record failures, plus
public Binance archive identifiers when their format is recognized. Untrusted
source names, entry names and raw exception messages are excluded from CLI output.
The parser never advances a persisted
checkpoint or marks import work complete.

These are source batches, not `SourceImportPage` persistence pages. The B05 assembler
derives consecutive requested time ranges and missing-interval counts before committing
via the B02 recovery store. Keep parser batches within both configured B05 limits.
Empty/filtered batches and duplicate records retain their source offsets. Do not
equate an exhausted source with verified historical coverage.
The B06 parser port accepts an exact `resumeSourceRow`: it replays and validates
the prefix, retaining previous-record duplicate context, then emits from that offset.
Batch size may change between invocations. Past-EOF checkpoints fail. Full source
length/CRC checks remain required before final output; compressed random seeking is
not implemented. The caller still owns the artifact and requests completed ranges.

## Verification

Run the deterministic parser fixtures without Docker or live Binance access:

```sh
dotnet test CandleForge.slnx --configuration Release --filter FullyQualifiedName~BinanceArchiveParserTests
```

Fixtures generate local ZIP/CSV data covering both timestamp units, invariant/exact
decimals, filtering, missing minutes, batch-boundary duplicates, malformed records,
corrupt/truncated archives, cancellation and early disposal. A 10,000-record fixture
checks batch limits, consecutive offsets and incremental delivery before archive EOF.
This is not a full-history throughput benchmark.
