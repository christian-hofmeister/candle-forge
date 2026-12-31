using CandleForge.Application.Ports;

namespace CandleForge.Application.Contracts;

public sealed record ArchiveDownloadResult
{
    public ArchiveAvailability Availability { get; }
    public IArchiveArtifact? Artifact { get; }

    public ArchiveDownloadResult(ArchiveAvailability availability, IArchiveArtifact? artifact)
    {
        if (!Enum.IsDefined(availability) || (availability == ArchiveAvailability.Available) != (artifact is not null))
            throw new ArgumentException("Only an available archive may carry a completed artifact.");
        Availability = availability;
        Artifact = artifact;
    }
}
