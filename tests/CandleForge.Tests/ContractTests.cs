using System.Text.Json;
using CandleForge.Application.Contracts;
using CandleForge.Domain;
using Xunit;

namespace CandleForge.Tests;

public sealed class ContractTests
{
    private static SimulationConfigurationRequest Configuration => new()
    {
        Instrument = "BTC-EUR",
        IntervalSeconds = 3600,
        Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
        End = new(2025, 2, 1, 0, 0, 0, TimeSpan.Zero),
        InitialCapital = 1000
    };

    [Fact]
    public void ConfigurationRoundTripRetainsDecimalPrecisionAndStrategyVersion()
    {
        var configuration = Configuration with
        {
            Strategy = "mean-reversion", StrategyVersion = "2", DropPercent = 5.123456789m,
            CooldownAfterStopLossBars = 24, FeeRate = 0.00123456789m
        };
        var restored = JsonSerializer.Deserialize<SimulationConfigurationRequest>(JsonSerializer.Serialize(configuration))!;
        Assert.Equal(configuration, restored);
        var request = restored.ToRequest();
        Assert.Equal(configuration.FeeRate, request.FeeRate);
        Assert.Equal(configuration.DropPercent, Assert.IsType<MeanReversionParameters>(request.Parameters).DropPercent);
        Assert.Equal("2", request.CreateStrategy().Version);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void RejectsUnknownConfigurationSchemas(int version) =>
        Assert.Throws<ArgumentException>(() => (Configuration with { SchemaVersion = version }).ToRequest());

    [Theory]
    [InlineData("2")]
    [InlineData("999")]
    [InlineData("")]
    public void RejectsStrategyVersionsThatWouldSilentlyChangeExecution(string version) =>
        Assert.Throws<ArgumentException>(() => (Configuration with { StrategyVersion = version }).ToRequest());

    [Fact]
    public void LegacyConfigurationRetainsBreakoutVersionOne()
    {
        var request = Configuration.ToRequest();
        Assert.Equal("breakout", request.CreateStrategy().Code);
        Assert.Equal("1", request.CreateStrategy().Version);
    }

    [Fact]
    public void DirectRequestsUseTheSameValidationAsFiles()
    {
        Assert.Throws<ArgumentException>(() => (Configuration with { InitialCapital = 0 }).ToRequest());
        Assert.Throws<ArgumentNullException>(() => (Configuration with { Instrument = null! }).ToRequest());
        Assert.Throws<ArgumentException>(() => (Configuration with { Strategy = "unknown" }).ToRequest());
        Assert.Throws<ArgumentException>(() => (Configuration with { DropPercent = 5 }).ToRequest());
        Assert.Throws<ArgumentException>(() => (Configuration with { End = Configuration.Start }).ToRequest());
        Assert.Throws<ArgumentException>(() => (Configuration with { Start = Configuration.Start.ToOffset(TimeSpan.FromHours(1)) }).ToRequest());
    }

    [Fact]
    public async Task ConfigurationLoaderPassesCancellation()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(Configuration));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SimulationConfiguration.LoadAsync(path, cancellation.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
