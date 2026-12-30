using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CandleForge.Infrastructure.Adapters.Binance;

public sealed class BinanceArchiveDownloader(HttpClient client, TimeProvider timeProvider,
    ArchiveTemporaryStorage storage, IOptions<BinanceArchiveDownloadOptions> settings,
    ILogger<BinanceArchiveDownloader> logger) : IArchiveDownloader
{
    private readonly BinanceArchiveDownloadOptions options = ValidateOptions(settings.Value);

    public async Task<ArchiveDownloadResult> DownloadAsync(ArchiveDownloadRequest request, CancellationToken cancellationToken)
    {
        ValidateRequest(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.SourceEnd > timeProvider.GetUtcNow()) return new(ArchiveAvailability.NotYetPublished, null);
        ArchiveTemporaryStorage.Lease lease;
        try { lease = storage.Reserve(); }
        catch (IOException exception) { throw new IOException($"Temporary archive storage is unavailable for {Context(request)}.", exception); }
        var transferred = false;
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                using var timeout = new CancellationTokenSource(options.AttemptTimeout, timeProvider);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
                Exception failure;
                TimeSpan? retryAfter = null;
                try
                {
                    lease.Stream.SetLength(0);
                    lease.Stream.Position = 0;
                    using var response = await SendAsync(request.Origin, linked.Token);
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        return new(timeProvider.GetUtcNow() < request.PublicationWindowEnd
                            ? ArchiveAvailability.NotYetPublished : ArchiveAvailability.Missing, null);
                    await using var body = await response.Content.ReadAsStreamAsync(linked.Token);
                    var hash = await CopyAndHashAsync(body, lease.Stream, response.Content.Headers.ContentLength, linked.Token);
                    // Release the archive HTTP permit before requesting its checksum,
                    // including when the configured scope permits only one request.
                    await body.DisposeAsync();
                    response.Dispose();
                    var published = await ReadChecksumAsync(request.Origin, linked.Token);
                    if (published is not null && !string.Equals(hash, published, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Published SHA-256 checksum does not match the downloaded archive.");
                    linked.Token.ThrowIfCancellationRequested();
                    BinanceArchiveParser.ValidateArchiveStructure(lease.Stream, request.Origin.AbsoluteUri);
                    linked.Token.ThrowIfCancellationRequested();
                    lease.Stream.Position = 0;
                    var source = new ImportSource(request.Origin.AbsoluteUri, hash, published);
                    var artifact = new Artifact(source, lease);
                    logger.LogInformation("Downloaded archive for {Provider} {Instrument} {IntervalSeconds} [{Start}, {End}) from {Source}; checksum {ChecksumStatus}",
                        request.Market.Provider, request.Market.Instrument, request.Market.IntervalSeconds,
                        request.Market.Start, request.Market.End, request.Origin, source.ChecksumStatus);
                    transferred = true;
                    return new(ArchiveAvailability.Available, artifact);
                }
                catch (TransientResponseException exception) { failure = exception; retryAfter = exception.RetryAfter; }
                catch (HttpRequestException exception) when (exception.StatusCode is null) { failure = exception; }
                catch (IOException exception) { failure = exception; }
                catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested) { failure = exception; }

                if (attempt >= options.MaxAttempts)
                    throw new HttpRequestException($"Archive download exhausted {attempt} attempts for {Context(request)}.", failure);
                var delay = retryAfter ?? TimeSpan.FromTicks(Math.Min(options.MaxRetryDelay.Ticks,
                    options.BaseRetryDelay.Ticks * (1L << (attempt - 1))));
                if (delay > options.MaxRetryDelay)
                    throw new HttpRequestException($"Provider retry delay exceeds the configured maximum for {Context(request)}; retry later.", failure);
                if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
                logger.LogWarning("Retrying archive for {Provider} {Instrument} {IntervalSeconds} [{Start}, {End}) from {Source}; attempt {Attempt}, delay {Delay}",
                    request.Market.Provider, request.Market.Instrument, request.Market.IntervalSeconds,
                    request.Market.Start, request.Market.End, request.Origin, attempt + 1, delay);
                await Task.Delay(delay, timeProvider, cancellationToken);
            }
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"Archive integrity failure for {Context(request)}: {exception.Message}", exception);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is not null)
        {
            throw new HttpRequestException($"Archive request failed for {Context(request)}.", exception, exception.StatusCode);
        }
        finally { if (!transferred) await lease.DisposeAsync(); }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri origin, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, origin);
        request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound)
        {
            if (response.Content.Headers.ContentEncoding.Count == 0) return response;
            response.Dispose();
            throw new InvalidDataException("Encoded HTTP response would change archive byte identity.");
        }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 418 || (int)response.StatusCode is >= 500 and <= 599)
                throw new TransientResponseException(response.StatusCode, response.Headers.RetryAfter?.Delta ??
                    (response.Headers.RetryAfter?.Date - timeProvider.GetUtcNow()));
            throw new HttpRequestException($"Archive HTTP request failed with status {(int)response.StatusCode} for {origin}.", null, response.StatusCode);
        }
    }

    private async Task<string> CopyAndHashAsync(Stream input, Stream output, long? expectedLength, CancellationToken cancellationToken)
    {
        if (expectedLength > options.MaxArchiveBytes) throw new InvalidDataException("Archive exceeds the configured byte limit.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        long length = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (read > options.MaxArchiveBytes - length) throw new InvalidDataException("Archive exceeds the configured byte limit.");
            length += read;
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            hash.AppendData(buffer, 0, read);
        }
        if (length == 0 || expectedLength is not null && length != expectedLength)
            throw new IOException("Archive body is empty or differs from its declared content length.");
        await output.FlushAsync(cancellationToken);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private async Task<string?> ReadChecksumAsync(Uri origin, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new Uri(origin.AbsoluteUri + ".CHECKSUM"), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            if (options.AllowUnavailableChecksum) return null;
            throw new InvalidDataException("Published checksum is unavailable; the configured policy requires it.");
        }
        if (response.Content.Headers.ContentLength > 4096) throw new InvalidDataException("Checksum response exceeds 4096 bytes.");
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[4097];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = await body.ReadAsync(buffer.AsMemory(length), cancellationToken)) != 0) length += read;
        cancellationToken.ThrowIfCancellationRequested();
        if (length > 4096) throw new InvalidDataException("Checksum response exceeds 4096 bytes.");
        if (response.Content.Headers.ContentLength is { } expectedLength && expectedLength != length)
            throw new IOException("Checksum response differs from its declared content length.");
        var match = Regex.Match(Encoding.ASCII.GetString(buffer, 0, length), @"\A([0-9a-fA-F]{64})[ \t]+\*?([^\r\n]+)(?:\r?\n)?\z", RegexOptions.CultureInvariant);
        if (!match.Success || match.Groups[2].Value != Path.GetFileName(origin.AbsolutePath))
            throw new InvalidDataException("Malformed published checksum or unexpected archive filename.");
        return match.Groups[1].Value.ToLowerInvariant();
    }

    private static void ValidateRequest(ArchiveDownloadRequest request)
    {
        var market = request.Market;
        var start = request.SourceStart;
        var monthly = start.Day == 1 && request.SourceEnd == start.AddMonths(1);
        if (market.Provider != MarketProviders.BinanceSpot || market.IntervalSeconds != 60 || start.TimeOfDay != TimeSpan.Zero ||
            (!monthly && request.SourceEnd != start.AddDays(1)))
            throw new ArgumentException("Expected a Binance Spot daily or monthly one-minute archive.", nameof(request));
        var canonical = BinanceArchivePlanner.CreateRequest(market, start, monthly);
        if (request.Origin != canonical.Origin || request.PublicationWindowEnd != canonical.PublicationWindowEnd)
            throw new ArgumentException("Archive URL or publication window does not match the Binance request.", nameof(request));
    }

    private static BinanceArchiveDownloadOptions ValidateOptions(BinanceArchiveDownloadOptions options) =>
        options.IsValid() ? options : throw new ArgumentException("Invalid Binance archive download settings.");

    private static string Context(ArchiveDownloadRequest request) =>
        $"{request.Market.Provider} {request.Market.Instrument} {request.Market.IntervalSeconds}s [{request.Market.Start:O}, {request.Market.End:O}) source {request.Origin}";

    private sealed class TransientResponseException(HttpStatusCode status, TimeSpan? retryAfter)
        : HttpRequestException($"Transient archive HTTP status {(int)status}.", null, status)
    {
        public TimeSpan? RetryAfter { get; } = retryAfter;
    }

    private sealed class Artifact(ImportSource source, ArchiveTemporaryStorage.Lease lease) : IArchiveArtifact
    {
        public ImportSource Source { get; } = source;
        public Stream Content { get; } = new ReadOnlyStream(lease.Stream);
        public ValueTask DisposeAsync() => lease.DisposeAsync();
    }

    private sealed class ReadOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
