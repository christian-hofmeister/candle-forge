namespace CandleForge.Application.Exceptions;

public sealed class SyncBootstrapRequiredException() : Exception("REST sync requires a UTC bootstrap start for its first run. Use sync SYMBOL START_UTC or RestSync__BootstrapStart.");
