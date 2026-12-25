using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CandleForge.Tests;

public sealed class ApiTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    [InlineData("Production")]
    public async Task OpenApiDescribesHealthResponseInEveryEnvironment(string environment)
    {
        await using var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseSetting("environment", environment));
        using var client = application.CreateClient();

        using var response = await client.GetAsync("/api/openapi/v1.json");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var operation = root.GetProperty("paths").GetProperty("/api/health").GetProperty("get");
        Assert.Equal("GetHealth", operation.GetProperty("operationId").GetString());
        var schema = operation.GetProperty("responses").GetProperty("200")
            .GetProperty("content").GetProperty("application/json").GetProperty("schema");
        if (schema.TryGetProperty("$ref", out var reference))
        {
            var schemaName = reference.GetString()!.Split('/')[^1];
            schema = root.GetProperty("components").GetProperty("schemas").GetProperty(schemaName);
        }

        Assert.Equal("string", schema.GetProperty("properties").GetProperty("status").GetProperty("type").GetString());
        Assert.False(root.GetProperty("paths").TryGetProperty("/api/openapi/{documentName}.json", out _));

        using var health = await client.GetAsync("/api/health");
        health.EnsureSuccessStatusCode();
        Assert.Equal("{\"status\":\"healthy\"}", await health.Content.ReadAsStringAsync());
    }
}
