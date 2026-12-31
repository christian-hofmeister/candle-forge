using Microsoft.Extensions.Options;

namespace CandleForge.Infrastructure.Adapters.Binance;

// Register once per process: reservations include artifacts still owned by consumers.
public sealed class ArchiveTemporaryStorage
{
    private readonly BinanceArchiveDownloadOptions options;
    private readonly object gate = new();
    private long reservedBytes;

    public ArchiveTemporaryStorage(IOptions<BinanceArchiveDownloadOptions> settings)
    {
        options = settings.Value;
        if (!options.IsValid()) throw new ArgumentException("Invalid Binance archive download settings.", nameof(settings));
    }

    internal Lease Reserve()
    {
        lock (gate)
        {
            if (reservedBytes > options.MaxStorageBytes - options.MaxArchiveBytes)
                throw new IOException("Archive temporary storage limit reached; dispose completed artifacts before downloading more.");
            reservedBytes += options.MaxArchiveBytes;
        }
        try
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(options.TemporaryDirectory);
            else Directory.CreateDirectory(options.TemporaryDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var path = Path.Combine(options.TemporaryDirectory, $"archive-{Guid.NewGuid():N}.partial");
            var settings = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
                Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose, BufferSize = 64 * 1024
            };
            if (!OperatingSystem.IsWindows()) settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            return new(new FileStream(path, settings), Release);
        }
        catch { Release(); throw; }
    }

    private void Release()
    {
        lock (gate) reservedBytes -= options.MaxArchiveBytes;
    }

    internal sealed class Lease(FileStream stream, Action release) : IAsyncDisposable
    {
        private int disposed;
        public FileStream Stream { get; } = stream;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { await Stream.DisposeAsync(); }
            finally { release(); }
        }
    }
}
