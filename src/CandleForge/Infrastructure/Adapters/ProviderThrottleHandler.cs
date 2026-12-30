using System.Globalization;
using System.Net;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Options;

namespace CandleForge.Infrastructure.Adapters;

/// <summary>HTTP feedback translation and response-lifetime admission, shared by provider adapters.</summary>
public sealed class ProviderThrottleHandler(string policyName, IRequestThrottle throttle,
    IOptions<ThrottleOptions> settings, TimeProvider time) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var policy = settings.Value.Policies[policyName];
        var permit = await throttle.AcquireAsync(policyName, policy.RequestCost, cancellationToken);
        HttpResponseMessage? response = null;
        try
        {
            try { response = await base.SendAsync(request, cancellationToken); }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
            {
                using var publish = new CancellationTokenSource(TimeSpan.FromSeconds(5), time);
                await permit.ReportAsync(new(policy.FailureCooldown, new Dictionary<int, long>()), publish.Token);
                throw;
            }
            using (var publish = new CancellationTokenSource(TimeSpan.FromSeconds(5), time))
                await permit.ReportAsync(ReadFeedback(response, policy, policyName == "BinanceRest", time.GetUtcNow()), publish.Token);
            response.Content = new PermitContent(response.Content, permit);
            return response;
        }
        catch
        {
            response?.Dispose();
            await permit.DisposeAsync();
            throw;
        }
    }

    public static ThrottleFeedback ReadFeedback(HttpResponseMessage response, ThrottlePolicy policy, bool binanceRest, DateTimeOffset now)
    {
        TimeSpan? cooldown = null;
        if ((int)response.StatusCode is 418 or 429 || (int)response.StatusCode >= 500)
        {
            cooldown = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - now;
            if (cooldown is null || cooldown <= TimeSpan.Zero)
                cooldown = (int)response.StatusCode is 418 or 429 ? policy.MissingRetryAfterCooldown : policy.FailureCooldown;
            // A malformed/absent ban instruction is deliberately longer than MaxWait.
            // Never clamp a valid provider-required delay down to our admission timeout.
        }
        var weights = new Dictionary<int, long>();
        if (binanceRest)
        {
            foreach (var window in policy.Windows.Values)
            {
                var suffix = window.Seconds % 86400 == 0 ? $"{window.Seconds / 86400}d" :
                    window.Seconds % 3600 == 0 ? $"{window.Seconds / 3600}h" :
                    window.Seconds % 60 == 0 ? $"{window.Seconds / 60}m" : $"{window.Seconds}s";
                var values = response.Headers.TryGetValues("X-MBX-USED-WEIGHT-" + suffix, out var header) ? header.Take(2).ToArray() : [];
                if (values.Length == 1 && long.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var used) && used >= 0 && used <= 1000000000)
                    // Include a conservative allowance for other admitted in-flight requests.
                    weights[window.Seconds] = used + (long)policy.MaxConcurrency * policy.RequestCost;
                // Missing/malformed usage does not reset local reservations. A deliberately
                // low configured budget remains authoritative; 429/418 fail closed above.
            }
        }
        return new(cooldown, weights);
    }

    private sealed class PermitContent : HttpContent
    {
        private readonly HttpContent inner;
        private IRequestPermit? permit;
        public PermitContent(HttpContent inner, IRequestPermit permit)
        {
            (this.inner, this.permit) = (inner, permit);
            foreach (var header in inner.Headers) Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        private async ValueTask ReleaseAsync()
        {
            var owned = Interlocked.Exchange(ref permit, null);
            if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false);
        }
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            try { await inner.CopyToAsync(stream); }
            finally { await ReleaseAsync(); }
        }
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            try { await inner.CopyToAsync(stream, cancellationToken); }
            finally { await ReleaseAsync(); }
        }
        protected override bool TryComputeLength(out long length)
        { length = inner.Headers.ContentLength ?? 0; return inner.Headers.ContentLength.HasValue; }
        protected override async Task<Stream> CreateContentReadStreamAsync() => new PermitStream(await inner.ReadAsStreamAsync(), ReleaseAsync);
        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            new PermitStream(await inner.ReadAsStreamAsync(cancellationToken), ReleaseAsync);
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                // HttpResponseMessage exposes synchronous disposal only. Reads and async
                // stream disposal release asynchronously; this covers early abandonment.
                ReleaseAsync().AsTask().GetAwaiter().GetResult();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class PermitStream(Stream inner, Func<ValueTask> release) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                var count = await inner.ReadAsync(buffer, cancellationToken);
                if (count == 0 && buffer.Length > 0) await release();
                return count;
            }
            catch { await release(); throw; }
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override async ValueTask DisposeAsync()
        {
            try { await inner.DisposeAsync(); }
            finally { await release(); GC.SuppressFinalize(this); }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { inner.Dispose(); release().AsTask().GetAwaiter().GetResult(); }
            base.Dispose(disposing);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
