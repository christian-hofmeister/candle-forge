using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IArchiveArtifact : IAsyncDisposable
{
    ImportSource Source { get; }
    Stream Content { get; }
}
