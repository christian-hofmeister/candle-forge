using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using CandleForge.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace CandleForge.Tests;

public sealed class ApiSerializationTests
{
    private static JsonSerializerOptions CreateOptions()
    {
        var services = new ServiceCollection();
        services.AddApiContracts();
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()
            .Value.SerializerOptions;
    }

    [Theory]
    [InlineData("79228162514264337593543950335")]
    [InlineData("-79228162514264337593543950335")]
    [InlineData("0.0000000000000000000000000001")]
    [InlineData("12345678901234567890.123456789")]
    [InlineData("-42.125")]
    public void DecimalRoundTripsWithoutPrecisionLoss(string text)
    {
        var options = CreateOptions();
        var value = decimal.Parse(text, CultureInfo.InvariantCulture);
        var json = JsonSerializer.Serialize(value, options);
        Assert.Equal(JsonSerializer.Serialize(text), json);
        Assert.Equal(value, JsonSerializer.Deserialize<decimal>(json, options));
    }

    [Theory]
    [InlineData("12.5")]
    [InlineData("\"1,25\"")]
    [InlineData("\"1e2\"")]
    [InlineData("\" 1.2\"")]
    [InlineData("\"01.2\"")]
    [InlineData("\"79228162514264337593543950336\"")]
    [InlineData("\"0.00000000000000000000000000001\"")]
    [InlineData("\"12345678901234567890.1234567891\"")]
    public void InvalidOrRoundedDecimalIsRejected(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<decimal>(json, CreateOptions()));

    [Fact]
    public void DecimalFormattingIsInvariantAndCanonical()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var options = CreateOptions();
            Assert.Equal("\"1234.5\"", JsonSerializer.Serialize(1234.500m, options));
            Assert.Equal(1234.5m, JsonSerializer.Deserialize<decimal>("\"1234.500\"", options));
            Assert.Equal("\"0\"", JsonSerializer.Serialize(JsonSerializer.Deserialize<decimal>("\"-0.00\"", options), options));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("2025-01-02T03:04:05Z", "2025-01-02T03:04:05.0000000Z")]
    [InlineData("2025-01-02T03:04:05.1234567+00:00", "2025-01-02T03:04:05.1234567Z")]
    public void UtcTimestampsRoundTripAtTickPrecision(string input, string output)
    {
        var options = CreateOptions();
        var value = JsonSerializer.Deserialize<DateTimeOffset>(JsonSerializer.Serialize(input), options);
        Assert.Equal(TimeSpan.Zero, value.Offset);
        Assert.Equal(JsonSerializer.Serialize(output), JsonSerializer.Serialize(value, options));
        var dateTime = JsonSerializer.Deserialize<DateTime>(JsonSerializer.Serialize(input), options);
        Assert.Equal(DateTimeKind.Utc, dateTime.Kind);
        Assert.Equal(value.UtcTicks, dateTime.Ticks);
    }

    [Theory]
    [InlineData("2025-01-02T03:04:05")]
    [InlineData("2025-01-02T03:04:05+01:00")]
    [InlineData("2025-01-02T03:04:05-00:00")]
    [InlineData("2025-01-02T03:04:05.12345678Z")]
    [InlineData("2025-02-30T03:04:05Z")]
    [InlineData("2025-01-02T03:04:05Z\n")]
    public void NonUtcOrInvalidTimestampIsRejected(string input)
    {
        var options = CreateOptions();
        var json = JsonSerializer.Serialize(input);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DateTimeOffset>(json, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DateTime>(json, options));
    }

    [Fact]
    public void OutputNormalizesOffsetsAndRejectsAmbiguousDateTime()
    {
        var options = CreateOptions();
        var timestamp = new DateTimeOffset(2025, 1, 2, 1, 0, 0, TimeSpan.FromHours(2)).AddTicks(1234567);
        Assert.Equal("\"2025-01-01T23:00:00.1234567Z\"", JsonSerializer.Serialize(timestamp, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(DateTime.SpecifyKind(timestamp.DateTime, DateTimeKind.Unspecified), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(DateTime.SpecifyKind(timestamp.DateTime, DateTimeKind.Local), options));
    }

    [Fact]
    public void NullableValuesRemainNull()
    {
        var options = CreateOptions();
        Assert.Null(JsonSerializer.Deserialize<decimal?>("null", options));
        Assert.Null(JsonSerializer.Deserialize<DateTimeOffset?>("null", options));
        Assert.Equal("null", JsonSerializer.Serialize<decimal?>(null, options));
        Assert.Equal("null", JsonSerializer.Serialize<DateTimeOffset?>(null, options));
    }

    [Fact]
    public async Task ProductionHostRegistersConverters()
    {
        await using var application = new WebApplicationFactory<Program>();
        using var client = application.CreateClient();
        var options = application.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        Assert.Equal("\"1.25\"", JsonSerializer.Serialize(1.25m, options));
    }

    [Fact]
    public async Task HttpBindingAndOpenApiUseTheSameContracts()
    {
        // A test-only endpoint exercises future typed bodies without adding a public business route.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddApiContracts();
        await using var app = builder.Build();
        app.MapPost("/probe", (SerializationProbe input) => TypedResults.Ok(input));
        app.MapOpenApi("/api/openapi/{documentName}.json");
        await app.StartAsync();
        using var client = app.GetTestClient();
        const string body = "{\"amount\":\"12345678901234567890.123456789\",\"time\":\"2025-01-02T03:04:05.1234567Z\",\"optionalAmount\":null}";
        using var response = await client.PostAsync("/probe", new StringContent(body, Encoding.UTF8, "application/json"));
        response.EnsureSuccessStatusCode();
        Assert.Equal(body, await response.Content.ReadAsStringAsync());

        foreach (var invalid in new[] { body.Replace("\"12345678901234567890.123456789\"", "1.25"), body.Replace("1234567Z", "1234567+02:00") })
        {
            using var rejected = await client.PostAsync("/probe", new StringContent(invalid, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }

        using var document = JsonDocument.Parse(await client.GetStringAsync("/api/openapi/v1.json"));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        var properties = schemas.GetProperty("SerializationProbe").GetProperty("properties");
        var amount = properties.GetProperty("amount");
        Assert.Equal("string", amount.GetProperty("type").GetString());
        Assert.Equal(DecimalStringConverter.Pattern, amount.GetProperty("pattern").GetString());
        var time = properties.GetProperty("time");
        Assert.Equal("string", time.GetProperty("type").GetString());
        Assert.Equal("date-time", time.GetProperty("format").GetString());
        Assert.Equal(UtcTimestampConverter.Pattern, time.GetProperty("pattern").GetString());
        var nullableType = properties.GetProperty("optionalAmount").GetProperty("type");
        Assert.Contains(nullableType.EnumerateArray(), element => element.GetString() == "null");
        Assert.Contains(nullableType.EnumerateArray(), element => element.GetString() == "string");
    }

    public sealed record SerializationProbe(decimal Amount, DateTimeOffset Time, decimal? OptionalAmount);
}
