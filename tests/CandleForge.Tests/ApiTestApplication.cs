using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace CandleForge.Tests;

public sealed class ApiTestApplication : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // A developer's real credentials must never enable provider access in these tests.
        builder.ConfigureAppConfiguration((context, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["AdminAuthentication:Enabled"] = "false" }));
    }
}
