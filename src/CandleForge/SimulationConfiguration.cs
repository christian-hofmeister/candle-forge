using System.Text.Json;
using System.Text.Json.Serialization;
using CandleForge.Application.Contracts;

namespace CandleForge;

public static class SimulationConfiguration
{
    public static async Task<SimulationRequest> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        var configuration = await JsonSerializer.DeserializeAsync<SimulationConfigurationRequest>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }, cancellationToken) ?? throw new ArgumentException("Simulation configuration must be a JSON object.");
        return configuration.ToRequest();
    }
}
